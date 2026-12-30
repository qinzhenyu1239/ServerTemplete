using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Config;
using Game.Core.GM_Shop;
using Game.Core.GM_Task;
using Game.Datas.Excels;
using Game.Datas.Messages;
using Game.Entries.Modules;
using MySqlConnector;
using System.Configuration;
using System.Reflection;
using System.Text.RegularExpressions;
using Player = Game.Datas.DBEntities.Player;
using TestDatabase = GameServerTests.Gacha.GachaMySqlTestEnvironment;

namespace GameServerTests.Tasks;

[Collection("System.Threading.Tasks.Task database")]
public sealed class DiamondSpendingTaskTests
{
    private const long PlayerId = 340034;
    private static readonly HashSet<int> ItemIds = [10001, 10002, 10092];

    private static TaskConfiguration Missions()
    {
        static Mission Row(int id, string target) => new()
        {
            ID = id.ToString(), Type = "1", Task_Type = "34", task_value = target, reward_item = "10001,1"
        };
        return TaskConfiguration.Build([], [], [], [Row(3401, "20"), Row(3402, "200")]);
    }

    private static TaskProgressState Read(int id = 3402) =>
        Assert.Single(GM_TaskMgr.Instance.GetTasks(PlayerId, 2, id));

    private static ShopPurchaseCommand Purchase(int id, int currency, int price, string reward,
        int count = 1, int discount = 10000, int payType = 3) => new()
    {
        PlayerId = PlayerId, OperationId = Guid.NewGuid().ToString("N"), PurchaseCount = count,
        Product = ShopModule.BuildDefinition(new Shop
        {
            ID = id, ShopType = 1, PayType = payType, show_currency_id = 10092, cost_item_id = currency,
            original_cost_quantity = price, discount_basis_points = discount, Item = reward,
            is_show = 1, Item_status = 1, open_time = "2020-01-01 00:00:00", SecondShop = 1, RefreshTime = 1
        }, ItemIds)
    };

    private static ConfigSnapshot Snapshot() => new(typeof(Item), ItemIds.ToDictionary(
        id => id.ToString(), id => (object)new Item { id = id, type = 1 }));

