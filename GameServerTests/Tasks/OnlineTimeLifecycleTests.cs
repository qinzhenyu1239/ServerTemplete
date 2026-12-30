using Framework.Core.Net;
using Framework.Core.Serializer;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Config;
using Game.Core.GM_OnlineTime;
using Game.Datas.DBEntities;
using Game.Datas.GMEntities;
using Game.Datas.Messages;
using Game.Entries.Controllers;
using GameServerTests.Gacha;
using MySqlConnector;
using System.Configuration;
using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace GameServerTests.Tasks;

[Collection("System.Threading.Tasks.Task database")]
public sealed class OnlineTimeLifecycleTests
{
    private static void Confirm(OnlineTimeComponent state, int seconds) =>
        typeof(IdSession).GetField("lastValidActivity", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(state.Session, state.StartedAt + seconds * Stopwatch.Frequency);

    [Fact]
    public void DelayedUnlockGetsItsOwnMinuteBoundary()
    {
        var start = new DateTime(2026, 12, 28, 1, 59, 30, DateTimeKind.Utc);
        using var config = GM_ConfigMgr.Instance.Use(new ConfigSnapshot(1) { Tasks = OnlineTaskTests.Configuration(1) });
        var player = new Player { createTime = new DateTimeOffset(start.AddMinutes(-59).AddSeconds(-30)).ToUnixTimeSeconds() };
        var unlock = Game.Core.GM_Task.GM_TaskMgr.Instance.FirstOnlineUnlock(player, start);
        Assert.Equal(start.AddSeconds(30), unlock);
        var state = new OnlineTimeComponent(new IdSession(), start, Stopwatch.GetTimestamp(), unlock);
        state.Commit(60);
        Assert.False(state.Due(89));
        Assert.True(state.Due(90));
    }

    [Fact]
    public void IdleTimeAndLatePacketsCannotExtendAClosedConnection()
    {
        var started = new DateTime(2026, 12, 29, 15, 59, 40, DateTimeKind.Utc);
        var state = new OnlineTimeComponent(new IdSession(), started, Stopwatch.GetTimestamp());
        Assert.Equal(0, state.ConfirmedSeconds);
        Confirm(state, 19);
        Assert.False(state.Due(state.ConfirmedSeconds));
        Assert.True(state.Due(20)); // Business midnight.
        state.Commit(20);
        Assert.False(state.Due(59));
        Assert.True(state.Due(60));
        state.Commit(60);
        Assert.True(state.Due(80)); // First full minute of the new daily period.
        Confirm(state, 85);
        state.Close();
        Confirm(state, 145);
        state.Close();
        Assert.Equal(85, state.ConfirmedSeconds);
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task SessionReplacementRetryAndShutdownCountOnlyConfirmedIntervals()
    {
        const long id = 521;
        var timer = GM_OnlineTimeMgr.Instance;
        using var config = GM_ConfigMgr.Instance.Use(new ConfigSnapshot(1) { Tasks = OnlineTaskTests.Configuration() });
        var connection = typeof(DBService).GetField("connGameDataStr", BindingFlags.NonPublic | BindingFlags.Instance)!;
        object previousConnection = connection.GetValue(DBService.Instance);
        object previousConfig = AppContext.GetData("APP_CONFIG_FILE");
        var dbName = "task_timer_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = await GachaMySqlTestEnvironment.OpenConnectionAsync(builder.ConnectionString);
        Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(admin, sql);
        Task<long> Scalar(string sql) => GachaMySqlTestEnvironment.ReadScalarAsync(admin, sql);
        var first = new IdSession { playerId = id };
        var second = new IdSession { playerId = id };
        await Execute($"CREATE DATABASE `{dbName}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{dbName}`");
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_task_progress", "player_task_reward_claim" })
                await Execute(Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` \\(.*?;", RegexOptions.Singleline).Value);
            long created = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds();
            await Execute($"INSERT INTO player(id,accountId,baseLevel,createTime,online_seconds) VALUES ({id},{id},1,{created},10)");
            builder.Database = dbName;
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            var entity = GachaMySqlTestEnvironment.AddOnlinePlayer(id, new Dictionary<int, long>());
            entity.uPlayer.playerInfo = new Player { id = id, createTime = created, baseLevel = 1, online_seconds = 10 };
            timer.Start();
            void Login(IdSession session)
            {
                SessionMgr.Instance.BindAuthenticatedAccount(session, id, Guid.NewGuid().ToString("N"));
                entity.uPlayer.s = session;
                timer.BeginSession(session);
            }
            long Progress(IdSession session)
            {
                var response = Assert.IsType<ResGetTaskProgress>(new TaskController().DoGetTaskProgress(session,
                    new ReqGetTaskProgress { category = 5, taskId = 1014 }, id));
                return Assert.Single(response.tasks).progress;
            }

            Login(first);
            var original = entity.uOnlineTime;
            timer.BeginSession(first);
            Assert.Same(original, entity.uOnlineTime);
            Confirm(original, 59);
            Assert.Equal(0, Progress(first));
            Confirm(original, 60);
            Assert.Equal(1, Progress(first));
            Assert.Equal(1, Progress(first));
            Assert.Equal(70, await Scalar("SELECT online_seconds FROM player"));

            var heartbeat = Assert.IsType<ResHeartbeat>(new HeartbeatController().DoHeartbeat(first,
                new ReqHeartbeat { clientUnixMilliseconds = long.MaxValue }, id));
            using var stream = new MemoryStream();
            Assert.True(GoogleProtocolCodec.TrySerialize(heartbeat, stream, out var error), error);
            stream.Position = 0;
            Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ResHeartbeat), stream, out var result, out error), error);
            Assert.Equal(1, Assert.IsType<ResHeartbeat>(result).onlineTaskVersion);

            Confirm(original, 105);
            Login(second);
            var replacement = entity.uOnlineTime;
            timer.EndSession(first); // Late close for the replaced channel.
            Assert.False(replacement.Closed);
            Confirm(replacement, 25);
            Assert.Equal(1, Progress(second)); // 45 + 25 seconds across sockets do not form a minute.
            Assert.Equal(115, await Scalar("SELECT online_seconds FROM player"));
            Confirm(replacement, 60);
            Assert.Equal(2, Progress(second));
            Assert.Equal(175, await Scalar("SELECT online_seconds FROM player"));

            // A COMMIT succeeded in MySQL, but its acknowledgement was lost.
            replacement.Commit(0);
            replacement.PendingCommit = (60, 175);
            Confirm(replacement, 120);
            Assert.Equal(3, Progress(second));
            Assert.Equal(120, replacement.SavedSeconds);
            Assert.Equal(235, await Scalar("SELECT online_seconds FROM player"));
            Confirm(replacement, 154);
            await timer.StopAsync();
            Assert.Null(entity.uOnlineTime);
            Assert.Equal(269, await Scalar("SELECT online_seconds FROM player"));
            Assert.Equal(269UL, entity.uPlayer.playerInfo.online_seconds);
            Assert.Equal(3, await Scalar("SELECT progress FROM player_task_progress WHERE task_id=1014"));
        }
        finally
        {
            await timer.StopAsync();
            SessionMgr.Instance.UnbindAuthenticatedAccount(first);
            SessionMgr.Instance.UnbindAuthenticatedAccount(second);
            GM_EntityMgr.Instance.RemovePlayer(id);
            connection.SetValue(DBService.Instance, previousConnection);
            AppContext.SetData("APP_CONFIG_FILE", previousConfig);
            ConfigurationManager.RefreshSection("appSettings");
            await Execute($"DROP DATABASE `{dbName}`");
        }
    }
}
