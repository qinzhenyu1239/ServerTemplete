using Framework.Core.Utils;
using Game;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Chapter;
using Game.Core.GM_Item;
using Game.Core.GM_MonsterAtlas;
using Game.Core.GM_RedDot;
using Game.Datas.Messages;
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
        var redDot = GM_RedDotMgr.Instance;
        var previousCatalog = redDot.Catalog;
        var notificationField = typeof(GM_RedDotMgr).GetField("createNotification", BindingFlags.Instance | BindingFlags.NonPublic);
        var previousNotification = (Func<RedDotSnapshot, Framework.Core.Serializer.Message>)notificationField.GetValue(redDot);

        bool playerAttached = false;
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
            string baseMigration = await File.ReadAllTextAsync(Path.Combine(
                FindRoot(), "sql", "migrations", "20261207_002_player_base_exp.sql"));
            await Execute(db, baseMigration);
            await Execute(db, baseMigration);
            string atlasMigration = await File.ReadAllTextAsync(Path.Combine(
                FindRoot(), "sql", "migrations", "20261207_003_player_monster_atlas.sql"));
            await Execute(db, atlasMigration);
            await Execute(db, atlasMigration);
            string migration = await File.ReadAllTextAsync(Path.Combine(
                FindRoot(), "sql", "migrations", "20261119_001_stage_battle.sql"));
            await Execute(db, migration);
            await Execute(db, migration);
            await Execute(db, await File.ReadAllTextAsync(Path.Combine(
                FindRoot(), "sql", "migrations", "20261130_001_shared_battle_and_tower_progress.sql")));
            await Execute(db,
                "INSERT INTO player(id,mainStage) VALUES(910101,1);" +
                "INSERT INTO player_item(player_id,item_id,quantity) VALUES(910101,10027,100),(910101,10004,77);");

            GachaMySqlTestEnvironment.InitializeServerServices(rootBuilder.ConnectionString);
            GM_PlayerEntity online = GachaMySqlTestEnvironment.AddOnlinePlayer(
                910101, new Dictionary<int, long> { [10027] = 100 });
            online.uPlayer.playerInfo = new Player { id = 910101, mainStage = 1 };
            playerAttached = true;
            online.uChapter.isLoaded = true;
            online.uChapter.progress = new Dictionary<int, ChapterProgressSnapshot>();
            ItemUseConfiguration items = ItemModule.BuildUseConfiguration(
                ExcelUtils.GetConfigDatas<Item>(nameof(Item)),
                ExcelUtils.GetConfigDatas<Dropgroup>(nameof(Dropgroup)),
                ExcelUtils.GetConfigDatas<Dropbase>(nameof(Dropbase)));
            GM_ItemMgr.Instance.ConfigureUse(items);
            MonsterAtlasModule.Instance.Init();
            foreach (string file in new[] { "20261023_001_reddot.sql", "20261209_001_playerreddot_instance.sql" })
                await Execute(db, await File.ReadAllTextAsync(Path.Combine(FindRoot(), "sql", "migrations", file)));
            redDot.Configure(new RedDotCatalog(new[]
            {
                new RedDotConfig { id = 4000, name = "atlas", enabled = true },
                new RedDotConfig { id = 4001, name = "new atlas", parentId = 4000, clearType = 1, enabled = true }
            }), snapshot => new ResRedDotChanged { stateVersion = snapshot.StateVersion });
            Assert.Empty(GM_MonsterAtlasMgr.Instance.Get(910101).Entries);
            Game.Core.GM_BaseProgress.GM_BaseProgressMgr.Instance.Init();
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
            var encounters = new[] { new MonsterEncounter(1, 1), new MonsterEncounter(3, 7),
                new MonsterEncounter(2, 8), new MonsterEncounter(52, 1) };
            await Execute(db, "CREATE TRIGGER reject_atlas_dot BEFORE INSERT ON playerreddot FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rollback atlas unlock'");
            Assert.NotEqual((int)Respones.OK,
                GM_ChapterMgr.Instance.Settle(910101, first.BattleId, 2, 6, 10, settleOperation, encounters).Status);
            Assert.Equal(0, await Scalar(db, "SELECT COUNT(*) FROM player_monster_atlas"));
            Assert.Equal(0, await Scalar(db, "SELECT COUNT(*) FROM playerreddot"));
            await Execute(db, "DROP TRIGGER reject_atlas_dot");
            var replays = await Task.WhenAll(
                Task.Run(() => GM_ChapterMgr.Instance.Settle(910101, first.BattleId, 2, 6, 10, settleOperation, encounters)),
                Task.Run(() => GM_ChapterMgr.Instance.Settle(910101, first.BattleId, 2, 6, 10, settleOperation, encounters.Reverse().ToArray())));
            StageSettleResult settled = replays[0];
            long inventoryAfterSettle = await Scalar(db,
                "SELECT COALESCE(SUM(quantity),0) FROM player_item WHERE player_id=910101");
            StageSettleResult duplicateSettle = replays[1];
            StageSettleResult secondOperation = GM_ChapterMgr.Instance.Settle(
                910101, first.BattleId, 2, 6, 10, Guid.NewGuid().ToString("N"));

            Assert.Equal((int)Respones.OK, settled.Status);
            Assert.Equal(new[] { 1, 3 }, settled.NewlyUnlockedAtlasIds);
            Assert.Equal(settled.NewlyUnlockedAtlasIds, duplicateSettle.NewlyUnlockedAtlasIds);
            Assert.Equal(settled.NewlyUnlockedAtlasIds, secondOperation.NewlyUnlockedAtlasIds);
            Assert.Equal((int)Respones.EconomicOperationConflict, GM_ChapterMgr.Instance.Settle(
                910101, first.BattleId, 2, 6, 10, settleOperation, Array.Empty<MonsterEncounter>()).Status);
            var atlas = GM_MonsterAtlasMgr.Instance.Get(910101).Entries;
            Assert.Equal(new[] { 1, 3 }, atlas.Select(entry => entry.AtlasId));
            Assert.All(atlas, entry => Assert.True(entry.UnlockedAtUnix > 0));
            online.uMonsterAtlas = null;
            Assert.Equal(atlas, GM_MonsterAtlasMgr.Instance.Get(910101).Entries);
            Assert.All(atlas, entry => Assert.True(entry.HasNew));
            Assert.Equal(0, await Scalar(db,
                "SELECT COUNT(*) FROM playerreddot WHERE nodeId=4001 AND instanceId=0"));
            Assert.True(Assert.Single(redDot.Initialize(910101).States).IsActive);
            Assert.Equal((int)Respones.InvalidParams, GM_MonsterAtlasMgr.Instance.MarkViewed(910101, 2));
            Assert.Equal((int)Respones.OK, GM_MonsterAtlasMgr.Instance.MarkViewed(910101, 1));
            Assert.True(Assert.Single(redDot.Initialize(910101).States).IsActive);
            Assert.Equal(3, Assert.Single(GM_MonsterAtlasMgr.Instance.Get(910101).Entries.Where(entry => entry.HasNew)).AtlasId);
            Assert.Equal((int)Respones.OK, GM_MonsterAtlasMgr.Instance.MarkViewed(910101, 1));
            await Execute(db, "INSERT INTO playerreddot(playerId,nodeId,instanceId,isActive) VALUES(910101,4001,0,1)");
            Assert.Equal((int)Respones.OK, GM_MonsterAtlasMgr.Instance.MarkViewed(910101, 3));
            Assert.False(Assert.Single(redDot.Initialize(910101).States).IsActive);
            GM_ChapterMgr.Instance.Settle(910101, first.BattleId, 2, 6, 10, settleOperation, encounters);
            Assert.DoesNotContain(GM_MonsterAtlasMgr.Instance.Get(910101).Entries, entry => entry.HasNew);

            // Tower uses the same unlock operation with its own spawn and stage scope.
            var manager = GM_MonsterAtlasMgr.Instance;
            using (var atlasTransaction = DBService.Instance.GetGameInstance())
            {
                atlasTransaction.Ado.BeginTran();
                GM_RedDotMgr.LockPlayer(atlasTransaction, 910101);
                var added = manager.UnlockLocked(atlasTransaction, 910101, 2, 2, 1, 7, 7,
                    new[] { new MonsterEncounter(2, 1) }, DateTime.UtcNow);
                Assert.Equal(new[] { 2 }, added);
                atlasTransaction.Ado.CommitTran();
                GM_MonsterAtlasMgr.InvalidateCommitted(910101, added);
            }
            Assert.Equal(2, Assert.Single(manager.Get(910101).Entries.Where(entry => entry.HasNew)).AtlasId);
            Assert.True(Assert.Single(redDot.Initialize(910101).States).IsActive);
            Assert.Equal((int)Respones.OK, manager.MarkViewed(910101, 2));
            Assert.False(Assert.Single(redDot.Initialize(910101).States).IsActive);

            // Records from before the red-dot rollout have no corresponding instance.
            await Execute(db, "INSERT INTO player_monster_atlas(player_id,atlas_id,unlocked_at) VALUES(910101,99,UTC_TIMESTAMP(6))");
            online.uMonsterAtlas = null;
            Assert.False(Assert.Single(manager.Get(910101).Entries.Where(entry => entry.AtlasId == 99)).HasNew);
            long awardedExp = settled.Rewards.GetValueOrDefault(10004);
            Assert.True(awardedExp > 0);
            var baseProgress = Game.Core.GM_BaseProgress.GM_BaseProgressMgr.Instance.Calculate(1, 0, awardedExp);
            Assert.Equal(baseProgress.Level, await Scalar(db, "SELECT baseLevel FROM player WHERE id=910101"));
            Assert.Equal(baseProgress.Exp, await Scalar(db, "SELECT base_exp FROM player WHERE id=910101"));
            Assert.Equal(baseProgress.Level, online.uPlayer.playerInfo.baseLevel);
            Assert.Equal(baseProgress.Exp, online.uPlayer.playerInfo.base_exp);
            Assert.Equal(77, await Scalar(db, "SELECT quantity FROM player_item WHERE player_id=910101 AND item_id=10004"));
            Assert.False(settled.InventoryChanges.ContainsKey(10004));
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

            await Task.WhenAll(Task.Run(() => GrantBaseExperience(40, true)), Task.Run(() => GrantBaseExperience(70, true)));
            GrantBaseExperience(1000, false);
            var finalProgress = Game.Core.GM_BaseProgress.GM_BaseProgressMgr.Instance.Calculate(1, 0, awardedExp + 110);
            Assert.Equal(finalProgress.Level, await Scalar(db, "SELECT baseLevel FROM player WHERE id=910101"));
            Assert.Equal(finalProgress.Exp, await Scalar(db, "SELECT base_exp FROM player WHERE id=910101"));
            Assert.Equal(77, await Scalar(db,
                "SELECT quantity FROM player_item WHERE player_id=910101 AND item_id=10004"));
        }
        finally
        {
            if (playerAttached) GM_EntityMgr.Instance.RemovePlayer(910101);
            redDot.Configure(previousCatalog, previousNotification);
            connectionField.SetValue(DBService.Instance, previousConnection);
            GM_ItemMgr.Instance.ConfigureUse(previousItems);
            chapterField.SetValue(GM_ChapterMgr.Instance, previousChapter);
            await Execute(admin, $"DROP DATABASE IF EXISTS `{database}`");
        }
    }

    private static void GrantBaseExperience(long amount, bool commit)
    {
        using var db = DBService.Instance.GetGameInstance();
        db.Ado.BeginTran();
        GM_ItemMgr.Instance.GrantRewardsLocked(db, 910101, new Dictionary<int, long> { [10004] = amount });
        if (commit) db.Ado.CommitTran();
        else db.Ado.RollbackTran();
    }

    private static string FindRoot()
    {
        DirectoryInfo directory = new(AppContext.BaseDirectory);
        while (directory != null && !Directory.Exists(Path.Combine(directory.FullName, "sql", "migrations")))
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