    [Fact]
    public void DiamondSpendingUsesTheConfiguredQuantityAndRejectsClientProgress()
    {
        using var config = GM_ConfigMgr.Instance.Use(Snapshot());
        var missions = Missions().Tasks;
        Assert.Equal(new long[] { 20, 200 }, missions.Select(task => task.Target));
        Assert.All(missions, task => Assert.False(task.AllowsClientProgress));
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task ShopCreditsCommittedDiscountedCostBeforeAnyDiamondRewards()
    {
        var snapshot = Snapshot();
        using var config = GM_ConfigMgr.Instance.Use(snapshot);
        snapshot.Tasks = Missions();
        string database = "task_diamonds_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(TestDatabase.ReadConnectionString()) { Database = "" };
        await using var admin = await TestDatabase.OpenConnectionAsync(builder.ConnectionString);
        Task Execute(string sql) => TestDatabase.ExecuteNonQueryAsync(admin, sql);
        Task<long> Scalar(string sql) => TestDatabase.ReadScalarAsync(admin, sql);
        var connection = typeof(DBService).GetField("connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object previousConnection = connection.GetValue(DBService.Instance);
        object previousConfig = AppContext.GetData("APP_CONFIG_FILE");
        await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{database}`");
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_item", "player_task_progress",
                "player_task_reward_claim", "player_battle_operation", "player_shop_product_state",
                "player_shop_purchase_operation", "player_shop_purchase_record" })
            {
                string ddl = Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` \\(.*?;", RegexOptions.Singleline).Value;
                Assert.NotEmpty(ddl);
                await Execute(ddl);
            }
            long created = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds();
            var balances = new Dictionary<int, long> { [10001] = 20, [10002] = 10, [10092] = 100 };
            await Execute($"INSERT INTO player(id,accountId,baseLevel,createTime) VALUES({PlayerId},1,5,{created});" +
                "INSERT INTO player_item(player_id,item_id,quantity) VALUES" +
                string.Join(",", balances.Select(item => $"({PlayerId},{item.Key},{item.Value})")));
            builder.Database = database;
            TestDatabase.InitializeServerServices(builder.ConnectionString);
            var online = TestDatabase.AddOnlinePlayer(PlayerId, balances);
            online.uPlayer.playerInfo = new Player { id = PlayerId, baseLevel = 5, createTime = created };

            var shop = GM_ShopMgr.Instance;
            Assert.Equal(0, Read().progress);
            Assert.Equal((int)Game.Respones.InvalidParams, GM_TaskMgr.Instance.UpdateTaskProgress(PlayerId,
                new ReqUpdateTaskProgress { operationId = Guid.NewGuid().ToString("N"), taskProgress = new() { [3402] = 1 } }).status);

            var expensive = Purchase(1, 10092, 101, "10001,2");
            Assert.Equal(ShopStatus.CurrencyNotEnough, shop.Purchase(expensive).Status);
            Assert.Equal(ShopStatus.CurrencyNotEnough, shop.Purchase(expensive).Status);
            // A diamond display icon and pay type alone do not make gold a diamond debit.
            Assert.Equal(ShopStatus.Success, shop.Purchase(Purchase(2, 10001, 5, "10002,1")).Status);
            Assert.Equal(0, Read().progress);

            var batch = Purchase(3, 10092, 11, "10001,2", count: 3, discount: 5000);
            Assert.Equal(6, batch.Product.ActualCost);
            await Execute("CREATE TRIGGER reject_diamond_progress BEFORE INSERT ON player_task_progress FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rollback diamond purchase'");
            Assert.Equal(ShopStatus.Failed, shop.Purchase(batch).Status);
            Assert.Equal(100, await Scalar("SELECT quantity FROM player_item WHERE item_id=10092"));
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_shop_purchase_record WHERE product_id=3"));
            Assert.Equal(0, Read().progress);
            await Execute("DROP TRIGGER reject_diamond_progress");

            var paid = shop.Purchase(batch);
            Assert.Equal(ShopStatus.Success, paid.Status);
            Assert.Equal(18, await Scalar("SELECT cost_quantity FROM player_shop_purchase_record WHERE product_id=3"));
            Assert.Equal(82, online.uItem.quantities[10092]);
            Assert.Equal(18, Read().progress);
            Assert.Equal(paid.PurchaseId, shop.Purchase(batch).PurchaseId);
            Assert.Equal(18, Read().progress);

            var rebate = shop.Purchase(Purchase(4, 10092, 6, "10092,60"));
            Assert.Equal(ShopStatus.Success, rebate.Status);
            Assert.Equal(136, rebate.ItemBalances[10092]);
            Assert.Equal(24, Read().progress);
            Assert.Equal(20, Read(3401).progress);
            Assert.Equal(3, Read(3401).state);
            // An insufficient-funds replay stays a failure even after the balance increased.
            Assert.Equal(ShopStatus.CurrencyNotEnough, shop.Purchase(expensive).Status);
            Assert.Equal(ShopStatus.Success, shop.Purchase(Purchase(5, 10092, 3, "10001,1", payType: 4)).Status);
            Assert.Equal(27, Read().progress);
            Assert.Equal(27, await Scalar("SELECT progress FROM player_task_progress WHERE task_id=3402"));
            Assert.Equal(133, online.uItem.quantities[10092]);
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(PlayerId);
            connection.SetValue(DBService.Instance, previousConnection);
            AppContext.SetData("APP_CONFIG_FILE", previousConfig);
            ConfigurationManager.RefreshSection("appSettings");
            await Execute($"DROP DATABASE `{database}`");
        }
    }
}
