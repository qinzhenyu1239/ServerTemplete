using Game.Core.Maintenance;
using GameServerTests.Gacha;
using MySqlConnector;
using SqlSugar;

namespace GameServerTests.Idempotency;

public sealed class RetentionMySqlTests
{
    [DatabaseFact, Trait("Category", "Database")]
    public async Task StandardCleanupDeletesByCreationDateAndLeavesOtherOperationTablesAlone()
    {
        string[] standardTables =
        {
            "player_battle_operation", "player_chapter_sweep_operation", "player_item_use_operation",
            "player_afk_claim_operation",
            "player_equipment_decompose_operation", "player_gem_operation", "player_skill_upgrade_operation",
            "player_trap_operation", "player_character_starup_operation", "player_talent_operation",
            "player_item_recovery_record", "player_sign_in_operation", "player_gacha_record"
        };
        string[] otherTables = { "player_gacha_operation", "player_shop_purchase_operation", "shop_payment_order" };
        string name = "codex_retention_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = new MySqlConnection(builder.ConnectionString);
        await admin.OpenAsync();
        await using var create = new MySqlCommand($"CREATE DATABASE `{name}`", admin);
        await create.ExecuteNonQueryAsync();
        try
        {
            builder.Database = name;
            using var db = new SqlSugarClient(new ConnectionConfig
            {
                ConnectionString = builder.ConnectionString,
                DbType = SqlSugar.DbType.MySql,
                IsAutoCloseConnection = true
            });
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            const string path = "sql/migrations/20261210_001_operation_and_mail_retention.sql";
            while (root != null && !File.Exists(Path.Combine(root.FullName, path))) root = root.Parent;
            string migration = await File.ReadAllTextAsync(Path.Combine(root.FullName, path));
            foreach (string table in standardTables.Concat(otherTables))
            {
                db.Ado.ExecuteCommand($"CREATE TABLE {table} (id int PRIMARY KEY, created_at datetime(6) NOT NULL, " +
                    "expires_at datetime(6) NULL) ENGINE=InnoDB");
                // The old expiration column may have been set using a shorter or longer policy.
                db.Ado.ExecuteCommand($"INSERT INTO {table} VALUES " +
                    "(1,'2026-11-09','2027-01-01'),(2,'2026-11-10','2027-01-01')," +
                    "(3,'2026-11-10 00:00:00.000001','2026-11-17')");
            }
            await using var schema = new MySqlConnection(builder.ConnectionString);
            await schema.OpenAsync();
            await using var migrate = new MySqlCommand(migration, schema);
            await migrate.ExecuteNonQueryAsync();
            await migrate.ExecuteNonQueryAsync();
            Assert.Equal(9, db.Ado.SqlQuery<int>("SELECT COUNT(*) FROM information_schema.STATISTICS " +
                "WHERE TABLE_SCHEMA=DATABASE() AND INDEX_NAME='idx_operation_created_at'").Single());
            var now = new DateTime(2026, 11, 10, 0, 0, 0, DateTimeKind.Utc).AddDays(90);
            Assert.Equal(standardTables.Length * 2, EconomicOperationCleanupService.PurgeStandardOperations(db, now));
            Assert.Equal(0, EconomicOperationCleanupService.PurgeStandardOperations(db, now));
            foreach (string table in standardTables)
                Assert.Equal(3, Assert.Single(db.Ado.SqlQuery<int>($"SELECT id FROM {table}")));
            foreach (string table in otherTables)
                Assert.Equal(3, db.Ado.SqlQuery<int>($"SELECT COUNT(*) FROM {table}").Single());
        }
        finally
        {
            await using var drop = new MySqlCommand($"DROP DATABASE `{name}`", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
