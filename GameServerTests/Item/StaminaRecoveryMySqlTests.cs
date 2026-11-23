using System.Configuration;
using System.Reflection;
using System.Text.RegularExpressions;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Item;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests.Inventory;

public sealed class StaminaRecoveryMySqlTests
{
    [DatabaseFact, Trait("Category", "Database")]
    public async Task InventorySnapshotPersistsDailyGrantAndElapsedRecovery()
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
            foreach (string table in new[] { "player", "player_item" })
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
                $"INSERT INTO player_item(player_id,item_id,quantity) VALUES({playerId},10027,20);");

            GachaMySqlTestEnvironment.InitializeServerServices(connectionBuilder.ConnectionString);
            GM_AccountEntityMgr.Instance.Init();
            GM_ItemMgr.Instance.ConfigureStamina(Configuration());

            ItemInventoryResult first = GM_ItemMgr.Instance.GetAllItems(playerId);
            Assert.Equal(50, first.Items.Single(item => item.ItemId == 10027).Quantity);
            await using (var verify = new MySqlCommand(
                $"SELECT quantity,last_daily_grant_date IS NOT NULL,stamina_settled_at IS NOT NULL " +
                $"FROM player_item WHERE player_id={playerId} AND item_id=10027", db))
            await using (MySqlDataReader reader = await verify.ExecuteReaderAsync())
            {
                Assert.True(await reader.ReadAsync());
                Assert.Equal(50, reader.GetInt64(0));
                Assert.True(reader.GetBoolean(1));
                Assert.True(reader.GetBoolean(2));
            }

            await Execute(db,
                $"UPDATE player_item SET stamina_settled_at=DATE_SUB(UTC_TIMESTAMP(6),INTERVAL 1440 SECOND) " +
                $"WHERE player_id={playerId} AND item_id=10027");
            ItemInventoryResult recovered = GM_ItemMgr.Instance.GetAllItems(playerId);
            Assert.Equal(52, recovered.Items.Single(item => item.ItemId == 10027).Quantity);
        }
        finally
        {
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
        DailyGrant = 30,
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
