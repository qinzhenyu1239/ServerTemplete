using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Config;
using Game.Core.GM_Equipment;
using Game.Core.GM_Task;
using Game.Datas.Excels;
using Game.Datas.GMEntities;
using GameServerTests.Gacha;
using MySqlConnector;
using System.Text.RegularExpressions;
using Player = Game.Datas.DBEntities.Player;

namespace GameServerTests.Tasks;

[Collection("System.Threading.Tasks.Task database")]
public sealed class EquipmentSlotTaskTests
{
    private static ConfigSnapshot Snapshot() =>
        new(typeof(Item), new() { ["10001"] = new Item { id = 10001, type = 1 } });

    private static Mission Mission33(int id, string args) => new()
    {
        ID = id.ToString(), Type = "1", Task_Type = "33", task_value = args, reward_item = "10001,1"
    };

    private static EquipmentComponent Slots(params int[] levels) => new()
    {
        isLoaded = true,
        slots = levels.Select((level, i) => new EquipmentSlotSnapshot { SlotType = i + 1, SlotLevel = level })
            .ToDictionary(slot => slot.SlotType)
    };

    [Fact]
    public void CountsDistinctSlotsAtOrAboveTheRequiredLevelEvenWhenUnequipped()
    {
        const long id = 330331;
        var snapshot = Snapshot();
        using var config = GM_ConfigMgr.Instance.Use(snapshot);
        snapshot.Tasks = TaskConfiguration.Build([], [], [], [
            Mission33(3301, "3,10"), Mission33(3302, "1,10"), Mission33(3303, "6,1")]);
        var online = GachaMySqlTestEnvironment.AddOnlinePlayer(id, new Dictionary<int, long>());
        try
        {
            online.uPlayer.playerInfo = new Player { id = id, baseLevel = 1 };
            online.uEquipment = Slots(0, 9, 10, 100, 0, 0);
            online.uTask = new TaskComponent
            {
                Periods = [(2, 0, 0)], Progress = new() { [(2, 0, 0, 3301)] = 99 }, TaskClaims = []
            };

            var tasks = GM_TaskMgr.Instance.GetTasks(id, 2).ToDictionary(task => task.taskId);
            Assert.Equal((2L, 3L, 2), (tasks[3301].progress, tasks[3301].target, tasks[3301].state));
            Assert.Equal((1L, 3), (tasks[3302].progress, tasks[3302].state));
            Assert.Equal(3, tasks[3303].progress);
            Assert.All(snapshot.Tasks.Tasks, task =>
            {
                Assert.False(task.AllowsClientProgress);
                Assert.False(task.Matches(new TaskProgressEvent(33, 1)));
            });

            // Replacing the equipment snapshot after an upgrade must suffice even with a warm task cache.
            online.uEquipment = Slots(0, 10, 10, 100, 0, 0);
            var updated = Assert.Single(GM_TaskMgr.Instance.GetTasks(id, 2, 3301));
            Assert.Equal((3L, 3), (updated.progress, updated.state));
        }
        finally { GM_EntityMgr.Instance.RemovePlayer(id); }
    }

    [DatabaseFact, Trait("Category", "Database")]
    public async Task TransactionReadsHistoricalAndPendingSlotLevelsWithoutPublishingThem()
    {
        const long id = 330332;
        using var config = GM_ConfigMgr.Instance.Use(Snapshot());
        string database = "task_slots_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = await GachaMySqlTestEnvironment.OpenConnectionAsync(builder.ConnectionString);
        Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(admin, sql);
        await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{database}`");
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_equipment_slot" })
                await Execute(Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` [(].*?;", RegexOptions.Singleline).Value);
            await Execute($"INSERT INTO player(id,accountId) VALUES({id},1),(2,2);" +
                $"INSERT INTO player_equipment_slot(player_id,slot_type,slot_level) VALUES({id},2,9),({id},6,10),(2,1,100)");
            builder.Database = database;
            using var db = DBService.Instance.CreateClient(builder.ConnectionString);
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(id, new Dictionary<int, long>());
            online.uPlayer.playerInfo = new Player { id = id, baseLevel = 1 };
            online.uEquipment = Slots(0, 0, 0, 0, 0, 0);
            var task = Assert.Single(TaskConfiguration.Build([], [], [], [Mission33(3301, "2,10")]).Tasks);
            long Count() => new GM_TaskMgr.LevelProgress(online.uPlayer.playerInfo, db).Resolve(task, 0);
            db.Ado.BeginTran();
            try
            {
                Assert.Equal(new[] { 0, 9, 0, 0, 0, 10 }, GM_EquipmentMgr.Instance.TaskLevels(id, db));
                Assert.Equal(1, Count());
                db.Ado.ExecuteCommand("UPDATE player_equipment_slot SET slot_level=10 WHERE player_id=@id AND slot_type=2", new { id });
                Assert.Equal(2, Count());
                Assert.All(GM_EquipmentMgr.Instance.TaskLevels(id, null), level => Assert.Equal(0, level));
            }
            finally { db.Ado.RollbackTran(); }
            Assert.Equal(1, Count());
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(id);
            await Execute($"DROP DATABASE `{database}`");
        }
    }
}
