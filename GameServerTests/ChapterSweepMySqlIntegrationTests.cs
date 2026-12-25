using Framework.Core.Utils;
using Game;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Chapter;
using Game.Core.GM_Item;
using Game.Datas.DBEntities;
using Game.Datas.Excels;
using Game.Datas.GMEntities;
using Game.Entries.Modules;
using GameServerTests.Gacha;
using MySqlConnector;
using System.Reflection;

namespace GameServerTests;

public sealed class ChapterSweepMySqlIntegrationTests
{
    [DatabaseFact]
    [Trait("Category", "Database")]
    public async System.Threading.Tasks.Task Sweep_IsAtomicIdempotentAndRequiresClearAndTicket()
    {
        string database = "codex_sweep_" + Guid.NewGuid().ToString("N");
        var rootBuilder = new MySqlConnectionStringBuilder(
            GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = new MySqlConnection(rootBuilder.ConnectionString);
        await admin.OpenAsync();
        await Execute(admin, $"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        rootBuilder.Database = database;

        FieldInfo connectionField = typeof(DBService).GetField(
            "connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic);
        object previousConnection = connectionField.GetValue(DBService.Instance);
        PropertyInfo itemField = typeof(GM_ItemMgr).GetProperty(
            "useConfiguration", BindingFlags.Instance | BindingFlags.NonPublic);
        var previousItems = (ItemUseConfiguration)itemField.GetValue(GM_ItemMgr.Instance);
        PropertyInfo chapterField = typeof(GM_ChapterMgr).GetProperty(
            "configuration", BindingFlags.Instance | BindingFlags.NonPublic);
        var previousChapter = (ChapterConfiguration)chapterField.GetValue(GM_ChapterMgr.Instance);

        bool playerAttached = false;
        try
        {
            await using var db = new MySqlConnection(rootBuilder.ConnectionString);
            await db.OpenAsync();
            await Execute(db,
                "CREATE TABLE player(id BIGINT PRIMARY KEY,accountId BIGINT NOT NULL DEFAULT 0,name VARCHAR(64) NULL," +
                "avatarId INT NOT NULL DEFAULT 0,createTime BIGINT NOT NULL DEFAULT 0,status INT NOT NULL DEFAULT 0," +
                "baseLevel INT NOT NULL DEFAULT 1,base_exp BIGINT NOT NULL DEFAULT 0,mainStage INT NOT NULL DEFAULT 1,resonanceLevel INT NOT NULL DEFAULT 0);" +
                "CREATE TABLE player_item(id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,player_id BIGINT NOT NULL,item_id INT NOT NULL," +
                "quantity BIGINT NOT NULL DEFAULT 0,is_on_use BIT NOT NULL DEFAULT 0,aggregate_item_id INT GENERATED ALWAYS AS (item_id) STORED,UNIQUE KEY uk_player_item(player_id,aggregate_item_id));");
            string root = FindRoot();
            await Execute(db, await File.ReadAllTextAsync(Path.Combine(
                root, "sql", "migrations", "20261119_001_stage_battle.sql")));
            await Execute(db, await File.ReadAllTextAsync(Path.Combine(
                root, "sql", "migrations", "20261130_001_shared_battle_and_tower_progress.sql")));
            string sweepMigration = await File.ReadAllTextAsync(Path.Combine(
                root, "sql", "migrations", "20261120_001_chapter_sweep.sql"));
            await Execute(db, sweepMigration);
            await Execute(db, sweepMigration);
            await Execute(db, await File.ReadAllTextAsync(Path.Combine(root,
                "sql/migrations/20261215_002_item_consumption_snapshots.sql")));
            await Execute(db,
                "INSERT INTO player(id,mainStage) VALUES(920101,2);" +
                "INSERT INTO player_item(player_id,item_id,quantity) VALUES(920101,10093,2),(920101,10004,77);" +
                "INSERT INTO player_chapter_progress(player_id,stage_id,highest_wave,cleared_at,updated_at) " +
                "VALUES(920101,1,20,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6));");

            GachaMySqlTestEnvironment.InitializeServerServices(rootBuilder.ConnectionString);
            GM_PlayerEntity online = GachaMySqlTestEnvironment.AddOnlinePlayer(
                920101, new Dictionary<int, long> { [10093] = 2 });
            online.uPlayer.playerInfo = new Player { id = 920101, mainStage = 2 };
            playerAttached = true;
            ItemUseConfiguration items = ItemModule.BuildUseConfiguration(
                ExcelUtils.GetConfigDatas<Item>(nameof(Item)),
                ExcelUtils.GetConfigDatas<Dropgroup>(nameof(Dropgroup)),
                ExcelUtils.GetConfigDatas<Dropbase>(nameof(Dropbase)));
            GM_ItemMgr.Instance.ConfigureUse(items);
            Game.Core.GM_BaseProgress.GM_BaseProgressMgr.Instance.Init();
            GM_ChapterMgr.Instance.Configure(ChapterConfiguration.Build(
                ExcelUtils.GetConfigDatas<ChapterOverall>(nameof(ChapterOverall)),
                ExcelUtils.GetConfigDatas<Stagedrop>(nameof(Stagedrop)),
                ExcelUtils.GetConfigDatas<Sweepdrop>(nameof(Sweepdrop)),
                items.AllDrops.ContainsKey));

            // A positive cache entry only signals existence. Neither single nor
            // batch grants may use a stale cached quantity as the starting balance.
            online.uItem.quantities[10093] = 999;
            online.uItem.quantities[10004] = 888;
            using (var tx = DBService.Instance.GetGameInstance())
            {
                tx.Ado.BeginTran();
                tx.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=920101 FOR UPDATE");
                var locked = GM_ItemMgr.Instance.LockRewardQuantities(tx, 920101, new[] { 10093, 10004 });
                Assert.Equal(2, locked[10093]);
                Assert.Equal(77, locked[10004]);
                Assert.Equal(2, GM_ItemMgr.Instance.LockRewardQuantities(tx, 920101, new[] { 10093 })[10093]);
                tx.Ado.RollbackTran();
            }
            online.uItem.quantities.Remove(10004);
            var missingId = Guid.NewGuid().ToString("N");
            Assert.Equal((int)Respones.PlayerIsNotExist, GM_ChapterMgr.Instance.Sweep(920102, 1, missingId).Status);
            // Replaying a failed operation must not re-evaluate a player created later.
            await Execute(db, "INSERT INTO player(id,mainStage) VALUES(920102,2)");
            Assert.Equal((int)Respones.PlayerIsNotExist, GM_ChapterMgr.Instance.Sweep(920102, 1, missingId).Status);
            Assert.Equal((int)Respones.ChapterSweepNotCleared,
                GM_ChapterMgr.Instance.Sweep(920102, 1, Guid.NewGuid().ToString("N")).Status);
            string operationId = Guid.NewGuid().ToString("N");
            ChapterSweepResult first = GM_ChapterMgr.Instance.Sweep(920101, 1, operationId);
            ChapterSweepResult replay = GM_ChapterMgr.Instance.Sweep(920101, 1, operationId);
            ChapterSweepResult conflict = GM_ChapterMgr.Instance.Sweep(920101, 2, operationId);

            Assert.Equal((int)Respones.OK, first.Status);
            long awardedExp = first.Rewards.GetValueOrDefault(10004);
            Assert.True(awardedExp > 0);
            var baseProgress = Game.Core.GM_BaseProgress.GM_BaseProgressMgr.Instance.Calculate(1, 0, awardedExp);
            Assert.Equal(baseProgress.Level, await Scalar(db, "SELECT baseLevel FROM player WHERE id=920101"));
            Assert.Equal(baseProgress.Exp, await Scalar(db, "SELECT base_exp FROM player WHERE id=920101"));
            Assert.Equal(baseProgress.Level, online.uPlayer.playerInfo.baseLevel);
            Assert.Equal(baseProgress.Exp, online.uPlayer.playerInfo.base_exp);
            Assert.Equal(77, await Scalar(db, "SELECT quantity FROM player_item WHERE player_id=920101 AND item_id=10004"));
            Assert.False(first.InventoryChanges.ContainsKey(10004));
            // A mixed XP drop must persist every ordinary balance exactly once, even on replay.
            Assert.True(first.InventoryChanges.Keys.Count(id => id != 10093) >= 2);
            foreach (var (id, balance) in first.InventoryChanges)
                Assert.Equal(balance, await Scalar(db,
                    $"SELECT quantity FROM player_item WHERE player_id=920101 AND aggregate_item_id={id}"));
            Assert.Equal(first.Rewards, replay.Rewards);
            Assert.Equal(1, first.RemainingTickets);
            Assert.Equal(1, await Scalar(db,
                "SELECT quantity FROM player_item WHERE player_id=920101 AND item_id=10093"));
            Assert.Equal(1, await Scalar(db,
                "SELECT COUNT(*) FROM player_chapter_sweep_operation WHERE player_id=920101"));
            Assert.Equal(1, await Scalar(db, "SELECT COUNT(*) FROM player_chapter_sweep_operation WHERE " +
                "JSON_EXTRACT(item_changes_json,'$[0].ItemId')=10093 AND JSON_EXTRACT(item_changes_json,'$[0].Delta')=-1 " +
                "AND JSON_EXTRACT(item_changes_json,'$[0].BeforeQuantity')=2 AND JSON_EXTRACT(item_changes_json,'$[0].AfterQuantity')=1"));
            Assert.Equal((int)Respones.EconomicOperationConflict, conflict.Status);
            Assert.Equal(1, online.uItem.quantities[10093]);

            await Execute(db,
                "UPDATE player_item SET quantity=0 WHERE player_id=920101 AND item_id=10093");
            ChapterSweepResult noTicket = GM_ChapterMgr.Instance.Sweep(
                920101, 1, Guid.NewGuid().ToString("N"));
            ChapterSweepResult notCleared = GM_ChapterMgr.Instance.Sweep(
                920101, 2, Guid.NewGuid().ToString("N"));
            Assert.Equal((int)Respones.ChapterSweepTicketNotEnough, noTicket.Status);
            Assert.Equal((int)Respones.ChapterSweepNotCleared, notCleared.Status);
            Assert.Equal(1, await Scalar(db, "SELECT COUNT(item_changes_json) FROM player_chapter_sweep_operation"));
            await Execute(db, await File.ReadAllTextAsync(Path.Combine(root,
                "sql/migrations/20261216_002_item_recovery_record.sql")));
            await Execute(db, "ALTER TABLE player_item ADD COLUMN stamina_settled_at DATETIME(6) NULL");
            GM_ItemMgr.Instance.ConfigureStamina(new[] { new StaminaRecoveryConfiguration
            {
                ItemId = 10093, NaturalCap = 3, InventoryLimit = 9999, DailyResetTime = TimeSpan.FromHours(4)
            } });
            var sweepId = Guid.NewGuid().ToString("N");
            Assert.Equal(2, GM_ChapterMgr.Instance.Sweep(920101, 1, sweepId).RemainingTickets);
            Assert.Equal(2, GM_ChapterMgr.Instance.Sweep(920101, 1, sweepId).RemainingTickets);
            Assert.Equal(1, await Scalar(db, "SELECT COUNT(*) FROM player_item_recovery_record WHERE " +
                "recovery_type=2 AND JSON_EXTRACT(item_changes_json,'$[0].Delta')=3"));
        }
        finally
        {
            if (playerAttached) GM_EntityMgr.Instance.RemovePlayer(920101);
            connectionField.SetValue(DBService.Instance, previousConnection);
            GM_ItemMgr.Instance.ConfigureUse(previousItems);
            GM_ItemMgr.Instance.ConfigureStamina(null);
            chapterField.SetValue(GM_ChapterMgr.Instance, previousChapter);
            await Execute(admin, $"DROP DATABASE IF EXISTS `{database}`");
        }
    }

    private static string FindRoot()
    {
        DirectoryInfo directory = new(AppContext.BaseDirectory);
        while (directory != null &&
            !Directory.Exists(Path.Combine(directory.FullName, "sql", "migrations")))
            directory = directory.Parent;
        return directory?.FullName ??
            throw new DirectoryNotFoundException("Server root not found.");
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
