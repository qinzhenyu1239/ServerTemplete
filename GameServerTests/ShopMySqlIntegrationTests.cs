using System.Configuration;
using System.Reflection;
using System.Text.RegularExpressions;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Item;
using Game.Core.GM_Shop;
using Game.Datas.DBEntities;
using Game.Datas.Excels;
using Game.Datas.GMEntities;
using Game.Entries.Modules;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests;

public sealed class ShopMySqlIntegrationTests
{
    [DatabaseFact]
    [Trait("Category", "Database")]
    public async System.Threading.Tasks.Task Purchase_IsAtomicIdempotentLimitedAndCacheFirst()
    {
        string database = "codex_shop_" + Guid.NewGuid().ToString("N");
        var rootBuilder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = new MySqlConnection(rootBuilder.ConnectionString);
        await admin.OpenAsync();
        await Execute(admin, $"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        rootBuilder.Database = database;

        FieldInfo connectionField = typeof(DBService).GetField("connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object previousConnection = connectionField.GetValue(DBService.Instance)!;
        const long playerId = 930101;
        try
        {
            await using var db = new MySqlConnection(rootBuilder.ConnectionString);
            await db.OpenAsync();
            string schema = await File.ReadAllTextAsync(Path.Combine(FindRoot(), "sql", "zombie_game.sql"));
            foreach (string table in new[] { "player", "player_item", "player_shop_product_state",
                "player_shop_purchase_operation", "player_shop_purchase_record" })
            {
                Match create = Regex.Match(schema, @"CREATE TABLE IF NOT EXISTS `" + table + @"`[\s\S]*?\) ENGINE=[^;]+;");
                Assert.True(create.Success, $"Missing schema for {table}.");
                await Execute(db, create.Value);
            }
            await Execute(db,
                $"INSERT INTO player(id,accountId,name,avatarId,createTime,status) VALUES({playerId},{playerId},'shop-test',0,0,0);" +
                $"INSERT INTO player_item(player_id,item_id,quantity) VALUES({playerId},10001,20),({playerId},10002,0);" +
                $"INSERT INTO player_shop_product_state(player_id,product_id,period_start_utc,period_purchase_count,lifetime_purchase_count) " +
                $"VALUES({playerId},99,CONVERT_TZ(DATE(CONVERT_TZ(UTC_TIMESTAMP(),'+00:00','+08:00')),'+08:00','+00:00'),1,1);");

            GachaMySqlTestEnvironment.InitializeServerServices(rootBuilder.ConnectionString);
            ConfigureItems();
            GM_PlayerEntity online = AddOnline(playerId, 20, 0);
            ShopProductDefinition cacheProduct = Product(99, 3, 10001, 1, 10);

            ShopSnapshotResult firstSnapshot = GM_ShopMgr.Instance.GetSnapshot(playerId, new[] { cacheProduct });
            await Execute(db, $"UPDATE player_shop_product_state SET period_purchase_count=2 WHERE player_id={playerId} AND product_id=99");
            ShopSnapshotResult cachedSnapshot = GM_ShopMgr.Instance.GetSnapshot(playerId, new[] { cacheProduct });
            Assert.Equal(1, firstSnapshot.Products.Single().PeriodPurchased);
            Assert.Equal(1, cachedSnapshot.Products.Single().PeriodPurchased);
            ShopComponent.Invalidate(online);
            Assert.Equal(2, GM_ShopMgr.Instance.GetSnapshot(playerId, new[] { cacheProduct }).Products.Single().PeriodPurchased);

            ShopProductDefinition paid = Product(1, 3, 10001, 5, 1);
            string operationId = Guid.NewGuid().ToString("N");
            ShopPurchaseCommand command = Command(playerId, paid, operationId);
            ShopPurchaseResult[] concurrent = await System.Threading.Tasks.Task.WhenAll(
                System.Threading.Tasks.Task.Run(() => GM_ShopMgr.Instance.Purchase(command)),
                System.Threading.Tasks.Task.Run(() => GM_ShopMgr.Instance.Purchase(command)));
            Assert.All(concurrent, result => Assert.Equal(ShopStatus.Success, result.Status));
            Assert.Equal(concurrent[0].PurchaseId, concurrent[1].PurchaseId);
            Assert.Equal(15, await Scalar(db, $"SELECT quantity FROM player_item WHERE player_id={playerId} AND item_id=10001"));
            Assert.Equal(2, await Scalar(db, $"SELECT quantity FROM player_item WHERE player_id={playerId} AND item_id=10002"));
            Assert.Equal(1, await Scalar(db, $"SELECT COUNT(*) FROM player_shop_purchase_record WHERE player_id={playerId}"));
            Assert.Equal(15, online.uItem.quantities[10001]);
            Assert.Equal(15, GM_ShopMgr.Instance.GetSnapshot(playerId, new[] { cacheProduct }).ItemBalances[10001]);

            ShopProductDefinition batch = Product(6, 3, 10001, 2, 10);
            string batchId = Guid.NewGuid().ToString("N");
            ShopPurchaseResult batchResult = GM_ShopMgr.Instance.Purchase(
                Command(playerId, batch, batchId, 3));
            Assert.Equal(ShopStatus.Success, batchResult.Status);
            Assert.Equal(6, batchResult.Rewards[10002]);
            Assert.Equal(1, await Scalar(db, $"SELECT COUNT(*) FROM player_shop_purchase_record WHERE operation_id='{batchId}' " +
                "AND JSON_EXTRACT(item_changes_json,'$[0].ItemId')=10001 AND JSON_EXTRACT(item_changes_json,'$[0].Delta')=-6 " +
                "AND JSON_EXTRACT(item_changes_json,'$[0].BeforeQuantity')=15 AND JSON_EXTRACT(item_changes_json,'$[0].AfterQuantity')=9"));
            Assert.Equal(9, await Scalar(db,
                $"SELECT quantity FROM player_item WHERE player_id={playerId} AND item_id=10001"));
            Assert.Equal(8, await Scalar(db,
                $"SELECT quantity FROM player_item WHERE player_id={playerId} AND item_id=10002"));
            Assert.Equal(3, await Scalar(db,
                $"SELECT period_purchase_count FROM player_shop_product_state WHERE player_id={playerId} AND product_id=6"));
            Assert.Equal(3, await Scalar(db,
                $"SELECT purchase_count FROM player_shop_purchase_record WHERE player_id={playerId} AND operation_id='{batchId}'"));
            Assert.Equal(6, await Scalar(db,
                $"SELECT cost_quantity FROM player_shop_purchase_record WHERE player_id={playerId} AND operation_id='{batchId}'"));
            ShopPurchaseResult batchReplay = GM_ShopMgr.Instance.Purchase(
                Command(playerId, batch, batchId, 3));
            Assert.Equal(batchResult.PurchaseId, batchReplay.PurchaseId);
            Assert.Equal(ShopStatus.Conflict,
                GM_ShopMgr.Instance.Purchase(Command(playerId, batch, batchId, 2)).Status);

            ShopPurchaseResult conflict = GM_ShopMgr.Instance.Purchase(Command(playerId, Product(2, 1, 0, 0, 0), operationId));
            Assert.Equal(ShopStatus.Conflict, conflict.Status);

            string limitedId = Guid.NewGuid().ToString("N");
            ShopPurchaseResult limited = GM_ShopMgr.Instance.Purchase(Command(playerId, paid, limitedId));
            ShopPurchaseResult limitedReplay = GM_ShopMgr.Instance.Purchase(Command(playerId, paid, limitedId));
            Assert.Equal(ShopStatus.LimitReached, limited.Status);
            Assert.Equal(limited.Status, limitedReplay.Status);

            ShopProductDefinition expensive = Product(3, 3, 10001, 50, 0);
            string insufficientId = Guid.NewGuid().ToString("N");
            Assert.Equal(ShopStatus.CurrencyNotEnough,
                GM_ShopMgr.Instance.Purchase(Command(playerId, expensive, insufficientId, 2)).Status);
            Assert.Equal(ShopStatus.CurrencyNotEnough,
                GM_ShopMgr.Instance.Purchase(Command(playerId, expensive, insufficientId, 2)).Status);

            ShopProductDefinition batchLimited = Product(7, 3, 10001, 1, 2);
            Assert.Equal(ShopStatus.LimitReached, GM_ShopMgr.Instance.Purchase(
                Command(playerId, batchLimited, Guid.NewGuid().ToString("N"), 3)).Status);

            ShopProductDefinition broken = Product(4, 3, 10001, 1, 0, 999999);
            string brokenId = Guid.NewGuid().ToString("N");
            Assert.Equal(ShopStatus.Failed, GM_ShopMgr.Instance.Purchase(Command(playerId, broken, brokenId)).Status);
            Assert.Equal(9, await Scalar(db, $"SELECT quantity FROM player_item WHERE player_id={playerId} AND item_id=10001"));
            Assert.Equal(0, await Scalar(db,
                $"SELECT COUNT(*) FROM player_shop_purchase_operation WHERE player_id={playerId} AND operation_id='{brokenId}'"));

            ShopProductDefinition free = Product(5, 1, 0, 0, 0);
            ShopPurchaseResult freeBatch = GM_ShopMgr.Instance.Purchase(
                Command(playerId, free, Guid.NewGuid().ToString("N"), 99));
            Assert.Equal(ShopStatus.Success, freeBatch.Status);
            Assert.Equal(198, freeBatch.Rewards[10002]);

            Game.Core.GM_Gem.GM_GemMgr.Instance.Configure(
                ExcelUtils.GetConfigDatas<Item>(nameof(Item)), ExcelUtils.GetConfigDatas<GemID>(nameof(GemID)));
            var gems = Command(playerId, Product(8, 1, 0, 0, 0, 3001), Guid.NewGuid().ToString("N"));
            var purchase = GM_ShopMgr.Instance.Purchase(gems);
            Assert.Equal(ShopStatus.Success, purchase.Status);
            Assert.Equal(purchase.PurchaseId, GM_ShopMgr.Instance.Purchase(gems).PurchaseId);
            Assert.Equal(2, await Scalar(db, "SELECT COUNT(*) FROM player_shop_purchase_record r " +
                "JOIN player_item i ON i.player_id=r.player_id AND JSON_CONTAINS(r.gem_instances_json," +
                "JSON_OBJECT('InstanceUid',i.id,'ItemId',i.item_id,'AffixId',i.affix_id)) " +
                $"WHERE r.id={purchase.PurchaseId} AND r.item_changes_json IS NULL"));

            // Force a failure in the shop component after the transaction has committed.
            online.uShop.isLoaded = true;
            online.uShop.productStates = null;
            var recover = Command(playerId, Product(91, 3, 10001, 1, 0), Guid.NewGuid().ToString("N"));
            var committed = GM_ShopMgr.Instance.Purchase(recover);
            Assert.Equal(ShopStatus.Success, committed.Status);
            Assert.False(online.uShop.isLoaded);
            Assert.Null(online.uItem.quantities);
            Assert.Equal(committed.PurchaseId, GM_ShopMgr.Instance.Purchase(recover).PurchaseId);
            Assert.Equal(1, await Scalar(db, "SELECT COUNT(*) FROM player_shop_purchase_record WHERE product_id=91"));
            Assert.Equal(8, GM_ItemMgr.Instance.GetQuantity(playerId, 10001));
            Assert.Equal(await Scalar(db, $"SELECT quantity FROM player_item WHERE player_id={playerId} AND item_id=10002"),
                GM_ItemMgr.Instance.GetQuantity(playerId, 10002));
            Assert.Equal(1, GM_ShopMgr.Instance.GetSnapshot(playerId, new[] { recover.Product }).Products.Single().LifetimePurchased);
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(playerId);
            connectionField.SetValue(DBService.Instance, previousConnection);
            await Execute(admin, $"DROP DATABASE IF EXISTS `{database}`");
        }
    }

    private static void ConfigureItems() => GM_ItemMgr.Instance.ConfigureUse(ItemModule.BuildUseConfiguration(
        ExcelUtils.GetConfigDatas<Item>(nameof(Item)),
        ExcelUtils.GetConfigDatas<Dropgroup>(nameof(Dropgroup)),
        ExcelUtils.GetConfigDatas<Dropbase>(nameof(Dropbase))));

    private static GM_PlayerEntity AddOnline(long playerId, long gold, long material)
    {
        GM_PlayerEntity entity = GachaMySqlTestEnvironment.AddOnlinePlayer(playerId,
            new Dictionary<int, long> { [10001] = gold, [10002] = material });
        entity.uPlayer.playerInfo = new Player { id = playerId };
        ShopComponent.Invalidate(entity);
        return entity;
    }

    private static ShopPurchaseCommand Command(
        long playerId, ShopProductDefinition product, string operationId, int purchaseCount = 1) => new()
    { PlayerId = playerId, Product = product, PurchaseCount = purchaseCount, OperationId = operationId };

    private static ShopProductDefinition Product(int id, int payType, int costItemId, long cost, int periodLimit, int rewardItemId = 10002) => new()
    {
        ProductId = id, ShopType = 1, PayType = payType, CostItemId = costItemId, ShowCurrencyItemId = costItemId,
        ActualCost = cost, OriginalCost = cost, DiscountBasisPoints = 10000,
        OpenUtc = DateTime.UtcNow.AddDays(-10), RefreshType = 1, RefreshDays = 1,
        PeriodLimit = periodLimit, LifetimeLimit = periodLimit,
        Rewards = new[] { new ShopRewardDefinition { ItemId = rewardItemId, Quantity = 2 } }
    };

    private static string FindRoot()
    {
        DirectoryInfo directory = new(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "sql", "zombie_game.sql")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Server root not found.");
    }

    private static async System.Threading.Tasks.Task Execute(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> Scalar(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }
}
