using Game.Core.EntityMgr;
using Game.Core.GM_Equipment;
using Game.Datas.DBEntities;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests.Equipment;

public sealed class EquipmentManagerMySqlIntegrationTests
{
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
            Assert.All(overview.Slots, slot => Assert.Equal(1, slot.SlotLevel));

            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection,
                $"DELETE FROM player_equipment_slot WHERE player_id={playerId} AND slot_type=2;");
            EquipmentChangeResult first = GM_EquipmentMgr.Instance.SetEquipment(
                playerId, 2, Definition(firstItemId, 2));
            Assert.Equal(EquipmentStatus.Success, first.Status);
            Assert.Equal(6, first.Slots.Count);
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
