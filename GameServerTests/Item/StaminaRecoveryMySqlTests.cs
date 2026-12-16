using System.Configuration;
using System.Reflection;
using System.Text.RegularExpressions;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Auth;
using Game.Core.GM_Gem;
using Game.Core.GM_Item;
using Game.Datas.DBEntities;
using Game.Datas.Excels;
using Game.Entries.Modules;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests.Inventory;

public sealed class StaminaRecoveryMySqlTests
{
    [DatabaseFact, Trait("Category", "Database")]
    public async Task NewPlayerStartsWithRecoveryCursorsOnlyForFullRecoveryItems()
    {
        string cs = GachaMySqlTestEnvironment.ReadConnectionString();
        await using var connection = await GachaMySqlTestEnvironment.OpenConnectionAsync(cs);
        GachaMySqlTestEnvironment.InitializeServerServices(cs);
        var accounts = GM_AccountEntityMgr.Instance;
        accounts.Init();
        GM_GemMgr.Instance.Configure(ExcelUtils.GetConfigDatas<Item>(nameof(Item)),
            ExcelUtils.GetConfigDatas<GemID>(nameof(GemID)));
        var manager = GM_ItemMgr.Instance;
        manager.ConfigureStamina(ItemModule.BuildStaminaConfigurations(
            ExcelUtils.GetConfigDatas<PhysicalPower>(nameof(PhysicalPower))));
        Player player = null;
        try
        {
            Assert.False(manager.CanInitializeRecoveryAtCreation(10027, 59));
            Assert.False(manager.CanInitializeRecoveryAtCreation(10093, 2));
            long accountId = Math.Abs(GachaMySqlTestEnvironment.PlayerId(992));
            Assert.Null(accounts.GetPlayerByAccountId(accountId, 1));
            player = accounts.GetOrCreatePlayer(accountId,
                new PlayerCreationCommand { Job = 1, Name = "recovery-start" });
            Assert.NotNull(player);
            await using var command = new MySqlCommand(
                "SELECT item_id,quantity,stamina_settled_at FROM player_item " +
                "WHERE player_id=@pid AND stamina_settled_at IS NOT NULL ORDER BY item_id", connection);
            command.Parameters.AddWithValue("@pid", player.id);
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(10027, reader.GetInt32(0));
            Assert.Equal(60, reader.GetInt64(1));
            DateTime created = reader.GetDateTime(2);
            Assert.True(await reader.ReadAsync());
            Assert.Equal(10093, reader.GetInt32(0));
            Assert.Equal(100, reader.GetInt64(1));
            Assert.Equal(created, reader.GetDateTime(2));
            Assert.False(await reader.ReadAsync());
        }
        finally
        {
            manager.ConfigureStamina(null);
            accounts.Init();
            if (player != null)
                await Execute(connection, $"DELETE FROM player_item WHERE player_id={player.id};" +
                    $"DELETE FROM player WHERE id={player.id}");
        }
    }

