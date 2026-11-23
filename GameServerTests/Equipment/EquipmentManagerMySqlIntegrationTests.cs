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

            EquipmentOverviewResult overview = GM_EquipmentMgr.Instance.GetOverview(playerId);
            Assert.Equal(EquipmentStatus.Success, overview.Status);
            Assert.Equal(6, overview.Slots.Count);
            Assert.All(overview.Slots, slot => Assert.Equal(1, slot.SlotLevel));

            EquipmentChangeResult first = GM_EquipmentMgr.Instance.SetEquipment(
                playerId, 2, Definition(firstItemId, 2));
            Assert.Equal(EquipmentStatus.Success, first.Status);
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

    private static async Task<long> Scalar(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static Task Cleanup(MySqlConnection connection, long playerId) =>
        GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection,
            $"DELETE FROM player_equipment_slot WHERE player_id={playerId};" +
            $"DELETE FROM player_item WHERE player_id={playerId};" +
            $"DELETE FROM player WHERE id={playerId};");
}
