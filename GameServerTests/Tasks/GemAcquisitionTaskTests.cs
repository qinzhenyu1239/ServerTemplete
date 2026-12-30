using Framework.Core.Concurrency;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Config;
using Game.Core.GM_Gem;
using Game.Core.GM_Item;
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
public sealed class GemAcquisitionTaskTests
{
    private static TaskConfiguration Configuration(string colorRequirement = "5,7")
    {
        static Mission Row(int id, string arguments, string type = "32") => new()
        {
            ID = id.ToString(), Type = "1", Task_Type = type, task_value = arguments, reward_item = "10001,10"
        };
        return TaskConfiguration.Build([], [], [], [
            Row(3051, colorRequirement), Row(3052, "10,7"), Row(3303, "5,3"),
            Row(3304, "10,4"), Row(3306, "10,6"), Row(3329, "5", "29")
        ]);
    }

    [Fact]
    public void AcquisitionRequiresExactRarityAndUsesTheFirstArgumentAsTarget()
    {
        var tasks = Configuration().Tasks;
        var color = tasks.Single(task => task.Id == 3051);
        Assert.Equal(5, color.Target);
        Assert.False(color.AllowsClientProgress);
        Assert.True(color.Matches(new TaskProgressEvent(32, 3, Variant: 7)));
        Assert.False(color.Matches(new TaskProgressEvent(32, 1, Variant: 6)));
        Assert.False(color.Matches(new TaskProgressEvent(29, 1, Variant: 7)));
        Assert.False(color.Matches(new TaskProgressEvent(32, 0, Variant: 7)));
        var third = tasks.Single(task => task.Id == 3303);
        Assert.True(third.Matches(new TaskProgressEvent(32, 1, Variant: 3)));
        Assert.False(third.Matches(new TaskProgressEvent(32, 1, Variant: 4)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("5")]
    [InlineData(",7")]
    [InlineData("5,")]
    [InlineData("0,7")]
    [InlineData("-1,7")]
    [InlineData("5,0")]
    [InlineData("5,-1")]
    [InlineData("1,,7")]
    [InlineData("5,7,2")]
    [InlineData("a,7")]
    [InlineData("5,abc")]
    public void InvalidQuantityOrRarityRejectsTheMission(string arguments) =>
        Assert.Throws<InvalidOperationException>(() => Configuration(arguments));

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task GrantsAndSynthesisOnlyCreditNewCommittedGemInstances()
    {
        const long playerId = 321;
        // One affix per gem pool makes synthesis deterministic and leaves the deployed tables untouched.
        static Item Gem(int id, int rarity, int slot = 1) =>
            new() { id = id, type = 7, rarity = rarity, EquipTypeNum = slot };
        Item[] items = [
            Gem(3013, 3), Gem(3019, 4), Gem(3031, 6), Gem(3037, 7), Gem(3038, 7, 2),
            new Item { id = 10001, type = 1, rarity = 7 }
        ];
        using var config = GM_ConfigMgr.Instance.Use(new ConfigSnapshot(typeof(Item),
            items.ToDictionary(item => item.id.ToString(), item => (object)item)) { Tasks = Configuration() });
        GM_GemMgr.Instance.Configure(items, items.Where(item => item.type == 7).Select(item => new GemID
        {
            ID = item.id, Desc = item.EquipTypeNum.ToString(), Rarity = item.rarity, Type = "1", RateValue = "1,10,0"
        }));

        string database = "task_gem_acquisition_" + Guid.NewGuid().ToString("N");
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
            foreach (string table in new[] { "player", "player_item", "player_gem_slot", "player_gem_operation",
                "player_task_progress", "player_task_reward_claim", "player_battle_operation" })
            {
                string ddl = Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` \\(.*?;", RegexOptions.Singleline).Value;
                Assert.NotEmpty(ddl);
                await Execute(ddl);
            }
            long created = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds();
            await Execute($"INSERT INTO player(id,accountId,baseLevel,createTime) VALUES({playerId},1,1,{created})");
            builder.Database = database;
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(playerId, new Dictionary<int, long>());
            online.uPlayer.playerInfo = new Player { id = playerId, baseLevel = 1, createTime = created };
            var tasks = GM_TaskMgr.Instance;
            TaskProgressState Read(int id) => Assert.Single(tasks.GetTasks(playerId, 2, id));
            ItemGrantResult Grant(Dictionary<int, long> rewards, bool rollback = false)
            {
                using var lease = PlayerOperationLock.Acquire(playerId);
                using var guard = lease.Enter();
                using var db = DBService.Instance.GetGameInstance();
                db.Ado.BeginTran();
                db.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@playerId FOR UPDATE", new { playerId });
                var grant = GM_ItemMgr.Instance.GrantRewardsLocked(db, playerId, rewards);
                if (rollback)
                {
                    Assert.Equal(2, db.Ado.SqlQuery<long>(
                        "SELECT progress FROM player_task_progress WHERE player_id=@playerId AND task_id=3051",
                        new { playerId }).Single());
                    db.Ado.RollbackTran();
                }
                else
                {
                    db.Ado.CommitTran();
                    GM_ItemMgr.Instance.SyncCommittedGrant(playerId, grant, grant.Quantities);
                }
                return grant;
            }

            Assert.Equal(0, Read(3051).progress); // Warm the online task cache before inventory mutations.
            var report = tasks.UpdateTaskProgress(playerId, new ReqUpdateTaskProgress
            {
                operationId = Guid.NewGuid().ToString("N"), taskProgress = new() { [3051] = 1 }
            });
            Assert.Equal((int)Game.Respones.InvalidParams, report.status);
            Grant(new() { [3037] = 2 }, rollback: true);
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_item"));
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_task_progress"));
            Assert.Equal(0, Read(3051).progress);

            var batch = Grant(new() { [3037] = 2, [3038] = 1, [3031] = 3, [3019] = 2, [10001] = 10 });
            Assert.Equal(8, batch.Gems.Select(gem => gem.InstanceUid).Distinct().Count());
            Assert.Equal(3, Read(3051).progress);
            Assert.Equal(3, Read(3052).progress);
            Assert.Equal(0, Read(3303).progress);
            Assert.Equal(2, Read(3304).progress);
            Assert.Equal(3, Read(3306).progress);
            Assert.Equal(0, Read(3329).progress);

            var command = new GemSynthesisCommand
            {
                PlayerId = playerId, OperationId = Guid.NewGuid().ToString("N"),
                InstanceUids = batch.Gems.Where(gem => gem.Rarity == 6).Select(gem => gem.InstanceUid).ToArray()
            };
            var result = GM_GemMgr.Instance.Synthesize(command);
            Assert.Equal(GemStatus.Success, result.Status);
            Assert.Equal(7, result.ResultGem.Rarity);
            Assert.Equal(3037, result.ResultGem.ItemId);
            Assert.Equal(result.ResultGem.InstanceUid, GM_GemMgr.Instance.Synthesize(command).ResultGem.InstanceUid);
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_item WHERE item_id=3031"));
            Assert.Equal(4, await Scalar("SELECT COUNT(*) FROM player_item WHERE item_id IN (3037,3038)"));
            Assert.Equal(4, Read(3051).progress);
            Assert.Equal(3, Read(3306).progress); // Consuming materials cannot undo acquisitions.
            Assert.Equal(1, Read(3329).progress);

            Grant(new() { [3038] = 3, [3013] = 1 });
            Assert.Equal(1, Read(3303).progress);
            Assert.Equal(5, Read(3051).progress);
            Assert.Equal(3, Read(3051).state);
            Assert.Equal(7, Read(3052).progress);
            Assert.Equal(5, await Scalar("SELECT progress FROM player_task_progress WHERE task_id=3051 AND completed_at IS NOT NULL"));
            var claim = tasks.ClaimTask(playerId, new ReqClaimTaskReward
            {
                category = 2, taskId = 3051, operationId = Guid.NewGuid().ToString("N")
            });
            Assert.Equal(10, Assert.Single(claim.Rewards).quantity);
            Assert.Equal(4, Read(3051).state);
            Assert.Equal(7, Read(3052).progress); // The ordinary reward also has rarity 7.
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