    [DatabaseFact, Trait("Category", "Database")]
    public async Task InventorySnapshotPersistsElapsedRecovery()
    {
        string database = "codex_stamina_" + Guid.NewGuid().ToString("N");
        var connectionBuilder = new MySqlConnectionStringBuilder(
            GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = new MySqlConnection(connectionBuilder.ConnectionString);
        await admin.OpenAsync();
        await Execute(admin, $"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");

        connectionBuilder.Database = database;
        FieldInfo connectionField = typeof(DBService).GetField(
            "connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object previousConnection = connectionField.GetValue(DBService.Instance);
        const long playerId = 990027;
        try
        {
            await using var db = new MySqlConnection(connectionBuilder.ConnectionString);
            await db.OpenAsync();
            string schema = await File.ReadAllTextAsync(Path.Combine(FindRoot(), "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_item", "player_gem_slot", "player_item_recovery_record" })
            {
                Match create = Regex.Match(
                    schema,
                    @"CREATE TABLE IF NOT EXISTS `" + table + @"`[\s\S]*?\) ENGINE=[^;]+;");
                Assert.True(create.Success, $"Missing schema for {table}.");
                await Execute(db, create.Value);
            }
            await Execute(db,
                $"INSERT INTO player(id,accountId,name,avatarId,createTime,status) " +
                $"VALUES({playerId},{playerId},'stamina-test',0,0,0);" +
                $"INSERT INTO player_item(player_id,item_id,quantity,stamina_settled_at) " +
                $"VALUES({playerId},10027,20,NULL),({playerId},10100,40,UTC_TIMESTAMP(6)-INTERVAL 30 DAY);");
            await Execute(db,
                "CREATE TRIGGER reject_reinserting_recovery_balances BEFORE INSERT ON player_item FOR EACH ROW " +
                "BEGIN IF NEW.item_id IN (10027,10099,10100) THEN " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Existing recovery balance was inserted again'; END IF; END");

            GachaMySqlTestEnvironment.InitializeServerServices(connectionBuilder.ConnectionString);
            GM_AccountEntityMgr.Instance.Init();
            GM_ItemMgr.Instance.ConfigureStamina(new[]
            {
                Configuration(),
                new StaminaRecoveryConfiguration
                {
                    ItemId = 10093, NaturalCap = 3, InventoryLimit = 9999, RecoverySeconds = 0,
                    DailyResetTime = TimeSpan.FromHours(4), BusinessUtcOffset = TimeSpan.FromHours(8)
                }
            });
            GM_ItemMgr.Instance.ConfigureActivityPoints(new Dictionary<int, int> { [10099] = 1, [10100] = 2 });

            ItemInventoryResult first = GM_ItemMgr.Instance.GetAllItems(playerId);
            Assert.Equal(ItemInventoryStatus.Success, first.Status);
            Assert.Equal(20, first.Items.Single(item => item.ItemId == 10027).Quantity);
            Assert.Equal(3, first.Items.Single(item => item.ItemId == 10093).Quantity);
            Assert.DoesNotContain(first.Items, item => item.ItemId == 10100);
            Assert.Equal(0, GM_ItemMgr.Instance.GetQuantity(playerId, 10099));
            Assert.Equal(0, GM_ItemMgr.Instance.GetQuantity(playerId, 10100));
            await using (var verify = new MySqlCommand(
                $"SELECT quantity,stamina_settled_at IS NOT NULL " +
                $"FROM player_item WHERE player_id={playerId} AND item_id=10027", db))
            await using (MySqlDataReader reader = await verify.ExecuteReaderAsync())
            {
                Assert.True(await reader.ReadAsync());
                Assert.Equal(20, reader.GetInt64(0));
                Assert.True(reader.GetBoolean(1));
            }

            await Execute(db,
                $"UPDATE player_item SET stamina_settled_at=DATE_SUB(UTC_TIMESTAMP(6),INTERVAL 1440 SECOND) " +
                $"WHERE player_id={playerId} AND item_id=10027");
            ItemInventoryResult recovered = GM_ItemMgr.Instance.GetAllItems(playerId);
            Assert.Equal(22, recovered.Items.Single(item => item.ItemId == 10027).Quantity);
            Assert.Equal(3, recovered.Items.Single(item => item.ItemId == 10093).Quantity);
            await using var activity = new MySqlCommand(
                $"SELECT quantity FROM player_item WHERE player_id={playerId} AND item_id=10100", db);
            Assert.Equal(0L, Convert.ToInt64(await activity.ExecuteScalarAsync()));
            async Task<long> Count(string predicate = "1=1")
            {
                await using var cmd = new MySqlCommand(
                    $"SELECT COUNT(*) FROM player_item_recovery_record WHERE player_id={playerId} AND {predicate}", db);
                return Convert.ToInt64(await cmd.ExecuteScalarAsync());
            }
            Assert.Equal(3, await Count());
            Assert.Equal(1, await Count("recovery_type=1 AND JSON_EXTRACT(item_changes_json,'$[0].Delta')=2"));
            Assert.Equal(1, await Count("recovery_type=2 AND JSON_EXTRACT(item_changes_json,'$[0].Delta')=3"));
            Assert.Equal(1, await Count("recovery_type=4 AND JSON_EXTRACT(item_changes_json,'$[0].Delta')=-40"));

            await Execute(db, $"UPDATE player_item SET quantity=60,stamina_settled_at=UTC_TIMESTAMP(6) " +
                $"WHERE player_id={playerId} AND item_id=10027");
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(playerId, new Dictionary<int, long>());
            online.uPlayer.playerInfo = new Player { id = playerId };
            online.uItem = default;
            var manager = GM_ItemMgr.Instance;
            Assert.Equal(60, manager.GetAllItems(playerId).Items.Single(item => item.ItemId == 10027).Quantity);

            object liveConnection = connectionField.GetValue(DBService.Instance);
            try
            {
                connectionField.SetValue(DBService.Instance, null);
                for (int i = 0; i < 2; i++)
                {
                    ItemInventoryResult warm = manager.GetAllItems(playerId);
                    Assert.Equal(ItemInventoryStatus.Success, warm.Status);
                    Assert.Equal(60, warm.Items.Single(item => item.ItemId == 10027).Quantity);
                    Assert.DoesNotContain(warm.Items, item => item.ItemId == 10100);
                    Assert.Equal(0, manager.GetQuantity(playerId, 10099));
                    Assert.Equal(0, manager.GetQuantity(playerId, 10100));
                }
            }
            finally
            {
                connectionField.SetValue(DBService.Instance, liveConnection);
            }

            Assert.Equal(3, await Count());
            await Execute(db, $"UPDATE player_item SET quantity=59,stamina_settled_at=UTC_TIMESTAMP(6) " +
                $"WHERE player_id={playerId} AND item_id=10027");
            manager.SyncCommittedQuantities(playerId, new Dictionary<int, long> { [10027] = 59 });
            Assert.Equal(59, manager.GetAllItems(playerId).Items.Single(item => item.ItemId == 10027).Quantity);

            await Execute(db, $"UPDATE player_item SET stamina_settled_at=UTC_TIMESTAMP(6)-INTERVAL 8 DAY " +
                $"WHERE player_id={playerId} AND item_id IN (10027,10100);" +
                $"UPDATE player_item SET quantity=40 WHERE player_id={playerId} AND item_id=10100;" +
                "CREATE TRIGGER reject_recovery_update BEFORE INSERT ON player_item_recovery_record FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='Recovery write failed'");
            manager.SyncCommittedQuantities(playerId, new Dictionary<int, long> { [10027] = 59, [10100] = 40 });
            Assert.Equal(ItemInventoryStatus.Failed, manager.GetAllItems(playerId).Status);
            Assert.Null(online.uItem.quantities);
            Assert.Equal(3, await Count());
            Assert.Equal(59, await GachaMySqlTestEnvironment.ReadScalarAsync(db,
                $"SELECT quantity FROM player_item WHERE player_id={playerId} AND item_id=10027"));
            await Execute(db, "DROP TRIGGER reject_recovery_update");
            ItemInventoryResult retried = manager.GetAllItems(playerId);
            Assert.Equal(60, retried.Items.Single(item => item.ItemId == 10027).Quantity);
            Assert.DoesNotContain(retried.Items, item => item.ItemId == 10100);
            Assert.Equal(5, await Count());
        }
        finally
        {
            GM_ItemMgr.Instance.ConfigureActivityPoints(new Dictionary<int, int>());
            GM_ItemMgr.Instance.ConfigureStamina(null);
            GM_EntityMgr.Instance.RemovePlayer(playerId);
            GM_AccountEntityMgr.Instance.Init();
            connectionField.SetValue(DBService.Instance, previousConnection);
            await Execute(admin, $"DROP DATABASE IF EXISTS `{database}`");
        }
    }

    private static StaminaRecoveryConfiguration Configuration() => new()
    {
        ItemId = 10027,
        NaturalCap = 60,
        InventoryLimit = 9999,
        RecoverySeconds = 720,
        DailyResetTime = TimeSpan.FromHours(4),
        BusinessUtcOffset = TimeSpan.FromHours(8)
    };

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "sql/zombie_game.sql")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Server source root not found.");
    }

    private static async Task Execute(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
