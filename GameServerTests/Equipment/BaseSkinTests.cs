using Framework.Core.Serializer;
using Game.Core.Db;
using Game.Core.GM_Item;
using Game.Datas.Messages;
using GameServerTests.Gacha;
using MySqlConnector;
using System.Reflection;

namespace GameServerTests.Equipment;

public sealed class BaseSkinTests
{
    [Fact]
    public void ProtocolRoundTripsTargetAndInventory()
    {
        var request = RoundTrip(new ReqSetBaseSkin { skinId = 3 });
        Assert.Equal(3, request.skinId);

        var response = RoundTrip(new ResSetBaseSkin
        {
            status = 1,
            inventory = new ResGetPlayerItems
            {
                status = 1,
                items = new List<PlayerItemMessage>
                {
                    new() { itemId = 11002, quantity = 1, isOnUse = true }
                }
            }
        });
        var item = Assert.Single(response.inventory.items);
        Assert.Equal(11002, item.itemId);
        Assert.True(item.isOnUse);
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task SetSkinPersistsSwitchAndResetWithoutChangingOtherItems()
    {
        var config = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString());
        string database = "codex_skin_" + Guid.NewGuid().ToString("N");
        config.Database = "";
        await using var admin = new MySqlConnection(config.ConnectionString);
        await admin.OpenAsync();
        await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(admin, $"CREATE DATABASE `{database}`");
        config.Database = database;

        var field = typeof(DBService).GetField("connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object original = field.GetValue(DBService.Instance);
        try
        {
            await using var db = new MySqlConnection(config.ConnectionString);
            await db.OpenAsync();
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db,
                "CREATE TABLE player (id BIGINT PRIMARY KEY);" +
                "CREATE TABLE player_item (id BIGINT PRIMARY KEY AUTO_INCREMENT, player_id BIGINT NOT NULL, " +
                "item_id INT NOT NULL, quantity BIGINT NOT NULL, is_on_use BIT NOT NULL, affix_id INT NULL, " +
                "last_daily_grant_date DATE NULL, stamina_settled_at DATETIME(6) NULL, aggregate_item_id INT NULL);" +
                "INSERT INTO player VALUES (1);" +
                "INSERT INTO player_item(player_id,item_id,quantity,is_on_use) VALUES (1,11001,1,0),(1,11002,1,0),(1,2001,1,1);");

            GachaMySqlTestEnvironment.InitializeServerServices(config.ConnectionString);
            var manager = GM_ItemMgr.Instance;
            int[] skins = { 11001, 11002, 11003 };
            Assert.Equal(BaseSkinChangeStatus.Success, manager.SetBaseSkin(1, 11001, skins));
            Assert.Equal(new[] { 2001, 11001 }, await ActiveItems());
            Assert.Equal(BaseSkinChangeStatus.NotOwned, manager.SetBaseSkin(1, 11003, skins));
            Assert.Equal(new[] { 2001, 11001 }, await ActiveItems());
            Assert.Equal(BaseSkinChangeStatus.Success, manager.SetBaseSkin(1, 11002, skins));
            Assert.Equal(BaseSkinChangeStatus.Success, manager.SetBaseSkin(1, 11002, skins));
            Assert.Equal(new[] { 2001, 11002 }, await ActiveItems());
            Assert.Equal(BaseSkinChangeStatus.Success, manager.SetBaseSkin(1, 0, skins));
            Assert.Equal(new[] { 2001 }, await ActiveItems());

            async Task<int[]> ActiveItems()
            {
                await using var command = new MySqlCommand(
                    "SELECT item_id FROM player_item WHERE player_id=1 AND is_on_use=1 ORDER BY item_id", db);
                await using var reader = await command.ExecuteReaderAsync();
                var items = new List<int>();
                while (await reader.ReadAsync()) items.Add(reader.GetInt32(0));
                return items.ToArray();
            }
        }
        finally
        {
            field.SetValue(DBService.Instance, original);
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(admin, $"DROP DATABASE `{database}`");
        }
    }

    private static T RoundTrip<T>(T message) where T : Message
    {
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(message, stream, out string error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(T), stream, out var decoded, out error), error);
        return Assert.IsType<T>(decoded);
    }
}
