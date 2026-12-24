using System.Configuration;
using System.Reflection;
using Framework.Core.Serializer;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_SkillUpgrade;
using Game.Datas.Excels;
using Game.Datas.Messages;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests.SkillUpgrade;

public sealed class SkillUpgradeTests
{
    [Theory]
    [InlineData(0, 0, 10013)]
    [InlineData(5, 300, 10013)]
    [InlineData(6, 299, 10010)]
    [InlineData(6, 300, 0)]
    public void ShortageUsesFirstConfiguredItemAndAggregatesDuplicates(long first, long second, int expected)
    {
        var config = new SkillUpgradeConfiguration(new Game.Datas.Excels.SkillUpgrade[]
        {
            new() { SkillID = "1", Level = "1", Level_unlock = "1", ItemID = "10013,5|10010,300|10013,1" },
            new() { SkillID = "1", Level = "2", Level_unlock = "1" }
        }, _ => true);
        var state = config.Describe(1, 1);
        int missing = state.FirstMissingItemId(new Dictionary<int, long> { [10013] = first, [10010] = second });
        Assert.Equal(expected, missing);
        var response = new ResUpgradeSkill { status = missing == 0 ? 1 : -3, missingItemId = missing };
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(response, stream, out string error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ResUpgradeSkill), stream, out var message, out error), error);
        Assert.Equal(expected, Assert.IsType<ResUpgradeSkill>(message).missingItemId);
    }

    [Fact]
    public void ExportedConfigUsesCurrentCostsAndNextUnlockThreshold()
    {
        var config = LoadConfiguration();
        Assert.Equal(13, config.SkillIds.Count());
        Assert.DoesNotContain(6217, config.SkillIds);
        var levelTwo = config.Describe(6092, 2);
        Assert.Equal(18, levelTwo.RequiredBaseLevel);
        Assert.Equal(new[] { new SkillCost(10001, 2000), new SkillCost(10010, 100) }, levelTwo.Costs);
        Assert.Empty(config.Describe(6092, 35).Costs);
    }

    [Fact]
    public void UpgradeResponsePreservesZeroBalanceAndNestedCosts()
    {
        var response = new ResUpgradeSkill
        {
            status = 1, operationId = Guid.NewGuid().ToString("N"),
            skill = new() { skillId = 6092, level = 3, maxLevel = 35, requiredBaseLevel = 18,
                costs = new() { new() { itemId = 10001, quantity = 3000 } } },
            items = new() { new() { itemId = 10001, quantity = 0 } }
        };
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(response, stream, out string error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ResUpgradeSkill), stream, out var message, out error), error);
        var decoded = Assert.IsType<ResUpgradeSkill>(message);
        Assert.Equal(response.operationId, decoded.operationId);
        Assert.Equal(3, decoded.skill.level);
        Assert.Equal(3000, Assert.Single(decoded.skill.costs).quantity);
        Assert.Equal(0, Assert.Single(decoded.items).quantity);
    }

    [DatabaseFact]
    public async Task ConcurrentUpgradeAndReplayDeductOnlyOnceAndRollbackIsAtomic()
    {
        string database = "codex_skill_test_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = new MySqlConnection(builder.ConnectionString);
        await admin.OpenAsync();
        var field = typeof(DBService).GetField("connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object previous = field.GetValue(DBService.Instance);
        var manager = GM_SkillUpgradeMgr.Instance;
        try
        {
            await Exec($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
            await Exec($"USE `{database}`");
            await Exec("CREATE TABLE player(id bigint NOT NULL PRIMARY KEY, baseLevel int NOT NULL," +
                "resonance_exp bigint NOT NULL DEFAULT 0,resonanceLevel int NOT NULL DEFAULT 0) ENGINE=InnoDB;" +
                "CREATE TABLE player_item(player_id bigint NOT NULL,item_id int NOT NULL,quantity bigint unsigned NOT NULL," +
                "affix_id int NULL, aggregate_item_id INT GENERATED ALWAYS AS (item_id) STORED, UNIQUE KEY uk_player_item(player_id,aggregate_item_id)) ENGINE=InnoDB;" +
                "INSERT INTO player(id,baseLevel,resonance_exp) VALUES(1,17,9);" +
                "INSERT INTO player_item(player_id,item_id,quantity) VALUES(1,10001,10000),(1,10010,1000)");
            string ddl = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/20261207_001_player_skill_upgrade.sql"));
            await Exec(ddl);
            await Exec(ddl);
            await Exec(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/20261216_001_business_item_snapshots.sql")));
            builder.Database = database;
            field.SetValue(DBService.Instance, new ConnectionStringSettings("connGameDataStr", builder.ConnectionString));
            GM_EntityMgr.Instance.Init();
            Game.Entries.Modules.ResonanceModule.Instance.Init();
            manager.Configure(LoadConfiguration());
            Assert.Equal(1, manager.GetSkills(1).Skills.Single(row => row.SkillId == 6092).Level);
            Assert.Equal(SkillUpgradeStatus.Success, manager.Upgrade(Command(1)).Status);
            Assert.Equal(10, await GachaMySqlTestEnvironment.ReadScalarAsync(admin, "SELECT resonance_exp FROM player WHERE id=1"));
            Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(admin, "SELECT resonanceLevel FROM player WHERE id=1"));
            Assert.Equal(SkillUpgradeStatus.LevelRequired, manager.Upgrade(Command(2)).Status);
            await Exec("UPDATE player SET baseLevel=18 WHERE id=1");
            SkillUpgradeCommand first = Command(2);
            SkillUpgradeCommand second = Command(2);
            var results = await Task.WhenAll(Task.Run(() => manager.Upgrade(first)), Task.Run(() => manager.Upgrade(second)));
            Assert.Single(results, result => result.Status == SkillUpgradeStatus.Success);
            Assert.Single(results, result => result.Status == SkillUpgradeStatus.LevelChanged);
            var winner = results[0].Status == SkillUpgradeStatus.Success ? first : second;
            Assert.Equal(SkillUpgradeStatus.Success, manager.Upgrade(winner).Status);
            Assert.Equal(SkillUpgradeStatus.OperationConflict, manager.Upgrade(winner with { ExpectedLevel = 3 }).Status);
            Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(admin,
                "SELECT COUNT(*) FROM player_skill_upgrade_operation WHERE JSON_LENGTH(item_changes_json)=2 " +
                "AND JSON_EXTRACT(item_changes_json,'$[0].Delta')=-2000 AND JSON_EXTRACT(item_changes_json,'$[1].Delta')=-100"));
            Assert.Equal(7000, await Gold());
            await Exec("UPDATE player_item SET quantity=0 WHERE player_id=1 AND item_id=10010");
            var shortage = Command(3);
            var failed = manager.Upgrade(shortage);
            Assert.Equal(SkillUpgradeStatus.InsufficientItems, failed.Status);
            Assert.Equal(10010, failed.MissingItemId);
            Assert.Equal(7000, await Gold());
            await Exec("UPDATE player_item SET quantity=850 WHERE player_id=1 AND item_id=10010");
            Assert.Equal(10010, manager.Upgrade(shortage).MissingItemId);
            await Exec("CREATE TRIGGER fail_skill_op BEFORE INSERT ON player_skill_upgrade_operation FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='skill test rollback'");
            Assert.Equal(SkillUpgradeStatus.Failed, manager.Upgrade(Command(3)).Status);
            Assert.Equal(7000, await Gold());
            Assert.Equal(3, manager.GetSkills(1).Skills.Single(row => row.SkillId == 6092).Level);
            await Exec("DROP TRIGGER fail_skill_op; UPDATE player_skill SET level=35 WHERE player_id=1 AND skill_id=6092");
            Assert.Equal(SkillUpgradeStatus.MaxLevel, manager.Upgrade(Command(35)).Status);
            Assert.Equal(7000, await Gold());
            Assert.Equal(11, await GachaMySqlTestEnvironment.ReadScalarAsync(admin, "SELECT resonance_exp FROM player WHERE id=1"));
        }
        finally
        {
            field.SetValue(DBService.Instance, previous);
            await Exec($"DROP DATABASE IF EXISTS `{database}`");
        }

        Task Exec(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(admin, sql);
        Task<long> Gold() => GachaMySqlTestEnvironment.ReadScalarAsync(admin,
            "SELECT quantity FROM player_item WHERE player_id=1 AND item_id=10001");
    }

    private static SkillUpgradeCommand Command(int level) => new(1, 6092, level, Guid.NewGuid().ToString("N"));

    private static SkillUpgradeConfiguration LoadConfiguration() => new(
        ExcelUtils.GetConfigDatas<Game.Datas.Excels.SkillUpgrade>(nameof(Game.Datas.Excels.SkillUpgrade)),
        id => ExcelUtils.GetConfigData<Item>(id.ToString()) != null);
}
