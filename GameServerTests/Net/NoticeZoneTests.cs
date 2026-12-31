using System.Collections.Concurrent;
using System.Text.Json;
using Game.Core.Db;
using Game.Core.GM_Notice;
using Game.Entries.Modules;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests.Net;

public sealed class NoticeZoneTests
{
    private static readonly NoticePull First = new(0, "");
    private static readonly NoticeForm Form = new(2, "维护", "Notice", "维护公告📣",
        [new("text", "第一段", ""), new("image", "", "baoxiang"), new("text", "第二段", "")],
        5, 1, [5, 5], true, true, false, true, 0, 0);
    private static string Id() => Guid.NewGuid().ToString("N");
    private static NoticeCommand Draft(NoticeForm form) => new() { OperationId = Id(), Notice = form };
    private static NoticeCommand Change(NoticeSaved saved, NoticeForm form = null) => new()
    {
        OperationId = Id(), Notice = form, NoticeId = saved.Notice.Record.Id,
        ExpectedRevision = saved.Notice.Record.Revision
    };

    [Fact]
    public void MissingCacheIsNotAnEmptySuccessfulResult()
    {
        var zone = new GM_NoticeMgr();
        var module = new NoticeModule(zone);
        Assert.Equal(-503, JsonDocument.Parse(module.PublicList(First)).RootElement.GetProperty("code").GetInt32());
        Assert.Equal(-403, JsonDocument.Parse(module.Server("AckServerNotice", null)).RootElement.GetProperty("code").GetInt32());
        Assert.False(NoticeEntry.ValidBlocks([new("text", "ok", ""), new("image", "", "https://a/b")]));
        Assert.False(NoticeEntry.ValidBlocks([new("image", "", "baoxiang")]));
        Assert.False(NoticeEntry.ValidBlocks([null]));
    }

