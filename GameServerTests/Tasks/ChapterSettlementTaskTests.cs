using Game;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Chapter;
using Game.Core.GM_Config;
using Game.Core.GM_Task;
using Game.Datas.Excels;
using Game.Datas.Messages;
using GameServerTests.Gacha;
using MySqlConnector;
using System.Configuration;
using System.Reflection;
using System.Text.RegularExpressions;
using Player = Game.Datas.DBEntities.Player;

namespace GameServerTests.Tasks;

[Collection("System.Threading.Tasks.Task database")]
public sealed class ChapterSettlementTaskTests
{
    private static ChapterStageDefinition Stage(bool nightmare) => new()
    {
        StageId = nightmare ? 10001 : 1, NormalStageId = 1, IsNightmare = nightmare,
        MaxWave = 20, DropsByWave = new Dictionary<int, IReadOnlyList<int>>()
    };

    [Theory]
    [InlineData(0f, 1)]
    [InlineData(0.5f, 1)]
    [InlineData(0.50000006f, 2)]
    [InlineData(0.99999994f, 2)]
    [InlineData(1f, 3)]
    public void ClearUsesStrictHalfHealthAndExactFullHealth(float hp, int tiers)
    {
        var events = GM_ChapterMgr.ClearTaskEvents(Stage(false), hp);
        Assert.Equal(1, Assert.Single(events, e => e.Type == 14).SubjectId);
        Assert.Equal(Enumerable.Range(1, tiers), events.Where(e => e.Type == 22).Select(e => e.Variant).Order());
        Assert.All(events.Where(e => e.Type == 22), e => Assert.Equal(1, e.SubjectId));
        Assert.Equal(tiers == 3 ? 1 : 0, events.Count(e => e.Type == 12));
        Assert.Equal(tiers == 3 ? 1 : 0, events.Count(e => e.Type == 13));
    }

    private static TaskConfiguration Missions()
    {
        static Mission Row(int id, int type, string args) => new()
        {
            ID = id.ToString(), Type = "1", Task_Type = type.ToString(), task_value = args, reward_item = "10001,1"
        };
        return TaskConfiguration.Build([], [], [], [
            Row(1201, 12, "3,1"), Row(1202, 12, "3,2"),
            Row(1301, 13, "1,1"), Row(1302, 13, "10001,2"), Row(1303, 13, "2,1"), Row(1304, 13, "1,2"),
            Row(2201, 22, "1,1"), Row(2202, 22, "1,2"), Row(2203, 22, "1,3"), Row(2204, 22, "10001,3")
        ]);
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task OnlyNewVictoriesCreditTasksInTheSettlementTransaction()
    {
        const long playerId = 121322;
        var snapshot = new ConfigSnapshot(typeof(Item), new() { ["10001"] = new Item { id = 10001, type = 1 } })
        {
            Chapters = new ChapterConfiguration
            {
                Stages = new[] { Stage(false), Stage(true) }.ToDictionary(stage => stage.StageId),
                NormalStageIds = [1], NightmareByNormal = new Dictionary<int, int> { [1] = 10001 }
            }
        };
        using var config = GM_ConfigMgr.Instance.Use(snapshot);
        snapshot.Tasks = Missions();
        string database = "task_clear_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = await GachaMySqlTestEnvironment.OpenConnectionAsync(builder.ConnectionString);
        Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(admin, sql);
        Task<long> Scalar(string sql) => GachaMySqlTestEnvironment.ReadScalarAsync(admin, sql);
        var connection = typeof(DBService).GetField("connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object previousConnection = connection.GetValue(DBService.Instance);
        object previousConfig = AppContext.GetData("APP_CONFIG_FILE");
        await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{database}`");
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_battle", "player_battle_operation", "player_chapter_progress",
                "player_task_progress", "player_task_reward_claim" })
            {
                string ddl = Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` \\(.*?;", RegexOptions.Singleline).Value;
                Assert.NotEmpty(ddl);
                await Execute(ddl);
            }
            long created = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds();
            await Execute($"INSERT INTO player(id,accountId,baseLevel,mainStage,createTime) VALUES({playerId},1,1,1,{created})");
            await Execute("INSERT INTO player_battle(battle_id,player_id,battle_type,stage_id,started_at,expires_at) VALUES " +
                string.Join(",", Enumerable.Range(1, 5).Select(id =>
                    $"({id},{playerId},1,{(id == 5 ? 10001 : 1)},UTC_TIMESTAMP()-INTERVAL 30 SECOND,UTC_TIMESTAMP()+INTERVAL 1 HOUR)")));
            builder.Database = database;
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(playerId, new Dictionary<int, long>());
            online.uPlayer.playerInfo = new Player { id = playerId, baseLevel = 1, mainStage = 1, createTime = created };
            var tasks = GM_TaskMgr.Instance;
            void Check(long normalClears, long nightmareClears, params int[] claimable)
            {
                var rows = tasks.GetTasks(playerId, 2);
                Assert.Equal(normalClears, Assert.Single(rows, row => row.taskId == 1201).progress);
                Assert.Equal(nightmareClears, Assert.Single(rows, row => row.taskId == 1202).progress);
                Assert.Equal(claimable, rows.Where(row => row.state == 3).Select(row => row.taskId).Order());
            }
            int Settle(int id, float hp, string operation = null, int result = 1) =>
                GM_ChapterMgr.Instance.Settle(playerId, id, result, 20, 30,
                    operation ?? Guid.NewGuid().ToString("N"), remainingHp: hp).Status;

            foreach (var task in snapshot.Tasks.Tasks)
                Assert.Equal((int)Respones.InvalidParams, tasks.UpdateTaskProgress(playerId, new ReqUpdateTaskProgress
                    { operationId = Guid.NewGuid().ToString("N"), taskProgress = new() { [task.Id] = 1 } }).status);
            Assert.Equal((int)Respones.OK, Settle(1, 1f, result: 2));
            Check(0, 0);
            Assert.Equal((int)Respones.OK, Settle(2, 0.5f));
            // A different operation ID cannot upgrade the outcome of a settled battle.
            Assert.Equal((int)Respones.OK, Settle(2, 1f));
            Check(0, 0, 2201);

            string operation = Guid.NewGuid().ToString("N");
            await Execute("CREATE TRIGGER reject_tasks BEFORE INSERT ON player_task_progress FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rollback stage settlement'");
            Assert.NotEqual((int)Respones.OK, Settle(3, 1f, operation));
            Assert.Equal(0, await Scalar("SELECT status FROM player_battle WHERE battle_id=3"));
            Check(0, 0, 2201);
            await Execute("DROP TRIGGER reject_tasks");
            Assert.Equal((int)Respones.OK, Settle(3, 1f, operation));
            Assert.Equal((int)Respones.OK, Settle(3, 1f, operation));
            Assert.Equal((int)Respones.EconomicOperationConflict, Settle(3, 0.9f, operation));
            Assert.Equal((int)Respones.OK, Settle(3, 1f));
            Check(1, 0, 1301, 2201, 2202, 2203);
            Assert.Equal((int)Respones.OK, Settle(4, 1f));
            Assert.Equal((int)Respones.OK, Settle(5, 1f));
            tasks.InvalidateTaskComponent(playerId);
            Check(2, 1, 1301, 1302, 2201, 2202, 2203, 2204);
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
