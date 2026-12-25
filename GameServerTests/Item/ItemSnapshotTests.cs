using System.Configuration;
using System.Reflection;
using System.Text.RegularExpressions;
using Framework.Core.Serializer;
using Framework.Core.Utils;
using Game;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Gem;
using Game.Core.GM_Item;
using Game.Datas.DBEntities;
using Game.Datas.Excels;
using Game.Datas.Messages;
using Game.Entries.Controllers;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests.Inventory;

public sealed class ItemSnapshotTests
{
    [Fact]
    public void CommittedDebitsAndGrantsPreserveRecoveryCursorsOnlyWhenKnown()
    {
        const long id = -992109;
        const int stamina = 10027;
        GM_EntityMgr.Instance.Init();
        var entity = GachaMySqlTestEnvironment.AddOnlinePlayer(id, new Dictionary<int, long> { [stamina] = 60 });
        try
        {
            var manager = GM_ItemMgr.Instance;
            var now = DateTime.UtcNow;
            manager.SyncCommittedDebit(id, new GM_ItemMgr.StaminaDebit(stamina, 60, 59, now));
            Assert.Equal(59, entity.uItem.staminaStates[stamina].Quantity);
            Assert.Equal(now, entity.uItem.staminaStates[stamina].SettledAtUtc);
            var grant = new ItemGrantResult { StaminaCursors = new() { [stamina] = now.AddSeconds(1) } };
            grant.Quantities[stamina] = 60;
            Assert.True(manager.SyncCommittedGrant(id, grant, grant.Quantities));
            Assert.Equal(60, entity.uItem.staminaStates[stamina].Quantity);
            Assert.Equal(now.AddSeconds(1), entity.uItem.staminaStates[stamina].SettledAtUtc);
            manager.SyncCommittedQuantities(id, new Dictionary<int, long> { [stamina] = 58 });
            Assert.False(entity.uItem.staminaStates.ContainsKey(stamina));
        }
        finally { GM_EntityMgr.Instance.RemovePlayer(id); }
    }

    [Fact]
    public void OnlineSnapshotPreservesUseFlagsAndQuantityOnlyUpdates()
    {
        GM_EntityMgr.Instance.Init();
        var player = GachaMySqlTestEnvironment.AddOnlinePlayer(-992101,
            new Dictionary<int, long> { [2001] = 2, [11001] = 1 });
        player.uItem.usedItemIds = new HashSet<int> { 2001, 11001 };
        try
        {
            player.uGem.instances = new Dictionary<long, GemInstanceSnapshot>();
            player.uGem.slots = new Dictionary<int, GemSlotSnapshot>();
            player.uGem.isLoaded = true;
            GM_ItemMgr.Instance.SyncCommittedQuantities(-992101, new Dictionary<int, long> { [2001] = 3 });
            Assert.True(player.uGem.isLoaded);
            var rows = GM_ItemMgr.Instance.GetAllItems(-992101).Items;
            Assert.All(rows, row => Assert.True(row.IsOnUse));
            Assert.Equal(3, rows.Single(x => x.ItemId == 2001).Quantity);
        }
        finally { GM_EntityMgr.Instance.RemovePlayer(-992101); }
    }

