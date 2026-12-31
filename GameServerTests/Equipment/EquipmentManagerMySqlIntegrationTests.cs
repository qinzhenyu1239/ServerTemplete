using Framework.Core.Net;
using Framework.Core.Serializer;
using Game.Core.GM_Config;
using Game.Datas.Messages;
using Game.Entries.Controllers;
using Game.Core.GM_Item;
using Game;
using System.Text.RegularExpressions;
using Game.Core.EntityMgr;
using Game.Core.GM_Equipment;
using Game.Datas.DBEntities;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests.Equipment;

public sealed class EquipmentManagerMySqlIntegrationTests
{
    [Fact]
    public void UpgradeRequestPreservesTargetAndInventoryVersion()
    {
        var request = new ReqUpgradeEquipment { slotType = 3, targetLevel = 99, inventoryVersion = 5000000000 };
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(request, stream, out string error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ReqUpgradeEquipment), stream, out var decoded, out error), error);
        var actual = Assert.IsType<ReqUpgradeEquipment>(decoded);
        Assert.Equal((3, 99, 5000000000L), (actual.slotType, actual.targetLevel, actual.inventoryVersion));
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task UpgradeChecksBothBalancesAndChargesOnlyOnce()
    {
        const long playerId = 9000000000403;
        var config = GM_ConfigMgr.Instance;
        using var scope = config.Use(config.Build(Game.GameServer.BuildModuleConfigurations, null, false, null));
        var definition = config.Current.EquipmentUpgrades[1];
        var manager = GM_EquipmentMgr.Instance;
        string database = "equipment_test_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var db = await GachaMySqlTestEnvironment.OpenConnectionAsync(builder.ConnectionString);
        Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db, sql);
        await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{database}`");
            string schema = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_item", "player_equipment_slot", "player_task_progress",
                "player_task_reward_claim", "player_item_recovery_record", "player_gem_slot", "player_equipment_upgrade_record" })
                await Execute(Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` [(].*?;", RegexOptions.Singleline).Value);
            Task<long> Upgrades(string condition = "1=1") => GachaMySqlTestEnvironment.ReadScalarAsync(db,
                $"SELECT COUNT(*) FROM player_equipment_upgrade_record WHERE player_id={playerId} AND slot_type=1 AND {condition}");
            builder.Database = database;
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            await Execute($"INSERT INTO player(id,accountId,name) VALUES({playerId},123,'upgrade-test');" +
                $"INSERT INTO player_item(player_id,item_id,quantity) VALUES({playerId},10001,899),({playerId},10010,15)");
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(playerId, new Dictionary<int, long> { [10001] = 899, [10010] = 15 });
            online.uPlayer.playerInfo = new Player { id = playerId, accountId = 123 };
            var session = new IdSession { playerId = playerId };
            online.uPlayer.s = session;
            var controller = new EquipmentController();
            ResUpgradeEquipment Send(IdSession caller, int target, int slot = 1, long version = 0) =>
                Assert.IsType<ResUpgradeEquipment>(controller.DoUpgradeEquipment(caller,
                    new ReqUpgradeEquipment { slotType = slot, targetLevel = target, inventoryVersion = version }, playerId));
            Assert.Equal((int)Respones.AccountIsNotLogin, Send(null, 2).status);
            Assert.Equal((int)Respones.AccountIsNotLogin, Send(new IdSession { playerId = playerId }, 2).status);
            Assert.Equal((int)Respones.InvalidParams, Send(session, 2, 7).status);
            Assert.Equal((int)Respones.InvalidParams, Send(session, 0).status);
            Assert.Equal((int)Respones.InvalidParams, Send(session, 2).status);
            var first = Send(session, 1);
            Assert.Equal((int)Respones.OK, first.status);
            Assert.Equal(1, first.slots.First().slotLevel);
            Assert.All(first.slots.Skip(1), slot => Assert.Equal(0, slot.slotLevel));
            Assert.Equal((int)Respones.OK, Send(session, 1).status);
            Assert.Equal(599, await ItemQuantity(db, playerId, 10001));
            Assert.Equal(10, await ItemQuantity(db, playerId, 10010));
            Assert.Equal(1, await Upgrades());
            Assert.Equal(1, await Upgrades("previous_level=0 AND target_level=1 AND " +
                "JSON_CONTAINS(item_changes_json, JSON_OBJECT('ItemId',10001,'BeforeQuantity',899,'AfterQuantity',599,'Delta',-300)) AND " +
                "JSON_CONTAINS(item_changes_json, JSON_OBJECT('ItemId',10010,'BeforeQuantity',15,'AfterQuantity',10,'Delta',-5))"));
            Assert.Equal((int)Respones.InvalidParams, Send(session, 101).status);
            Assert.Equal((int)Respones.InvalidParams, Send(session, 3).status);
            Assert.Equal((int)Respones.ItemUseNotEnough, Send(session, 2).status);
            Assert.Equal(10, await ItemQuantity(db, playerId, 10010));
            await Execute($"UPDATE player_item SET quantity=IF(item_id=10001,600,9) WHERE player_id={playerId}");
            Assert.Equal((int)Respones.ItemUseNotEnough, Send(session, 2).status);
            Assert.Equal(600, await ItemQuantity(db, playerId, 10001));
            await Execute($"UPDATE player_item SET quantity=10 WHERE player_id={playerId} AND item_id=10010");
            var baseline = GM_ItemMgr.Instance.GetInventoryUpdate(playerId, 0);
            Assert.Equal(ItemInventoryStatus.Success, baseline.Status);
            var response = Send(session, 2, version: baseline.Version);
            Assert.True(response.status == (int)Respones.OK, response.errorMessage);
            Assert.Equal(2, response.slots.First().slotLevel);
            Assert.Equal(6, response.slots.Count);
            Assert.Equal(baseline.Version, response.inventory.baseVersion);
            Assert.Contains(response.inventory.items, item => item.itemId == 10001 && item.quantity == 0);
            Assert.Contains(response.inventory.items, item => item.itemId == 10010 && item.quantity == 0);
            Assert.Equal((int)Respones.OK, Send(session, 2).status);
            Assert.Equal(2, manager.GetOverview(playerId).Slots.First().SlotLevel);
            Assert.Equal(0, await ItemQuantity(db, playerId, 10001));
            Assert.Equal(0, await ItemQuantity(db, playerId, 10010));

            // Fail after the deductions to verify transactional rollback.
            await Execute($"INSERT INTO player_item(player_id,item_id,quantity) VALUES({playerId},10001,1800),({playerId},10010,30) " +
                "ON DUPLICATE KEY UPDATE quantity=VALUES(quantity)");
            await Execute("CREATE TRIGGER fail_upgrade BEFORE UPDATE ON player_equipment_slot FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='forced upgrade failure'");
            Assert.Equal((int)Respones.EquipmentUpdateFailed, Send(session, 3).status);
            Assert.Equal(1800, await ItemQuantity(db, playerId, 10001));
            Assert.Equal(30, await ItemQuantity(db, playerId, 10010));
            Assert.Equal(2, manager.GetOverview(playerId).Slots.First().SlotLevel);
            await Execute("DROP TRIGGER fail_upgrade");
            await Execute("CREATE TRIGGER fail_receipt BEFORE INSERT ON player_equipment_upgrade_record FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='forced receipt failure'");
            Assert.Equal((int)Respones.EquipmentUpdateFailed, Send(session, 3).status);
            Assert.Equal(1800, await ItemQuantity(db, playerId, 10001));
            Assert.Equal(30, await ItemQuantity(db, playerId, 10010));
            Assert.Equal(2, manager.GetOverview(playerId).Slots.First().SlotLevel);
            Assert.Equal(2, await Upgrades());
            await Execute("DROP TRIGGER fail_receipt");

            var duplicates = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
                Task.Run(() => manager.Upgrade(playerId, definition, 3))));
            Assert.All(duplicates, result => Assert.Equal(EquipmentStatus.Success, result.Status));
            Assert.Equal(900, await ItemQuantity(db, playerId, 10001));
            Assert.Equal(15, await ItemQuantity(db, playerId, 10010));
            Assert.Equal(3, await Upgrades());
            Assert.Equal(1, await Upgrades("previous_level=2 AND target_level=3"));
            GM_EntityMgr.Instance.RemovePlayer(playerId);
            Assert.Equal(3, manager.GetOverview(playerId).Slots.First().SlotLevel);
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(playerId);
            await Execute($"DROP DATABASE `{database}`");
            GachaMySqlTestEnvironment.InitializeServerServices(GachaMySqlTestEnvironment.ReadConnectionString());
        }
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task Decompose_UsesItemIdPreservesEquippedCopyAndIsIdempotent()
    {
        const long playerId = 9000000000402;
        const int equipmentItemId = 2001;
        const int rewardItemId = 10010;
        string connectionString = GachaMySqlTestEnvironment.ReadConnectionString();
        await using MySqlConnection connection =
            await GachaMySqlTestEnvironment.OpenConnectionAsync(connectionString);
        await Cleanup(connection, playerId);
        try
        {
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection,
                $"INSERT INTO player(id,accountId,name) VALUES({playerId},0,'equipment-decompose-test');" +
                $"INSERT INTO player_item(player_id,item_id,quantity,is_on_use) " +
                $"VALUES({playerId},{equipmentItemId},2,1);" +
                $"UPDATE player_equipment_slot SET equipped_item_id={equipmentItemId} " +
                $"WHERE player_id={playerId} AND slot_type=1;");
            GachaMySqlTestEnvironment.InitializeServerServices(connectionString);
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(
                playerId, new Dictionary<int, long> { [equipmentItemId] = 2 });
            online.uPlayer.playerInfo = new Player { id = playerId };
            online.uItem.usedItemIds = new HashSet<int> { equipmentItemId };

            EquipmentDecomposeResult first = GM_EquipmentMgr.Instance.Decompose(
                DecomposeCommand(playerId, equipmentItemId, "11111111111111111111111111111111", rewardItemId));
            Assert.Equal(EquipmentDecomposeStatus.Success, first.Status);
            Assert.Equal(1, await ItemQuantity(connection, playerId, equipmentItemId));
            Assert.Equal(1, await ItemQuantity(connection, playerId, rewardItemId));

            EquipmentDecomposeResult duplicate = GM_EquipmentMgr.Instance.Decompose(
                DecomposeCommand(playerId, equipmentItemId, "11111111111111111111111111111111", rewardItemId));
            Assert.Equal(EquipmentDecomposeStatus.Success, duplicate.Status);
            Assert.Equal(1, await ItemQuantity(connection, playerId, equipmentItemId));
            Assert.Equal(1, await ItemQuantity(connection, playerId, rewardItemId));

            EquipmentDecomposeResult reserved = GM_EquipmentMgr.Instance.Decompose(
                DecomposeCommand(playerId, equipmentItemId, "22222222222222222222222222222222", rewardItemId));
            Assert.Equal(EquipmentDecomposeStatus.NotEnough, reserved.Status);
            Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(connection,
                $"SELECT COUNT(item_changes_json) FROM player_equipment_decompose_operation WHERE player_id={playerId}"));
            Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(connection,
                $"SELECT COUNT(*) FROM player_equipment_decompose_operation WHERE player_id={playerId} " +
                "AND JSON_EXTRACT(item_changes_json,'$[0].ItemId')=2001 AND JSON_EXTRACT(item_changes_json,'$[0].Delta')=-1 " +
                "AND JSON_EXTRACT(item_changes_json,'$[0].BeforeQuantity')=2 AND JSON_EXTRACT(item_changes_json,'$[0].AfterQuantity')=1"));

            Assert.Equal(EquipmentStatus.Success,
                GM_EquipmentMgr.Instance.SetEquipment(playerId, 1, null).Status);
            EquipmentDecomposeResult last = GM_EquipmentMgr.Instance.Decompose(
                DecomposeCommand(playerId, equipmentItemId, "33333333333333333333333333333333", rewardItemId));
            Assert.Equal(EquipmentDecomposeStatus.Success, last.Status);
            Assert.Equal(0, await ItemQuantity(connection, playerId, equipmentItemId));
            Assert.Equal(2, await ItemQuantity(connection, playerId, rewardItemId));

            EquipmentDecomposeResult conflict = GM_EquipmentMgr.Instance.Decompose(
                DecomposeCommand(playerId, 2002, "11111111111111111111111111111111", rewardItemId));
            Assert.Equal(EquipmentDecomposeStatus.Conflict, conflict.Status);
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(playerId);
            await Cleanup(connection, playerId);
        }
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task BatchDecompose_ReservesEquippedCopiesCommitsAtomicallyAndReplaysByContents()
    {
        const long playerId = 9000000000404;
        var config = GM_ConfigMgr.Instance;
        using var scope = config.Use(config.Build(Game.GameServer.BuildModuleConfigurations, null, false, null));
        string database = "equipment_test_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var db = await GachaMySqlTestEnvironment.OpenConnectionAsync(builder.ConnectionString);
        Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db, sql);
        await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{database}`");
            string schema = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_item", "player_equipment_slot", "player_task_progress",
                "player_task_reward_claim", "player_item_recovery_record", "player_gem_slot", "player_equipment_decompose_operation" })
                await Execute(Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` [(].*?;", RegexOptions.Singleline).Value);
            builder.Database = database;
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            await Execute($"INSERT INTO player(id,accountId,name) VALUES({playerId},123,'batch-test');" +
                "INSERT INTO player_item(player_id,item_id,quantity,is_on_use) VALUES" +
                $"({playerId},2001,3,0),({playerId},2007,3,1);");
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(playerId, new Dictionary<int, long> { [2001] = 3, [2007] = 3 });
            online.uPlayer.playerInfo = new Player { id = playerId, accountId = 123 };
            online.uItem.usedItemIds = new HashSet<int> { 2007 };
            var session = online.uPlayer.s = new IdSession { playerId = playerId };
            var controller = new EquipmentController();
            static EquipmentDecomposeItemMessage Line(int id, long quantity) => new() { itemId = id, quantity = quantity };
            ResDecomposeEquipment Send(ReqDecomposeEquipment request)
            {
                request.operationId ??= Guid.NewGuid().ToString("N");
                return Assert.IsType<ResDecomposeEquipment>(controller.DoDecomposeEquipment(session, request, playerId));
            }

            Assert.Equal((int)Respones.InvalidParams, Send(new() { itemId = 2001, items = [Line(2007, 1)] }).result.status);
            Assert.Equal((int)Respones.InvalidParams, Send(new()).result.status);
            Assert.Equal((int)Respones.InvalidParams, Send(new()
            {
                items = Enumerable.Repeat(Line(2001, 1), EquipmentDecomposeCommand.MaxLines + 1).ToList()
            }).result.status);
            Assert.Equal((int)Respones.InvalidParams, Send(new() { items = [Line(2001, 0)] }).result.status);
            Assert.Equal((int)Respones.InvalidParams, Send(new() { items = [Line(2001, long.MaxValue), Line(2001, 1)] }).result.status);
            Assert.Equal((int)Respones.EquipmentDecomposeNotAllowed, Send(new() { items = [Line(2001, 1), Line(10010, 1)] }).result.status);
            var unavailable = new ReqDecomposeEquipment { items = [Line(2001, 3), Line(2007, 2), Line(2007, 1)] };
            Assert.Equal((int)Respones.EquipmentDecomposeNotEnough, Send(unavailable).result.status);
            Assert.Equal((int)Respones.EconomicOperationConflict,
                Send(new() { operationId = unavailable.operationId, items = [Line(2001, 3)] }).result.status);

            // Fail the final snapshot write after both deductions and the grant, then retry the same operation.
            string op = Guid.NewGuid().ToString("N");
            var batch = new ReqDecomposeEquipment { operationId = op, items = [Line(2007, 2), Line(2001, 1), Line(2001, 2)] };
            await Execute("CREATE TRIGGER fail_snapshot BEFORE UPDATE ON player_equipment_decompose_operation FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='forced snapshot failure'");
            Assert.Equal((int)Respones.EquipmentDecomposeFailed, Send(batch).result.status);
            await Execute("DROP TRIGGER fail_snapshot");
            Assert.Equal(3, await ItemQuantity(db, playerId, 2001));
            Assert.Equal(3, await ItemQuantity(db, playerId, 2007));
            Assert.Equal(0, await ItemQuantity(db, playerId, 10010));
            Assert.Equal(0, await Scalar(db, $"SELECT COUNT(*) FROM player_equipment_decompose_operation WHERE operation_id='{op}'"));

            batch.inventoryVersion = GM_ItemMgr.Instance.GetInventoryUpdate(playerId, 0).Version;
            var success = Send(batch);
            Assert.Equal((int)Respones.OK, success.result.status);
            Assert.Equal(op, success.result.operationId);
            Assert.Equal(0, success.result.itemId);
            Assert.Equal(new[] { (2001, 3L), (2007, 2L) }, success.result.items.Select(i => (i.itemId, i.quantity)));
            long reward = 3 * config.Current.Decomposition[2001].Rewards[10010] + 2 * config.Current.Decomposition[2007].Rewards[10010];
            Assert.Equal(reward, Assert.Single(success.result.rewards).quantity);
            Assert.Equal(batch.inventoryVersion, success.inventory.baseVersion);
            Assert.Contains(success.inventory.items, i => i.itemId == 2001 && i.quantity == 0);
            Assert.Contains(success.inventory.items, i => i.itemId == 2007 && i.quantity == 1 && i.isOnUse);
            Assert.Contains(success.inventory.items, i => i.itemId == 10010 && i.quantity == reward);
            Assert.Equal(1, await Scalar(db, "SELECT COUNT(*) FROM player_equipment_decompose_operation " +
                $"WHERE operation_id='{op}' AND JSON_LENGTH(item_changes_json)=2 " +
                "AND JSON_EXTRACT(item_changes_json,'$[0].ItemId')=2001 AND JSON_EXTRACT(item_changes_json,'$[0].Delta')=-3 " +
                "AND JSON_EXTRACT(item_changes_json,'$[1].ItemId')=2007 AND JSON_EXTRACT(item_changes_json,'$[1].Delta')=-2"));

            var replay = Send(new() { operationId = op, items = [Line(2001, 3), Line(2007, 2)] });
            Assert.Equal((int)Respones.OK, replay.result.status);
            Assert.Equal(reward, Assert.Single(replay.result.rewards).quantity);
            Assert.Equal((int)Respones.EconomicOperationConflict,
                Send(new() { operationId = op, items = [Line(2001, 3), Line(2007, 1)] }).result.status);
            Assert.Equal((int)Respones.EconomicOperationConflict, Send(new() { operationId = op, itemId = 2001 }).result.status);
            Assert.Equal(0, await ItemQuantity(db, playerId, 2001));
            Assert.Equal(1, await ItemQuantity(db, playerId, 2007));
            Assert.Equal(reward, await ItemQuantity(db, playerId, 10010));

            // Replaying a pre-batch snapshot must work even when the original equipment is gone.
            var legacyId = Guid.NewGuid().ToString("N");
            await Execute("INSERT INTO player_equipment_decompose_operation " +
                "(player_id,operation_id,item_id,result_status,response_json,created_at,expires_at) " +
                $"VALUES({playerId},'{legacyId}',2001,0,JSON_OBJECT('Status',0,'OperationId','{legacyId}','ItemId',2001)," +
                "UTC_TIMESTAMP(),UTC_TIMESTAMP()+INTERVAL 1 DAY)");
            var legacy = Send(new() { operationId = legacyId, items = [Line(2001, 1)] });
            Assert.Equal((int)Respones.OK, legacy.result.status);
            Assert.Equal(2001, legacy.result.itemId);
            Assert.Equal(1, Assert.Single(legacy.result.items).quantity);
            Assert.Equal((int)Respones.EconomicOperationConflict,
                Send(new() { operationId = legacyId, items = [Line(2001, 2)] }).result.status);
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(playerId);
            await Execute($"DROP DATABASE `{database}`");
            GachaMySqlTestEnvironment.InitializeServerServices(GachaMySqlTestEnvironment.ReadConnectionString());
        }
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task GetEquipReplaceAndUnequip_KeepSlotsAndItemFlagsConsistent()
    {
        const long playerId = 9000000000401;
        const int firstItemId = 980001;
        const int secondItemId = 980002;
        string connectionString = GachaMySqlTestEnvironment.ReadConnectionString();
        await using MySqlConnection connection =
            await GachaMySqlTestEnvironment.OpenConnectionAsync(connectionString);
        await Cleanup(connection, playerId);
        try
        {
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection,
                $"INSERT INTO player(id,accountId,name) VALUES({playerId},0,'equipment-test');" +
                $"INSERT INTO player_item(player_id,item_id,quantity,is_on_use) VALUES" +
                $"({playerId},{firstItemId},1,0),({playerId},{secondItemId},1,0);");
            GachaMySqlTestEnvironment.InitializeServerServices(connectionString);
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(
                playerId, new Dictionary<int, long>
                {
                    [firstItemId] = 1,
                    [secondItemId] = 1
                });
            online.uPlayer.playerInfo = new Player { id = playerId };

            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection,
                $"DELETE FROM player_equipment_slot WHERE player_id={playerId} AND slot_type IN (1,3);");
            EquipmentOverviewResult overview = GM_EquipmentMgr.Instance.GetOverview(playerId);
            Assert.Equal(EquipmentStatus.Success, overview.Status);
            Assert.Equal(6, overview.Slots.Count);
            Assert.Same(overview.Slots, GM_EquipmentMgr.Instance.GetOverview(playerId).Slots);
            Assert.All(overview.Slots, slot => Assert.Equal(0, slot.SlotLevel));

            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection,
                $"DELETE FROM player_equipment_slot WHERE player_id={playerId} AND slot_type=2;");
            EquipmentChangeResult first = GM_EquipmentMgr.Instance.SetEquipment(
                playerId, 2, Definition(firstItemId, 2));
            Assert.Equal(EquipmentStatus.Success, first.Status);
            Assert.Equal(6, first.Slots.Count);
            Assert.NotSame(overview.Slots, first.Slots);
            Assert.Same(first.Slots, GM_EquipmentMgr.Instance.GetOverview(playerId).Slots);
            Assert.Equal(firstItemId, first.Slots.Single(slot => slot.SlotType == 2).EquippedItemId);
            Assert.Equal(1, await Scalar(connection,
                $"SELECT is_on_use FROM player_item WHERE player_id={playerId} AND item_id={firstItemId}"));

            EquipmentChangeResult replacement = GM_EquipmentMgr.Instance.SetEquipment(
                playerId, 2, Definition(secondItemId, 2));
            Assert.Equal(EquipmentStatus.Success, replacement.Status);
            Assert.Equal(0, await Scalar(connection,
                $"SELECT is_on_use FROM player_item WHERE player_id={playerId} AND item_id={firstItemId}"));
            Assert.Equal(1, await Scalar(connection,
                $"SELECT is_on_use FROM player_item WHERE player_id={playerId} AND item_id={secondItemId}"));

            Assert.Equal(EquipmentStatus.Success, GM_EquipmentMgr.Instance.SetEquipment(
                playerId, 2, Definition(secondItemId, 2)).Status);
            Assert.Equal(EquipmentStatus.ItemNotOwned, GM_EquipmentMgr.Instance.SetEquipment(
                playerId, 2, Definition(999999, 2)).Status);
            Assert.Equal(EquipmentStatus.Invalid, GM_EquipmentMgr.Instance.SetEquipment(
                playerId, 2, Definition(firstItemId, 3)).Status);

            EquipmentChangeResult unequipped = GM_EquipmentMgr.Instance.SetEquipment(playerId, 2, null);
            Assert.Equal(EquipmentStatus.Success, unequipped.Status);
            Assert.Equal(0, unequipped.Slots.Single(slot => slot.SlotType == 2).EquippedItemId);
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection,
                $"UPDATE player_equipment_slot SET updated_at='2020-01-01' WHERE player_id={playerId} AND slot_type=2");
            var repeated = GM_EquipmentMgr.Instance.SetEquipment(playerId, 2, null);
            Assert.Equal(EquipmentStatus.Success, repeated.Status);
            Assert.Equal(0, repeated.Slots.Single(slot => slot.SlotType == 2).EquippedItemId);
            Assert.Equal(2020, await Scalar(connection,
                $"SELECT YEAR(updated_at) FROM player_equipment_slot WHERE player_id={playerId} AND slot_type=2"));
            Assert.Equal(0, await Scalar(connection,
                $"SELECT is_on_use FROM player_item WHERE player_id={playerId} AND item_id={secondItemId}"));
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(playerId);
            await Cleanup(connection, playerId);
        }
    }

    private static EquipmentDefinition Definition(int itemId, int slotType) => new()
    {
        ItemId = itemId,
        SlotType = slotType
    };

    private static EquipmentDecomposeCommand DecomposeCommand(
        long playerId, int itemId, string operationId, int rewardItemId) => new()
    {
        PlayerId = playerId,
        ItemId = itemId,
        OperationId = operationId,
        Definition = new EquipmentDecomposeDefinition
        {
            ItemId = itemId,
            Rewards = new Dictionary<int, long> { [rewardItemId] = 1 }
        }
    };

    private static async Task<long> ItemQuantity(
        MySqlConnection connection, long playerId, int itemId)
    {
        await using var command = new MySqlCommand(
            "SELECT COALESCE(MAX(quantity),0) FROM player_item " +
            "WHERE player_id=@playerId AND item_id=@itemId", connection);
        command.Parameters.AddWithValue("@playerId", playerId);
        command.Parameters.AddWithValue("@itemId", itemId);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task<long> Scalar(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static Task Cleanup(MySqlConnection connection, long playerId) =>
        GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection,
            $"DELETE FROM player_equipment_decompose_operation WHERE player_id={playerId};" +
            $"DELETE FROM player_equipment_slot WHERE player_id={playerId};" +
            $"DELETE FROM player_item WHERE player_id={playerId};" +
            $"DELETE FROM player WHERE id={playerId};");
}
