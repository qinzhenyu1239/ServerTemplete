using System.Configuration;
using System.Reflection;
using System.Text.RegularExpressions;
using Framework.Core.Serializer;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Chapter;
using Game.Core.GM_Trap;
using Game.Core.GM_Task;
using Game.Core.GM_Config;
using Game.Datas.Excels;
using Game.Datas.Messages;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests;

public sealed class TrapTests
{
    [Fact]
    public void ExportedConfigurationUsesUnlockCostThenCurrentLevelPrice()
    {
        var config = LoadConfiguration();
        Assert.Equal(62, config.TrapIds.Count());
        Assert.Equal(new[] { new TrapItem(10001, 2000) }, config.Describe(1, 0, (_, _) => false).Costs);
        Assert.Equal(new[] { new TrapItem(10001, 1000), new TrapItem(10003, 50) }, config.Describe(1, 1, (_, _) => false).Costs);
        var chapter = new TrapConfiguration(new[]
            { new Trap { TrapID = "1", Level = "1", TrapLevel = "1", Chapter = "1,2", Unlock = "10001,0" } });
        Assert.False(chapter.Describe(1, 0, (_, _) => false).ChapterMet);
        Assert.True(chapter.Describe(1, 0, (type, stage) => type == 1 && stage == 2).ChapterMet);
        Assert.Empty(chapter.Describe(1, 0, (_, _) => true).Costs);
    }