    [Fact]
    public void GoogleCodecPreservesUseStateAndCommands()
    {
        var source = new ResGetPlayerItems { status = (int)Respones.OK,
            items = new() { new PlayerItemMessage { itemId = 2001, quantity = (long)int.MaxValue + 2, isOnUse = true } } };
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(source, stream, out var error), error);
        stream.Position = 0;
        var decoded = Assert.IsType<ResGetPlayerItems>(Framework.Core.Serializer.GoogleProtocolCodec.ReadPayload(typeof(ResGetPlayerItems), stream));
        Assert.True(Assert.Single(decoded.items).isOnUse);
        Assert.Equal(source.items[0].quantity, decoded.items[0].quantity);
        Assert.Equal(89, (int)Cmd.eGetPlayerItemsReq);
        Assert.Equal(90, (int)Cmd.eGetPlayerItemsRes);
        // A pre-upgrade item payload with only tags 1 and 2 defaults to not in use.
        using var old = new MemoryStream(new byte[] { 8, 1, 16, 2 });
        Assert.False(Assert.IsType<PlayerItemMessage>(Framework.Core.Serializer.GoogleProtocolCodec.ReadPayload(typeof(PlayerItemMessage), old)).isOnUse);
    }

    [Fact]
    public void ZombieItemCsvLoadsAllFieldsThroughConfigManager()
    {
        var csv = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Configs", "Csvs", "Item.csv"));
        var snapshot = new Game.Core.GM_Config.ConfigSnapshot(1, _ => csv);
        var items = snapshot.GetAll<Item>();
        Assert.Equal(new CsvReaderByString(csv).RowCount - 3, items.Count);
        Assert.Equal("金币", items.Single(x => x.id == 10001).name_cn);
        Item sweepTicket = items.Single(x => x.id == 10093);
        Assert.Equal("扫荡券", sweepTicket.name_cn);
        Assert.Equal(9999, sweepTicket.ItemMAX);
        Assert.False(string.IsNullOrEmpty(items.Single(x => x.id == 2001).RateValue));
        Assert.Equal("2", items.Single(x => x.id == 11001).SkinID);
    }

    [DatabaseFact, Trait("Category", "Database")]
    public async System.Threading.Tasks.Task PrivateDatabaseQueryReloadAndControllerPreserveUseFlags()
    {
        string database = "codex_item_" + Guid.NewGuid().ToString("N");
        var connection = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = new MySqlConnection(connection.ConnectionString);
        await admin.OpenAsync();
        await Execute(admin, $"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        connection.Database = database;
        var field = typeof(DBService).GetField("connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var old = field.GetValue(DBService.Instance);
        try
        {
            await using var db = new MySqlConnection(connection.ConnectionString);
            await db.OpenAsync();
            string sql = await File.ReadAllTextAsync(Path.Combine(FindRoot(), "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_item", "player_gem_slot" })
                await Execute(db, Regex.Match(sql, @"CREATE TABLE IF NOT EXISTS `" + table + @"`[\s\S]*?\) ENGINE=[^;]+;").Value);
            await Execute(db, "INSERT INTO player(id,accountId,name,avatarId,createTime,status) VALUES(992101,992101,'item-test',0,0,0),(992102,992102,'other',0,0,0);" +
                "INSERT INTO player_item(player_id,item_id,quantity,is_on_use) VALUES(992101,2001,2,1),(992101,11001,1,1),(992101,10001,30,0),(992101,10002,0,0),(992102,2002,99,1);");
            GachaMySqlTestEnvironment.InitializeServerServices(connection.ConnectionString);
            GM_AccountEntityMgr.Instance.Init();
            var controller = new ItemController();
            var response = (ResGetPlayerItems)controller.DoGetPlayerItems(null, new ReqGetPlayerItems(), 992101);
            Assert.Equal((int)Respones.OK, response.status);
            Assert.Equal(3, response.items.Count);
            Assert.True(response.items.Single(x => x.itemId == 2001).isOnUse);
            Assert.True(response.items.Single(x => x.itemId == 11001).isOnUse);
            Assert.DoesNotContain(response.items, x => x.itemId == 2002 || x.itemId == 10002);
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(992101, new Dictionary<int, long>());
            online.uPlayer.playerInfo = new Player { id = 992101 };
            Game.Datas.GMEntities.ItemComponent.Reload(online);
            Assert.Equal(2, GM_ItemMgr.Instance.GetAllItems(992101).Items.Count(x => x.IsOnUse));
            GM_ItemMgr.Instance.SyncCommittedQuantities(992101, new Dictionary<int, long> { [10001] = 40 });
            Assert.Equal(2, GM_ItemMgr.Instance.GetAllItems(992101).Items.Count(x => x.IsOnUse));
            Assert.Empty(GM_ItemMgr.Instance.GetAllItems(992103).Items);
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(992101);
            GM_AccountEntityMgr.Instance.Init();
            field.SetValue(DBService.Instance, old);
            await Execute(admin, $"DROP DATABASE `{database}`");
        }
    }
    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "sql/zombie_game.sql"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException("Server source root not found.");
    }
    private static async System.Threading.Tasks.Task Execute(MySqlConnection connection, string sql)
    { using var cmd = new MySqlCommand(sql, connection); await cmd.ExecuteNonQueryAsync(); }
}
