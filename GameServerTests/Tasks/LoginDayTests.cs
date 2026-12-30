using Framework.Core.Net;
using Game.Core.Db;
using Game.Core.GM_Config;
using Game.Core.GM_Task;
using Game.Datas.Excels;
using Game.Datas.GMEntities;
using GameServerTests.Gacha;
using MySqlConnector;
using System.Text.RegularExpressions;
using Player = Game.Datas.DBEntities.Player;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace GameServerTests.Tasks;

[Collection("System.Threading.Tasks.Task database")]
public sealed class LoginDayTests
{
    internal static TaskConfiguration Configuration()
    {
        var rows = new[]
        {
            (Id: "2", Cycle: "0", Tasks: "1:1015|7:1071"),
            (Id: "3", Cycle: "1", Tasks: "2001"),
            (Id: "4", Cycle: "2", Tasks: "2101"),
            (Id: "6", Cycle: "3", Tasks: "2301"),
            (Id: "7", Cycle: "0", Tasks: "9001")
        };
        return TaskConfiguration.Build(rows.Select(row => new Activity
        {
            ID = row.Id, Activity_ID = row.Cycle == "0" ? "2" : "1", Activity_Group = row.Id,
            Activity_Priority = "1", Activity_DataID = row.Id, Activity_Cycle = row.Cycle,
            Activity_Switch = row.Id == "7" ? "0" : "1", Activity_OpenSever = "0", Activity_OpenLevel = "1"
        }).ToArray(), rows.Select(row => new Activity_Data
        {
            Activity_DataID = row.Id, Day_Task_IDS = row.Tasks
        }).ToArray(), [], new[] { 1015, 1071, 2001, 2101, 2301, 9001 }.Select(id => new Mission
        {
            ID = id.ToString(), Task_Type = id == 1015 ? "11" : "23",
            task_value = id switch { 1015 => "3,3", 2001 => "1", 2101 => "2", 2301 => "5", _ => "7" },
            reward_item = "10001,10"
        }).ToArray());
    }

    [Fact]
    public void OnlyTheServerMayCreditLoginDays()
    {
        var tasks = Configuration().Tasks;
        Assert.All(tasks.Where(task => task.Type == 23), task =>
        {
            Assert.False(task.AllowsClientProgress);
            Assert.False(task.Matches(new TaskProgressEvent(23, 1)));
        });
        Assert.True(tasks.Single(task => task.Id == 1015).AllowsClientProgress);
    }