    [Fact]
    public void ShortagePreservesConfiguredOrderAndRoundTripsItemId()
    {
        var config = new TrapConfiguration(new[]
        {
            new Trap { TrapID = "2", Level = "1", TrapLevel = "1", Unlock = "10013,2|10010,5|10013,3" }
        });
        var costs = config.Describe(2, 0, (_, _) => true).Costs;
        Assert.Equal(new[] { new TrapItem(10013, 5), new TrapItem(10010, 5) }, costs);
        var response = new ResChangeTrap { status = (int)TrapStatus.InsufficientItems, missingItemId = costs[0].ItemId };
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(response, stream, out string error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ResChangeTrap), stream, out var message, out error), error);
        Assert.Equal(10013, Assert.IsType<ResChangeTrap>(message).missingItemId);
    }

    [Fact]
    public void ProtocolPreservesOperationAndZeroBalance()
    {
        var response = new ResChangeTrap
        {
            status = 1, operationId = Guid.NewGuid().ToString("N"),
            trap = new() { trapId = 1, level = 2, chapterMet = true },
            items = new() { new() { itemId = 10001, quantity = 0 } }
        };
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(response, stream, out string error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ResChangeTrap), stream, out var message, out error), error);
        var result = Assert.IsType<ResChangeTrap>(message);
        Assert.Equal(response.operationId, result.operationId);
        Assert.True(result.trap.chapterMet);
        Assert.Equal(2, result.trap.level);
        Assert.Equal(0, Assert.Single(result.items).quantity);
    }

    [DatabaseFact]
    public async Task UnlockAndConcurrentUpgradePersistAndDeductOnlyOnce()
    {
        string database = "codex_trap_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var db = new MySqlConnection(builder.ConnectionString);
        await db.OpenAsync();
        var field = typeof(DBService).GetField("connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object oldConnection = field.GetValue(DBService.Instance);
        var chapterField = typeof(GM_ChapterMgr).GetProperty("configuration", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object oldChapter = chapterField.GetValue(GM_ChapterMgr.Instance);
        var manager = GM_TrapMgr.Instance;
        var previousTasks = GM_ConfigMgr.Instance.Current.Tasks;
        try
        {
            await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4; USE `{database}`");
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_item", "player_chapter_progress", "player_task_progress", "player_task_reward_claim" })
            {
                var definition = Regex.Match(schema, $@"CREATE TABLE IF NOT EXISTS `{table}` \([\s\S]+?\) ENGINE=[^;]+;");
                Assert.True(definition.Success, table);
                await Execute(definition.Value);
            }
            await Execute("INSERT INTO player(id,mainStage,baseLevel,resonance_exp,resonanceLevel) VALUES(1,1,1,19,1);" +
                "INSERT INTO player_item(player_id,item_id,quantity) VALUES(1,10001,5000),(1,10003,50)");
            string ddl = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/20261207_004_player_trap.sql"));
            await Execute(ddl);
            await Execute(ddl);
            await Execute(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/20261216_001_business_item_snapshots.sql")));
            builder.Database = database;
            field.SetValue(DBService.Instance, new ConnectionStringSettings("connGameDataStr", builder.ConnectionString));
            GM_EntityMgr.Instance.Init();
            GM_ChapterMgr.Instance.Configure(ChapterConfiguration.Build(
                ExcelUtils.GetConfigDatas<ChapterOverall>(nameof(ChapterOverall)),
                ExcelUtils.GetConfigDatas<Stagedrop>(nameof(Stagedrop)), _ => true));
            Game.Entries.Modules.ResonanceModule.Instance.Init();
            manager.Configure(LoadConfiguration());

            GM_ConfigMgr.Instance.Writable.Tasks = TaskConfiguration.Build([
                new Activity { ID = "5", Activity_ID = "2", Activity_Group = "104", Activity_Priority = "1",
                    Activity_DataID = "5", ResourcesName = "MainQuestUI", Activity_Switch = "1",
                    Activity_OpenSever = "0", Activity_OpenLevel = "1" }
            ], [new Activity_Data { Activity_DataID = "5", Day_Task_IDS = "2202" }], [], [
                new Mission { ID = "2202", Task_Type = "5", task_value = "1", reward_item = "10001,1" },
                new Mission { ID = "1010", Type = "1", Task_Type = "5", task_value = "5", reward_item = "10001,1" },
                new Mission { ID = "1037", Type = "1", Task_Type = "7", task_value = "3,2", reward_item = "10001,1" }
            ]);
            Assert.Equal(0, CurrentLevel());
            var unlock = Command(0);
            Assert.Equal(TrapStatus.Success, manager.Change(unlock).Status);
            Assert.Equal(1, CurrentLevel());
            Assert.Equal(0, await GachaMySqlTestEnvironment.ReadScalarAsync(db, "SELECT COUNT(*) FROM player_task_progress"));
            Assert.Equal(20, await GachaMySqlTestEnvironment.ReadScalarAsync(db, "SELECT resonance_exp FROM player WHERE id=1"));
            Assert.Equal(2, await GachaMySqlTestEnvironment.ReadScalarAsync(db, "SELECT resonanceLevel FROM player WHERE id=1"));
            Assert.Equal(3000, await Gold());
            Assert.Equal(TrapStatus.Success, manager.Change(unlock).Status);
            Assert.Equal(3000, await Gold());

            var first = Command(1);
            var second = Command(1);
            var results = await Task.WhenAll(Task.Run(() => manager.Change(first)), Task.Run(() => manager.Change(second)));
            Assert.Single(results, row => row.Status == TrapStatus.Success);
            Assert.Single(results, row => row.Status == TrapStatus.LevelChanged);
            var winner = results[0].Status == TrapStatus.Success ? first : second;
            Assert.Equal(TrapStatus.Success, manager.Change(winner).Status);
            Assert.Equal(TrapStatus.OperationConflict, manager.Change(winner with { ExpectedLevel = 2 }).Status);
            Assert.Equal(2, CurrentLevel());
            Assert.Equal(2000, await Gold());
            Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(db,
                "SELECT COUNT(*) FROM player_trap_operation WHERE JSON_LENGTH(item_changes_json)=2 " +
                "AND JSON_EXTRACT(item_changes_json,'$[0].Delta')=-1000 AND JSON_EXTRACT(item_changes_json,'$[1].Delta')=-50"));
            var shortage = Command(2);
            var failed = manager.Change(shortage);
            Assert.Equal(TrapStatus.InsufficientItems, failed.Status);
            Assert.Equal(10003, failed.MissingItemId);
            Assert.Equal(2000, await Gold());

            await Execute("UPDATE player_item SET quantity=100 WHERE player_id=1 AND item_id=10003;" +
                "CREATE TRIGGER fail_trap BEFORE INSERT ON player_trap_operation FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='test transaction rollback'");
            Assert.Equal(10003, manager.Change(shortage).MissingItemId);
            Assert.Equal(TrapStatus.Failed, manager.Change(Command(2)).Status);
            Assert.Equal(2, CurrentLevel());
            Assert.Equal(2000, await Gold());
            Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(db, "SELECT progress FROM player_task_progress WHERE task_id=1010"));
            Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(db,
                "SELECT progress FROM player_task_progress WHERE task_category=5 AND period_id=5 AND task_id=2202"));
            Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(db, "SELECT progress FROM player_task_progress WHERE task_id=1037"));
            Assert.Equal(21, await GachaMySqlTestEnvironment.ReadScalarAsync(db, "SELECT resonance_exp FROM player WHERE id=1"));
        }
        finally
        {
            GM_ConfigMgr.Instance.Writable.Tasks = previousTasks;
            field.SetValue(DBService.Instance, oldConnection);
            chapterField.SetValue(GM_ChapterMgr.Instance, oldChapter);
            await Execute($"DROP DATABASE IF EXISTS `{database}`");
        }

        int CurrentLevel()
        {
            var query = manager.Query(1);
            Assert.Equal(TrapStatus.Success, query.Status);
            return Assert.Single(query.Traps, row => row.TrapId == 1).Level;
        }
        static TrapCommand Command(int level) => new(1, 1, level, level == 0 ? TrapOperation.Unlock : TrapOperation.Upgrade, Guid.NewGuid().ToString("N"));
        async Task Execute(string sql)
        {
            using var command = new MySqlCommand(sql, db);
            await command.ExecuteNonQueryAsync();
        }
        async Task<long> Gold()
        {
            using var command = new MySqlCommand("SELECT quantity FROM player_item WHERE player_id=1 AND item_id=10001", db);
            return Convert.ToInt64(await command.ExecuteScalarAsync());
        }
    }

    private static TrapConfiguration LoadConfiguration() => new(ExcelUtils.GetConfigDatas<Trap>(nameof(Trap)));
}
