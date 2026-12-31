using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Config;
using Game.Core.GM_Task;
using Game.Core.GM_Trap;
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
public sealed class TrapLayoutTaskTests
{
    private static TaskConfiguration Missions()
    {
        static Mission Row(int id, int type, string arguments) => new()
        {
            ID = id.ToString(), Type = "1", Task_Type = type.ToString(), task_value = arguments, reward_item = "10001,1"
        };
        return TaskConfiguration.Build([], [], [], [
            Row(901, 9, "4,3"), Row(902, 10, "4,3,2"), Row(903, 9, "1,1"), Row(904, 10, "1,3,1")
        ]);
    }

    private static void ConfigureTraps()
    {
        static Trap Row(int id, int type, int quality, int width = 1) => new()
        {
            ID = id.ToString(), TrapID = id.ToString(), Level = "1", Type = type.ToString(),
            TrapLevel = quality.ToString(), Count = width.ToString(), HorVer = $"{width}|1", Cost = "1"
        };
        Trap[] traps = [Row(41, 4, 3, 2), Row(51, 5, 4), Row(61, 6, 2), Row(11, 1, 3)];
        var cells = Enumerable.Range(0, 32).Select(i => new TrapGrid
        {
            ID = i + 1, UnlockOrder = i + 1, Row = i / 4, Column = i % 4,
            DefaultUnlock = (i < 6).ToString(), UnlockCost = i < 6 ? "" : "10001,1000"
        });
        GM_TrapMgr.Instance.Configure(new TrapConfiguration(traps));
        GM_TrapLayoutMgr.Instance.Configure(new TrapLayoutConfiguration(cells,
            [new LevelRole { ID = "1", ElectricQuantity = "100" }], traps));
    }

    [Fact]
    public void CountsPlacementsByFirstLevelTypeAndQualityOnlyOncePerTrap()
    {
        var traps = new TrapConfiguration([
            new Trap { TrapID = "321", Level = "1", Type = "5", TrapLevel = "4" },
            new Trap { TrapID = "321", Level = "2", Type = "0", TrapLevel = "4" },
            new Trap { TrapID = "322", Level = "1", Type = "6", TrapLevel = "2" }
        ]);
        var deployed = traps.Deployment([new(321, [1, 2]), new(321, [3, 4]), new(322, [5])]);
        var goals = Missions().Tasks;
        Assert.Equal(new long[] { 2, 1, 0, 0 }, goals.Select(task => task.DeploymentProgress(deployed)));
        Assert.All(goals, task => Assert.False(task.AllowsClientProgress));
    }

    [Theory]
    [InlineData("9", "1")]
    [InlineData("9", "1,0")]
    [InlineData("9", "1,1,3")]
    [InlineData("10", "1,2")]
    [InlineData("10", "1,,2")]
    [InlineData("10", "1,-2,3")]
    public void InvalidLayoutRequirementsRejectTheMission(string type, string arguments)
    {
        var row = new Mission { ID = "901", Type = "1", Task_Type = type, task_value = arguments, reward_item = "10001,1" };
        Assert.Throws<InvalidOperationException>(() => TaskConfiguration.Build([], [], [], [row]));
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task SavedLayoutReplacesPartialCountsAndKeepsCompletedTasksUntilClaimed()
    {
        const long playerId = 910;
        var snapshot = new ConfigSnapshot(typeof(Item), new() { ["10001"] = new Item { id = 10001, type = 1 } })
            { Tasks = TaskConfiguration.Build([], [], [], []) };
        using var config = GM_ConfigMgr.Instance.Use(snapshot);
        ConfigureTraps();
        string database = "task_layout_" + Guid.NewGuid().ToString("N");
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
            foreach (string table in new[] { "player", "player_trap", "player_trap_layout", "player_item",
                "player_battle_operation", "player_task_progress", "player_task_reward_claim" })
            {
                string ddl = Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` \\(.*?;", RegexOptions.Singleline).Value;
                Assert.NotEmpty(ddl);
                await Execute(ddl);
            }
            long created = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds();
            await Execute($"INSERT INTO player(id,accountId,baseLevel,createTime) VALUES({playerId},1,1,{created});" +
                $"INSERT INTO player_trap(player_id,trap_id,level) VALUES({playerId},41,1),({playerId},51,1),({playerId},61,1),({playerId},11,1)");
            builder.Database = database;
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(playerId, new Dictionary<int, long>());
            online.uPlayer.playerInfo = new Player { id = playerId, baseLevel = 1, createTime = created };
            var tasks = GM_TaskMgr.Instance;
            var layouts = GM_TrapLayoutMgr.Instance;
            void Save(ulong version, params TrapPlacement[] placements)
            {
                var result = layouts.Save(playerId, version, placements);
                Assert.Equal(TrapLayoutStatus.Success, result.Status);
                Assert.Equal(version + 1, result.Layout.Version);
            }
            void Check(long typeCount, long qualityCount)
            {
                var rows = tasks.GetTasks(playerId, 2).OrderBy(row => row.taskId).ToArray();
                Assert.Equal(new long[] { 3, 2, 1, 1 }, rows.Select(row => row.target));
                Assert.Equal(new[] { typeCount, qualityCount, 1L, 1L }, rows.Select(row => row.progress));
            }
            ReqClaimTaskReward Claim(int id) => new() { category = 2, taskId = id, operationId = Guid.NewGuid().ToString("N") };

            TrapPlacement wide = new(41, [1, 2]), defense = new(51, [3]), health = new(61, [4]), attack = new(11, [5]);
            Save(0, wide, health, attack);
            snapshot.Tasks = Missions(); // The first placement predates all four missions.
            Assert.Equal(2, Assert.Single(tasks.GetTasks(playerId, 2, 901)).progress);
            Assert.Equal(1, Assert.Single(tasks.GetTasks(playerId, 2, 902)).progress);
            foreach (int id in new[] { 901, 902 })
                Assert.Equal((int)Game.Respones.InvalidParams, tasks.UpdateTaskProgress(playerId, new ReqUpdateTaskProgress
                    { operationId = Guid.NewGuid().ToString("N"), taskProgress = new() { [id] = 1 } }).status);

            Save(1, wide);
            Check(1, 1); // The two-cell trap counts once. The two attack goals survive removal before their first query.
            var retry = layouts.Save(playerId, 1, [wide]);
            Assert.Equal(TrapLayoutStatus.Success, retry.Status);
            Assert.Equal(2UL, retry.Layout.Version);
            Assert.Equal(TrapLayoutStatus.Conflict, layouts.Save(playerId, 1, [wide, defense, health]).Status);
            Assert.Equal(TrapLayoutStatus.Invalid, layouts.Save(playerId, 2, [wide, wide]).Status);
            Check(1, 1);
            Save(2);
            Check(0, 0);
            Assert.Throws<TaskRequestException>(() => tasks.ClaimTask(playerId, Claim(902)));

            // Types 4/5/6 share one group. Quality 4 qualifies for quality 3, but quality 2 does not.
            Save(3, wide, defense, health);
            Save(4); // No read between deployment and removal.
            online.uTrapLayout = null;
            tasks.InvalidateTaskComponent(playerId);
            Check(3, 2);
            foreach (int id in new[] { 901, 902 })
            {
                Assert.Equal(1, Assert.Single(tasks.ClaimTask(playerId, Claim(id)).Rewards).quantity);
                Assert.Equal(4, Assert.Single(tasks.GetTasks(playerId, 2, id)).state);
            }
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
