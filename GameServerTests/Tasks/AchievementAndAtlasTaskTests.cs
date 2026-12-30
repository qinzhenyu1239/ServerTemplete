using Framework.Core.Net;
using Game;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Chapter;
using Game.Core.GM_Config;
using Game.Core.GM_MonsterAtlas;
using Game.Core.GM_Task;
using Game.Datas.Excels;
using Game.Datas.GMEntities;
using Game.Datas.Messages;
using GameServerTests.Gacha;
using MySqlConnector;
using System.Configuration;
using System.Reflection;
using System.Text.RegularExpressions;
using Player = Game.Datas.DBEntities.Player;

namespace GameServerTests.Tasks;

[Collection("System.Threading.Tasks.Task database")]
public sealed class AchievementAndAtlasTaskTests
{
    private static ConfigSnapshot Snapshot() =>
        new(typeof(Item), new() { ["10001"] = new Item { id = 10001, type = 1 } });

    private static TaskConfiguration Missions()
    {
        static Mission Row(int id, int type, string args) => new()
        {
            ID = id.ToString(), Type = "1", Task_Type = type.ToString(), task_value = args, reward_item = "10001,1"
        };
        return TaskConfiguration.Build([new Activity
        {
            ID = "7", Activity_ID = "2", Activity_Group = "7", Activity_Priority = "1", Activity_DataID = "7",
            Activity_Cycle = "0", Activity_Switch = "1", Activity_OpenSever = "0", Activity_OpenLevel = "1"
        }], [new Activity_Data { Activity_DataID = "7", Day_Task_IDS = "5001,5016" }], [], [
            Row(1001, 1, "5"), Row(1601, 16, "3"), Row(1602, 16, "10"), Row(1701, 17, "3"),
            Row(2201, 22, "1,1"), Row(2202, 22, "1,2"), Row(2203, 22, "1,3"),
            Row(5001, 1, "1"), Row(5016, 16, "5")
        ]);
    }

