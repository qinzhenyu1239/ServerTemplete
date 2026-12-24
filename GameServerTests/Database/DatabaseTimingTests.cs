using Game.Core.Db;
using GameServerTests.Gacha;
using MySqlConnector;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace GameServerTests.Database;

public sealed class DatabaseTimingTests
{
    [Fact]
    public void DisabledByDefaultAndDisablingFlushesOnlyOnce()
    {
        var service = new DBService();
        Assert.Null(service.Timings);
        var lines = new ConcurrentQueue<string>();
        service.ConfigureTimings(true, lines.Enqueue);
        try
        {
            using (service.Timings.BeginRequest("Metadata"))
            using (var client = service.CreateClient("Server=127.0.0.1;Port=1;User ID=unused;Password=not-logged"))
                Assert.NotNull(client.Ado);
            service.ConfigureTimings(false);
            Assert.Null(service.Timings);
            var line = Assert.Single(lines.Where(x => x.Contains("operation=Metadata ")));
            Assert.Contains("Client[n=1,", line);
            Assert.DoesNotContain("not-logged", line);
        }
        finally { service.ConfigureTimings(false); }
    }

    [Fact]
    public void PlayerWaitUsesSameMonitorAndExcludesTimeHoldingIt()
    {
        var service = new DBService();
        var lines = new ConcurrentQueue<string>();
        service.ConfigureTimings(true, lines.Enqueue);
        try
        {
            using var lease = Framework.Core.Concurrency.PlayerOperationLock.Acquire(long.MinValue);
            using var held = new ManualResetEventSlim();
            using var waiting = new ManualResetEventSlim();
            var holder = new Thread(() =>
            {
                lock (lease.SyncRoot)
                {
                    held.Set();
                    waiting.Wait(3000);
                    Thread.Sleep(140);
                }
            });
            holder.Start();
            Assert.True(held.Wait(3000));
            using (service.Timings.BeginRequest("PlayerWaitProbe"))
            {
                waiting.Set();
                using (lease.Enter())
                {
                    Assert.True(Monitor.IsEntered(lease.SyncRoot));
                    using (lease.Enter()) Thread.Sleep(100);
                }
                Assert.False(Monitor.IsEntered(lease.SyncRoot));
            }
            Assert.True(holder.Join(3000));
            service.Timings.Flush();
            string sample = Assert.Single(lines.Where(x => x.Contains("operation=PlayerWaitProbe ")));
            Assert.Contains("PlayerWait[n=2,", sample);
            double Ms(string stage) => double.Parse(Regex.Match(sample, stage + @"=([\d.]+)").Groups[1].Value, CultureInfo.InvariantCulture);
            Assert.True(Ms("PlayerWait") >= 100, sample);
            Assert.True(Ms("Request") - Ms("PlayerWait") >= 80, sample);
            Assert.Contains(lines, x => x.Contains("gcPauseMs=") && x.Contains("monitorContentions="));
        }
        finally { service.ConfigureTimings(false); }
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task SeparatesConnectionContentionCommandAndReaderLifetime()
    {
        var service = new DBService();
        var lines = new ConcurrentQueue<string>();
        var cs = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString())
        {
            MaximumPoolSize = 1, MinimumPoolSize = 0, ConnectionTimeout = 5
        }.ConnectionString;
        service.ConfigureTimings(true, lines.Enqueue);
        try
        {
            using var first = service.CreateClient(cs);
            using var blocker = new MySqlConnection(first.Ado.Connection.ConnectionString);
            Assert.Equal(1u, new MySqlConnectionStringBuilder(blocker.ConnectionString).MaximumPoolSize);
            await blocker.OpenAsync();
            using (service.Timings.BeginRequest("ReadProbe"))
            using (var db = service.CreateClient(cs))
            {
                var release = Task.Run(async () => { await Task.Delay(160); await blocker.CloseAsync(); });
                using (var reader = db.Ado.GetDataReader("SELECT SLEEP(0.060) AS private_column"))
                {
                    await release;
                    await Task.Delay(110);
                    Assert.True(reader.Read());
                }
            }
            using (service.Timings.BeginRequest("PrepareProbe"))
            using (var db = service.CreateClient(cs))
            {
                DatabaseTimings.BeginSql(db);
                Thread.Sleep(115);
                Assert.Equal(1, db.Ado.GetInt("SELECT 1"));
            }
            using (service.Timings.BeginRequest("TransactionProbe"))
            using (var db = service.CreateClient(cs))
            {
                db.Ado.BeginTran();
                Assert.Equal(42, db.Ado.GetInt("SELECT 42"));
                db.Ado.CommitTran();
                db.Ado.BeginTran();
                db.Ado.RollbackTran();
            }
            using (service.Timings.BeginRequest("FailedProbe"))
            using (var db = service.CreateClient(cs))
            {
                Assert.ThrowsAny<Exception>(() => db.Ado.GetInt("SELECT missing_private_column"));
                Assert.Equal(7, db.Ado.GetInt("SELECT 7"));
            }
            service.Timings.Flush();
            string Line(string name) => Assert.Single(lines.Where(s => s.Contains($"operation={name} ")));
            string read = Line("ReadProbe");
            foreach (var stage in new[] { "Open", "Execute", "Read" })
                Assert.Contains($"{stage}[n=1,", read);
            double Ms(string stage) => double.Parse(Regex.Match(read, stage + @"=([\d.]+)").Groups[1].Value, CultureInfo.InvariantCulture);
            Assert.True(Ms("Open") >= 100, read);
            Assert.True(Ms("Execute") >= 45, read);
            Assert.True(Ms("Read") >= 90, read);
            Assert.True(Ms("Open") + Ms("Execute") + Ms("Read") <= Ms("Request") + 1, read);
            Assert.Contains("CloseTail[n=1,", read);
            string prepare = Line("PrepareProbe");
            Assert.Contains("SqlPrepare[n=1,", prepare);
            Assert.Contains("CloseTail[n=1,", prepare);
            Assert.True(double.Parse(Regex.Match(prepare, @"SqlPrepare=([\d.]+)").Groups[1].Value, CultureInfo.InvariantCulture) >= 100, prepare);
            string transaction = Line("TransactionProbe");
            Assert.Contains("CloseTail[n=1,", transaction);
            Assert.Contains("Commit[n=1,", transaction);
            Assert.Contains("Rollback[n=1,", transaction);
            Assert.DoesNotContain("Read[n=", transaction);
            Assert.Contains("errors=1 ", Line("FailedProbe"));
            Assert.All(lines, s => Assert.DoesNotContain("private_column", s));
        }
        finally { service.ConfigureTimings(false); }
    }
}