    [Fact]
    public void FirstPacketAfterMidnightDoesNotNeedAWholeOnlineSecond()
    {
        var start = new DateTime(2026, 12, 29, 15, 59, 59, 800, DateTimeKind.Utc);
        var session = new IdSession();
        session.MarkValidActivity();
        var timer = new OnlineTimeComponent(session, start, session.LastValidActivityTimestamp - Stopwatch.Frequency / 2);
        Assert.True(timer.LoginDue(start));
        timer.MarkLoginDay(start);
        Assert.False(timer.LoginDue(start.AddMilliseconds(199)));
        Assert.Equal(0, timer.ConfirmedSeconds);
        Assert.True(timer.LoginDue(timer.ConfirmedUtc));
        timer.MarkLoginDay(timer.ConfirmedUtc);
        Assert.False(timer.LoginDue(timer.ConfirmedUtc.AddHours(10)));
        Assert.False(timer.Due(1)); // Rounding play time to seconds must not signal the same midnight twice.
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task LoginDaysUseRoleAndBeijingDateInsideTheCallersTransaction()
    {
        using var config = GM_ConfigMgr.Instance.Use(new ConfigSnapshot(1) { Tasks = Configuration() });
        string name = "task_login_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = await GachaMySqlTestEnvironment.OpenConnectionAsync(builder.ConnectionString);
        Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(admin, sql);
        Task<long> Scalar(string sql) => GachaMySqlTestEnvironment.ReadScalarAsync(admin, sql);
        await Execute($"CREATE DATABASE `{name}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{name}`");
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_task_progress", "player_task_reward_claim" })
            {
                string ddl = Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` \\(.*?;", RegexOptions.Singleline).Value;
                Assert.NotEmpty(ddl);
                await Execute(ddl);
            }
            // Tuesday December 29 at midnight in Beijing. There is deliberately no sign-in table.
            var first = new DateTime(2026, 12, 28, 16, 0, 0, DateTimeKind.Utc);
            long created = new DateTimeOffset(first).ToUnixTimeSeconds();
            await Execute($"INSERT INTO player(id,accountId,baseLevel,createTime) VALUES(51,51,1,{created}),(52,51,1,{created})");
            builder.Database = name;
            using var db = DBService.Instance.CreateClient(builder.ConnectionString);
            int Login(long id, DateTime utc, bool rollback = false)
            {
                db.Ado.BeginTran();
                var role = db.Ado.SqlQuery<Player>("SELECT id,accountId,baseLevel,createTime FROM player WHERE id=@id FOR UPDATE",
                    new { id }).Single();
                var pending = GM_TaskMgr.Instance.ApplyLoginDayLocked(db, role, utc);
                if (rollback) db.Ado.RollbackTran();
                else db.Ado.CommitTran();
                return pending.Count;
            }

            Assert.Equal(4, Login(51, first, rollback: true));
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_task_progress"));
            Assert.Equal(4, Login(51, first));
            Assert.Equal(0, Login(51, first));
            Assert.Equal(0, Login(51, first.AddDays(1).AddSeconds(-1))); // Different UTC dates, same local day.
            Assert.Equal(4, Login(52, first.AddHours(12)));
            Assert.Equal(8, await Scalar("SELECT COUNT(*) FROM player_task_progress WHERE progress=1"));
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_task_progress WHERE task_id IN (1015,9001)"));

            // A claim remains final even if the configured target now exceeds stored progress.
            await Execute("INSERT INTO player_task_reward_claim(player_id,task_category,period_id,cycle_start_at," +
                "reward_kind,target_id,reward_snapshot_json,claimed_at) SELECT player_id,task_category,period_id," +
                "cycle_start_at,1,task_id,'[]',updated_at FROM player_task_progress WHERE player_id=52 AND task_id=2301");
            Assert.Equal(3, Login(52, first.AddDays(2))); // Wednesday skipped.
            Assert.Equal(1, await Scalar("SELECT progress FROM player_task_progress WHERE player_id=52 AND task_id=2301"));
            Assert.Equal(2, await Scalar("SELECT progress FROM player_task_progress WHERE player_id=52 AND task_id=2101"));

            Assert.Equal(4, Login(51, first.AddDays(1))); // Exactly midnight, same UTC date as the last attempt.
            Assert.Equal(0, Login(51, first.AddHours(12))); // A delayed retry cannot credit yesterday again.
            Assert.Equal(2, await Scalar("SELECT COUNT(*) FROM player_task_progress WHERE player_id=51 AND task_id=2001 AND progress=1"));
            Assert.Equal(3, Login(51, first.AddDays(3))); // Friday January 1, weekly goal already reached.
            Assert.Equal(2, await Scalar("SELECT progress FROM player_task_progress WHERE player_id=51 AND task_id=2101 AND completed_at IS NOT NULL"));
            long january = new DateTimeOffset(first.AddDays(3)).ToUnixTimeSeconds();
            Assert.Equal(1, await Scalar($"SELECT progress FROM player_task_progress WHERE player_id=51 AND task_id=2301 AND cycle_start_at={january}"));
            Assert.Equal(4, Login(51, first.AddDays(6))); // Monday January 4.
            long monday = new DateTimeOffset(first.AddDays(6)).ToUnixTimeSeconds();
            Assert.Equal(1, await Scalar($"SELECT progress FROM player_task_progress WHERE player_id=51 AND task_id=2101 AND cycle_start_at={monday}"));
            Assert.Equal(2, await Scalar($"SELECT progress FROM player_task_progress WHERE player_id=51 AND task_id=2301 AND cycle_start_at={january}"));
            Assert.Equal(4, await Scalar("SELECT progress FROM player_task_progress WHERE player_id=51 AND task_id=1071 AND cycle_start_at=0"));
            Assert.Equal(2, await Scalar("SELECT progress FROM player_task_progress WHERE player_id=52 AND task_id=1071 AND cycle_start_at=0"));
        }
        finally
        {
            await Execute($"DROP DATABASE `{name}`");
        }
    }
}