    [Fact]
    public void CachedCountsIncludeClaimedAndCompletedAchievementsOnceAndIgnoreOldReportedTotals()
    {
        const long playerId = 161716;
        var snapshot = Snapshot();
        using var config = GM_ConfigMgr.Instance.Use(snapshot);
        snapshot.Tasks = Missions();
        var online = GachaMySqlTestEnvironment.AddOnlinePlayer(playerId, new Dictionary<int, long>());
        try
        {
            online.uPlayer.playerInfo = new Player { id = playerId, baseLevel = 1 };
            online.uOnlineTime = new OnlineTimeComponent(new IdSession(), DateTime.UtcNow, System.Diagnostics.Stopwatch.GetTimestamp());
            online.uMonsterAtlas = [new(11, 1, false), new(12, 1, true)];
            online.uTask = new TaskComponent
            {
                Periods = [(2, 0, 0), (5, 7, 0)],
                Progress = new()
                {
                    [(2, 0, 0, 2202)] = 1, [(2, 0, 0, 2203)] = 1,
                    [(2, 0, 0, 1602)] = 99, [(2, 0, 0, 1701)] = 99
                },
                TaskClaims = [(2, 0, 0, 2201), (2, 0, 0, 2202), (2, 0, 0, 1601), (5, 7, 0, 5001)]
            };

            long Progress(int id) => Assert.Single(GM_TaskMgr.Instance.GetTasks(playerId, 2, id)).progress;
            // 2201 has only a receipt, 2202 has both records and 2203 is still unclaimed.
            Assert.Equal(3, Progress(1602));
            Assert.Equal(2, Progress(1701));
            online.uPlayer.playerInfo.baseLevel = 5;
            Assert.Equal(4, Progress(1602));
            GM_MonsterAtlasMgr.SyncCommittedUnlocks(playerId, [13, 14], DateTime.UtcNow);
            Assert.Equal(1, online.uOnlineTime.Version);
            GM_MonsterAtlasMgr.SyncCommittedUnlocks(playerId, [], DateTime.UtcNow);
            Assert.Equal(1, online.uOnlineTime.Version);
            Assert.Equal(3, Progress(1701));
            Assert.Equal(5, Progress(1602));
            Assert.All(snapshot.Tasks.Tasks.Where(task => task.Type is 16 or 17),
                task => Assert.False(task.Matches(new TaskProgressEvent(task.Type, 1))));
        }
        finally { GM_EntityMgr.Instance.RemovePlayer(playerId); }
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task ThreeClearTiersAndHistoricalAtlasUnlocksAreClaimableWithoutClientReports()
    {
        const long playerId = 161717;
        var snapshot = Snapshot();
        using var config = GM_ConfigMgr.Instance.Use(snapshot);
        snapshot.Tasks = Missions();
        string database = "task_achievement_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = await GachaMySqlTestEnvironment.OpenConnectionAsync(builder.ConnectionString);
        Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(admin, sql);
        var connection = typeof(DBService).GetField("connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object previousConnection = connection.GetValue(DBService.Instance);
        object previousConfig = AppContext.GetData("APP_CONFIG_FILE");
        await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{database}`");
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_item", "player_monster_atlas", "player_battle_operation",
                "player_task_progress", "player_task_reward_claim", "player_activity_point_reward_claim" })
            {
                string ddl = Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` \\(.*?;", RegexOptions.Singleline).Value;
                Assert.NotEmpty(ddl);
                await Execute(ddl);
            }
            long created = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds();
            await Execute($"INSERT INTO player(id,accountId,baseLevel,createTime) VALUES({playerId},1,1,{created}),(2,1,1,{created});" +
                $"INSERT INTO player_monster_atlas(player_id,atlas_id,seen_version) VALUES({playerId},11,1),({playerId},12,0),(2,13,0)");
            builder.Database = database;
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(playerId, new Dictionary<int, long>());
            online.uPlayer.playerInfo = new Player { id = playerId, baseLevel = 1, createTime = created };
            var tasks = GM_TaskMgr.Instance;
            TaskProgressState Read(int id, int category = 2) => Assert.Single(tasks.GetTasks(playerId, category, id));
            bool ActivityDot()
            {
                using var db = DBService.Instance.GetGameInstance();
                return tasks.EvaluateTaskRedDots(db, playerId)[2013];
            }
            ReqClaimTaskReward Claim(int id, int category = 2, long period = 0) => new()
            {
                category = category, periodId = period, taskId = id, operationId = Guid.NewGuid().ToString("N")
            };

            Assert.Equal(3, Read(5001, 5).state);
            tasks.ClaimTask(playerId, Claim(5001, 5, 7));
            Assert.False(ActivityDot());
            Assert.Equal(0, Read(1602).progress);
            Assert.Equal(2, Read(1701).progress);
            foreach (int id in new[] { 1601, 1701 })
            {
                Assert.Equal((int)Respones.InvalidParams, tasks.UpdateTaskProgress(playerId, new ReqUpdateTaskProgress
                    { operationId = Guid.NewGuid().ToString("N"), taskProgress = new() { [id] = 1 } }).status);
                Assert.Throws<TaskRequestException>(() => tasks.ClaimTask(playerId, Claim(id)));
            }

            var clear = GM_ChapterMgr.ClearTaskEvents(new ChapterStageDefinition { StageId = 1, NormalStageId = 1 }, 1f);
            tasks.ApplyTaskProgress(playerId, clear);
            Assert.Equal(3, Read(1602).progress);
            Assert.Equal(3, Read(1601).state);
            Assert.Equal(1, Assert.Single(tasks.ClaimTask(playerId, Claim(1601)).Rewards).quantity);
            tasks.ClaimTask(playerId, Claim(2201));
            tasks.ApplyTaskProgress(playerId, clear);
            Assert.Equal(4, Read(1601).state);
            Assert.Equal(3, Read(1602).progress);

            await Execute($"UPDATE player SET baseLevel=5 WHERE id={playerId}");
            online.uPlayer.playerInfo.baseLevel = 5;
            Assert.Equal(4, Read(5016, 5).progress);
            Assert.Throws<TaskRequestException>(() => tasks.ClaimTask(playerId, Claim(5016, 5, 7)));
            await Execute($"INSERT INTO player_monster_atlas(player_id,atlas_id) VALUES({playerId},13)");
            GM_MonsterAtlasMgr.SyncCommittedUnlocks(playerId, [13], DateTime.UtcNow);
            Assert.Equal(3, Read(1701).state);
            Assert.Equal(5, Read(1602).progress);
            Assert.True(ActivityDot());
            var activity = Assert.Single(tasks.GetActivities(playerId, 1, 7));
            Assert.Equal(3, activity.tasks.Single(task => task.taskId == 5016).state);
            // The activity claim must also see achievement progress outside its own period.
            Assert.Equal(1, Assert.Single(tasks.ClaimTask(playerId, Claim(5016, 5, 7)).Rewards).quantity);
            Assert.False(ActivityDot());
            Assert.Equal(1, Assert.Single(tasks.ClaimTask(playerId, Claim(1701)).Rewards).quantity);
            Assert.Equal(4, Read(1701).state);
            Assert.Equal(5, Read(1602).progress);
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(playerId);
            connection.SetValue(DBService.Instance, previousConnection);
            AppContext.SetData("APP_CONFIG_FILE", previousConfig);
            ConfigurationManager.RefreshSection("appSettings");
            await Execute($"DROP DATABASE `{database}`");
        }
    }
}
