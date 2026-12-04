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
using System.Configuration;
using System.Reflection;

namespace GameServerTests;

public sealed class ChapterBattleMySqlIntegrationTests
{
    [DatabaseFact]
    [Trait("Category", "Database")]
    public async System.Threading.Tasks.Task StartAndSettle_AreAtomicAndIdempotent()
    {
        string database = "codex_chapter_" + Guid.NewGuid().ToString("N");
        var rootBuilder = new MySqlConnectionStringBuilder(
            GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = new MySqlConnection(rootBuilder.ConnectionString);
        await admin.OpenAsync();
        await Execute(admin, $"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        rootBuilder.Database = database;

        FieldInfo connectionField = typeof(DBService).GetField(
            "connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic);
        object previousConnection = connectionField.GetValue(DBService.Instance);
        FieldInfo itemField = typeof(GM_ItemMgr).GetField(
            "useConfiguration", BindingFlags.Instance | BindingFlags.NonPublic);
        var previousItems = (ItemUseConfiguration)itemField.GetValue(GM_ItemMgr.Instance);
        FieldInfo chapterField = typeof(GM_ChapterMgr).GetField(
            "configuration", BindingFlags.Instance | BindingFlags.NonPublic);
        var previousChapter = (ChapterConfiguration)chapterField.GetValue(GM_ChapterMgr.Instance);

        try
        {
            await using var db = new MySqlConnection(rootBuilder.ConnectionString);
            await db.OpenAsync();
            await Execute(db,
                "CREATE TABLE player(id BIGINT PRIMARY KEY,accountId BIGINT NOT NULL DEFAULT 0,name VARCHAR(64) NULL," +
                "avatarId INT NOT NULL DEFAULT 0,createTime BIGINT NOT NULL DEFAULT 0,status INT NOT NULL DEFAULT 0," +
                "baseLevel INT NOT NULL DEFAULT 1,mainStage INT NOT NULL DEFAULT 1,resonanceLevel INT NOT NULL DEFAULT 0);" +
                "CREATE TABLE player_item(id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY,player_id BIGINT NOT NULL,item_id INT NOT NULL," +
                "quantity BIGINT NOT NULL DEFAULT 0,is_on_use BIT NOT NULL DEFAULT 0,UNIQUE KEY uk_player_item(player_id,item_id));");
            string migration = await File.ReadAllTextAsync(Path.Combine(
                FindRoot(), "sql", "migrations", "20261119_001_stage_battle.sql"));
            await Execute(db, migration);
            await Execute(db, migration);
            await Execute(db, await File.ReadAllTextAsync(Path.Combine(
                FindRoot(), "sql", "migrations", "20261130_001_shared_battle_and_tower_progress.sql")));
            await Execute(db,
                "INSERT INTO player(id,mainStage) VALUES(910101,1);" +
                "INSERT INTO player_item(player_id,item_id,quantity) VALUES(910101,10027,100);");

            GachaMySqlTestEnvironment.InitializeServerServices(rootBuilder.ConnectionString);
            GM_PlayerEntity online = GachaMySqlTestEnvironment.AddOnlinePlayer(
                910101, new Dictionary<int, long> { [10027] = 100 });
            online.uPlayer.playerInfo = new Player { id = 910101, mainStage = 1 };
            online.uChapter.isLoaded = true;
            online.uChapter.progress = new Dictionary<int, ChapterProgressSnapshot>();
            ItemUseConfiguration items = ItemModule.BuildUseConfiguration(
                ExcelUtils.GetConfigDatas<Item>(nameof(Item)),
                ExcelUtils.GetConfigDatas<Dropgroup>(nameof(Dropgroup)),
                ExcelUtils.GetConfigDatas<Dropbase>(nameof(Dropbase)));
            GM_ItemMgr.Instance.ConfigureUse(items);
            GM_ChapterMgr.Instance.Configure(ChapterConfiguration.Build(
                ExcelUtils.GetConfigDatas<ChapterOverall>(nameof(ChapterOverall)),
                ExcelUtils.GetConfigDatas<Stagedrop>(nameof(Stagedrop)),
                items.AllDrops.ContainsKey));

            string startOperation = Guid.NewGuid().ToString("N");
            StageStartResult first = GM_ChapterMgr.Instance.Start(910101, 1, startOperation);
            StageStartResult duplicateStart = GM_ChapterMgr.Instance.Start(910101, 1, startOperation);
            Assert.Equal((int)Respones.OK, first.Status);
            Assert.Equal(first.BattleId, duplicateStart.BattleId);
            Assert.Equal(90, await Scalar(db,
                "SELECT quantity FROM player_item WHERE player_id=910101 AND item_id=10027"));
            Assert.Equal(1, await Scalar(db,
                "SELECT COUNT(*) FROM player_battle WHERE player_id=910101 AND battle_type=1"));

            await Execute(db,
                $"UPDATE player_battle SET started_at=UTC_TIMESTAMP(6)-INTERVAL 10 SECOND WHERE battle_id={first.BattleId}");
            string settleOperation = Guid.NewGuid().ToString("N");
            StageSettleResult settled = GM_ChapterMgr.Instance.Settle(
                910101, first.BattleId, 2, 6, 10, settleOperation);
            long inventoryAfterSettle = await Scalar(db,
                "SELECT COALESCE(SUM(quantity),0) FROM player_item WHERE player_id=910101");
            StageSettleResult duplicateSettle = GM_ChapterMgr.Instance.Settle(
                910101, first.BattleId, 2, 6, 10, settleOperation);
            StageSettleResult secondOperation = GM_ChapterMgr.Instance.Settle(
                910101, first.BattleId, 2, 6, 10, Guid.NewGuid().ToString("N"));

            Assert.Equal((int)Respones.OK, settled.Status);
            Assert.Equal(settled.Rewards, duplicateSettle.Rewards);
            Assert.Equal(settled.Rewards, secondOperation.Rewards);
            Assert.Equal(inventoryAfterSettle, await Scalar(db,
                "SELECT COALESCE(SUM(quantity),0) FROM player_item WHERE player_id=910101"));
            Assert.Equal(1, await Scalar(db,
                "SELECT COUNT(*) FROM player_chapter_progress WHERE player_id=910101 AND stage_id=1 AND highest_wave=6 AND cleared_at IS NULL"));
            Assert.Equal(1, await Scalar(db,
                $"SELECT COUNT(*) FROM player_battle WHERE battle_id={first.BattleId} AND battle_type=1 AND status=1"));
            Assert.Equal(6, online.uChapter.progress[1].HighestWave);
            Assert.Equal(1, online.uPlayer.playerInfo.mainStage);
            ChapterSnapshotResult cached = GM_ChapterMgr.Instance.GetSnapshot(910101);
            Assert.Equal(6, Assert.Single(cached.Progress).HighestWave);

            StageStartResult zeroWaveBattle = GM_ChapterMgr.Instance.Start(
                910101, 1, Guid.NewGuid().ToString("N"));
            Assert.Equal((int)Respones.OK, zeroWaveBattle.Status);
            await Execute(db,
                $"UPDATE player_battle SET started_at=UTC_TIMESTAMP(6)-INTERVAL 10 SECOND WHERE battle_id={zeroWaveBattle.BattleId}");

            StageSettleResult zeroWaveSettlement = GM_ChapterMgr.Instance.Settle(
                910101, zeroWaveBattle.BattleId, 2, 0, 10, Guid.NewGuid().ToString("N"));

            Assert.Equal((int)Respones.OK, zeroWaveSettlement.Status);
            Assert.Empty(zeroWaveSettlement.Rewards);
            Assert.Empty(zeroWaveSettlement.InventoryChanges);
            Assert.Equal(1, await Scalar(db,
                $"SELECT COUNT(*) FROM player_battle WHERE battle_id={zeroWaveBattle.BattleId} AND battle_type=1 AND status=1 AND highest_wave=0"));
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(910101);
            connectionField.SetValue(DBService.Instance, previousConnection);
            GM_ItemMgr.Instance.ConfigureUse(previousItems);
            chapterField.SetValue(GM_ChapterMgr.Instance, previousChapter);
            await Execute(admin, $"DROP DATABASE IF EXISTS `{database}`");
        }
    }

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