    [DatabaseFact, Trait("Category", "Database")]
    public async Task SavesJsonRejectsStaleEditsAndRebuildsFullLists()
    {
        await InDatabase(async (zone, connection) =>
        {
            var request = Draft(Form);
            var a = zone.Save("SaveNotice", request);
            Assert.True(zone.Save("SaveNotice", request).Replayed);
            Assert.Equal(-409, Assert.Throws<NoticeException>(() => zone.Save("SaveNotice", request with
                { Notice = Form with { Title = "其他" } })).Code);
            Assert.Empty(zone.Read(0, First).Items);
            Assert.Equal(new[] { 5 }, a.Notice.Servers);
            var publish = Change(a, Form);
            var b = zone.Save("PublishNotice", publish);
            Assert.True(zone.Save("PublishNotice", publish).Replayed);
            Assert.Equal(1, b.Notice.Record.PublishNo);
            Assert.Throws<NoticeException>(() => zone.Save("PublishNotice", Change(a, Form)));
            Assert.Equal(1, b.AffectedCount);
            Assert.Equal("维护公告📣", Assert.Single(zone.Read(5, First).Items).Record.Title);
            Assert.Empty(zone.Read(6, First).Items);
            Assert.Single(zone.History(new() { ServerId = 5, Keyword = "维护" }).Items);
            Assert.Empty(zone.History(new() { ServerId = 6 }).Items);
            var json = new NoticeModule(zone).PublicList(First);
            Assert.DoesNotContain("popupOnline", json);
            Assert.DoesNotContain("operationId", json, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("仅 5 服", json);
            Assert.Equal(3, zone.Detail(new() { NoticeId = a.Notice.Record.Id }).Blocks.Length);
            Assert.Throws<NoticeException>(() => zone.Save("PublishNotice", Change(b, Form with { ServerIds = [] })));
            Assert.Throws<NoticeException>(() => zone.Save("PublishNotice", Change(b, Form with { ServerIds = [99] })));
            Assert.Throws<NoticeException>(() => zone.Save("PublishNotice", Change(b, Form with
                { Blocks = [new("text", new string('字', 7000), "")] })));
            var c = zone.Save("PublishNotice", Change(b, Form with { ServerIds = [6], ShowBeforeLogin = false }));
            Assert.Equal(2, c.AffectedCount);
            Assert.Empty(zone.Read(0, First).Items);
            Assert.Empty(zone.Read(5, First).Items);
            Assert.Single(zone.Read(6, First).Items);
            Assert.False(c.Notice.Record.PopupBeforeLogin);
            Assert.Equal(1, c.Notice.Record.PublishNo);
            var withdrawn = zone.Save("WithdrawNotice", Change(c));
            Assert.Empty(zone.Read(6, First).Items);
            var d = zone.Save("PublishNotice", Change(withdrawn, Form with { Scope = 0, ServerIds = [] }));
            Assert.Equal(2, d.Notice.Record.PublishNo);
            Assert.Equal(2, d.AffectedCount);
            Assert.Single(zone.Read(0, First).Items);

            // Re-run the migration with real published data. Ensure array JSON is not double-encoded.
            await Execute(connection, await Migration(connection.Database));
            await using var count = new MySqlCommand("SELECT COUNT(*) FROM notice WHERE JSON_TYPE(ServerIds)='ARRAY' AND JSON_TYPE(BodyJson)='ARRAY'", connection);
            Assert.Equal(1L, Convert.ToInt64(await count.ExecuteScalarAsync()));
            var afterRestart = await Start(connection.Database);
            try
            {
                Assert.NotEqual(zone.Epoch, afterRestart.Epoch);
                Assert.Single(afterRestart.Read(5, First).Items);
                Assert.Throws<NoticeException>(() => afterRestart.Ack(5, zone.Epoch, 1));
            }
            finally { await afterRestart.StopAsync(); }
        });
    }

    [DatabaseFact, Trait("Category", "Database")]
    public async Task ScheduledChangesInvalidatePagesAndExpireWithoutAnotherWrite()
    {
        await InDatabase(async (zone, _) =>
        {
            var large = Form with { Blocks = [new("text", new string('文', 4900), "")] };
            for (int i = 0; i < 3; i++) zone.Save("PublishNotice", Change(zone.Save("SaveNotice", Draft(large)), large));
            var page = zone.Read(5, First);
            Assert.NotEmpty(page.NextCursor);
            var next = new NoticePull(page.Version, page.NextCursor, zone.Epoch);
            Assert.Equal(3, page.Items.Length + zone.Read(5, next).Items.Length);
            var a = zone.Save("SaveNotice", Draft(Form));
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var timed = Form with { StartMs = now + 500, EndMs = now + 2500, SortOrder = 20 };
            var scheduled = zone.Save("PublishNotice", Change(a, timed));
            Assert.Equal(0, scheduled.AffectedCount);
            await Eventually(() => zone.Read(5, First).Version > page.Version);
            Assert.Equal(scheduled.Notice.Record.Id, zone.Read(5, First).Items[0].Record.Id);
            Assert.Equal(-409, Assert.Throws<NoticeException>(() => zone.Read(5, next)).Code);
            await Eventually(() => zone.Read(5, First).Version >= page.Version + 2);
            Assert.DoesNotContain(zone.Read(5, First).Items, x => x.Record.Id == a.Notice.Record.Id);
        });
    }

    [DatabaseFact, Trait("Category", "Database")]
    public async Task RetryOnlyFailedZoneAndManuallyResendLatestSnapshot()
    {
        var sends = new ConcurrentQueue<int>();
        await InDatabase(async (zone, _) =>
        {
            zone.Ack(6, zone.Epoch, 1);
            var a = zone.Save("PublishNotice", Change(zone.Save("SaveNotice", Draft(Form)), Form));
            long version = zone.Read(5, First).Version;
            Assert.Throws<NoticeException>(() => zone.Ack(5, zone.Epoch, version - 1));
            NoticeSyncInfo State() => zone.Progress(new() { ServerId = 5 }).Items.Single();
            await Eventually(() => State().State == "failed", 22000);
            Assert.Equal(4, State().AttemptCount);
            Assert.Equal(4, sends.Count(i => i == 5));
            Assert.DoesNotContain(6, sends);
            zone.Retry(new() { OperationId = Id(), Epoch = zone.Epoch, ExpectedTargetVersion = version, ServerId = 5 });
            await Eventually(() => sends.Count(i => i == 5) == 5);
            zone.Ack(5, zone.Epoch, version);
            Assert.Equal("confirmed", State().State);
            zone.Save("WithdrawNotice", Change(a));
            Assert.Empty(zone.Read(5, First).Items);
            Assert.Throws<NoticeException>(() => zone.Ack(5, zone.Epoch, version));
        }, (id, change, _) =>
        {
            if (change.TargetVersion > 1) sends.Enqueue(id);
            return Task.FromResult(false);
        });
    }

    private static async Task Eventually(Func<bool> condition, int timeout = 5500)
    {
        long end = Environment.TickCount64 + timeout;
        while (!condition() && Environment.TickCount64 < end) await Task.Delay(20);
        Assert.True(condition());
    }

    private static Task Execute(MySqlConnection c, string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(c, sql);

    private static async Task<string> Migration(string database) =>
        (await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql", "20261230_global_notice.sql")))
            .Replace("zombie_global", database);

    private static async Task<GM_NoticeMgr> Start(string name, Func<int, ServerNoticeChange, CancellationToken, Task<bool>> send = null)
    {
        var cfg = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString())
            { Database = name, Pooling = false, CharacterSet = "utf8mb4" };
        var zone = new GM_NoticeMgr(() => DBService.Instance.CreateClient(cfg.ConnectionString),
            send: send ?? ((_, _, _) => Task.FromResult(true)));
        zone.Start(new Dictionary<int, string> { [5] = "", [6] = "" });
        await Eventually(() =>
        {
            try { return zone.Read(5, First).Version >= 1; }
            catch (NoticeException) { return false; }
        });
        return zone;
    }

    private static async Task InDatabase(Func<GM_NoticeMgr, MySqlConnection, Task> test,
        Func<int, ServerNoticeChange, CancellationToken, Task<bool>> send = null)
    {
        var cfg = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString())
            { Database = "", Pooling = false };
        string name = "notice_test_" + Id();
        await using var connection = await GachaMySqlTestEnvironment.OpenConnectionAsync(cfg.ConnectionString);
        await Execute(connection, $"CREATE DATABASE {name} CHARACTER SET utf8mb4");
        try
        {
            await connection.ChangeDatabaseAsync(name);
            await Execute(connection, await Migration(name));
            var zone = await Start(name, send);
            try { await test(zone, connection); }
            finally { await zone.StopAsync(); }
        }
        finally { await Execute(connection, $"DROP DATABASE {name}"); }
    }
}
