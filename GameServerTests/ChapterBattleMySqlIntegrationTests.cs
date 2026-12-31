using Framework.Core.Utils;
using Game;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Chapter;
using Game.Core.GM_Config;
using Game.Core.GM_ElementalReaction;
using Game.Core.GM_Item;
using Game.Core.GM_MonsterAtlas;
using Game.Core.GM_Tower;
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
        var config = new ConfigSnapshot(0, shared: SharedPackage.FromDisk());
        config.LoadShared<ElementalReaction>(new ConfigSnapshot(0));
        using var configScope = GM_ConfigMgr.Instance.Use(config);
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
                "quantity BIGINT NOT NULL DEFAULT 0,is_on_use BIT NOT NULL DEFAULT 0,aggregate_item_id INT GENERATED ALWAYS AS (item_id) STORED,UNIQUE KEY uk_player_item(player_id,aggregate_item_id));");
            string baseMigration = await File.ReadAllTextAsync(Path.Combine(
                FindRoot(), "sql", "migrations", "20261207_002_player_base_exp.sql"));
            await Execute(db, baseMigration);
            await Execute(db, baseMigration);
            string atlasMigration = await File.ReadAllTextAsync(Path.Combine(
                FindRoot(), "sql", "migrations", "20261207_003_player_monster_atlas.sql"));
            await Execute(db, atlasMigration);
            await Execute(db, atlasMigration);
            string reactionMigration = await File.ReadAllTextAsync(Path.Combine(
                FindRoot(), "sql", "migrations", "20261231_005_player_elemental_reaction.sql"));
            await Execute(db, reactionMigration);
            await Execute(db, reactionMigration);
            string migration = await File.ReadAllTextAsync(Path.Combine(
                FindRoot(), "sql", "migrations", "20261119_001_stage_battle.sql"));
            await Execute(db, migration);
            await Execute(db, migration);
            await Execute(db, await File.ReadAllTextAsync(Path.Combine(
                FindRoot(), "sql", "migrations", "20261130_001_shared_battle_and_tower_progress.sql")));
            await Execute(db, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/20261216_001_business_item_snapshots.sql")));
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
            await Execute(db, await File.ReadAllTextAsync(Path.Combine(FindRoot(), "sql", "migrations", "20261211_001_business_red_dot_state.sql")));
            Assert.Empty(GM_MonsterAtlasMgr.Instance.Get(910101).Entries);
            Assert.Empty(GM_ElementalReactionMgr.Instance.Get(910101).UnlockedReactionIds);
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
            Assert.Equal(1, await Scalar(db, "SELECT COUNT(*) FROM player_battle WHERE " +
                "JSON_EXTRACT(item_changes_json,'$[0].ItemId')=10027 AND JSON_EXTRACT(item_changes_json,'$[0].Delta')=-10 " +
                "AND JSON_EXTRACT(item_changes_json,'$[0].BeforeQuantity')=100 AND JSON_EXTRACT(item_changes_json,'$[0].AfterQuantity')=90"));
            Assert.Equal(90, await Scalar(db,
                "SELECT quantity FROM player_item WHERE player_id=910101 AND item_id=10027"));
            Assert.Equal(1, await Scalar(db,
                "SELECT COUNT(*) FROM player_battle WHERE player_id=910101 AND battle_type=1"));

            await Execute(db,
                $"UPDATE player_battle SET started_at=UTC_TIMESTAMP(6)-INTERVAL 10 SECOND WHERE battle_id={first.BattleId}");
            string settleOperation = Guid.NewGuid().ToString("N");
            var encounters = new[] { new MonsterEncounter(1, 1), new MonsterEncounter(2, 7),
                new MonsterEncounter(3, 8), new MonsterEncounter(52, 1) };
            var replays = await Task.WhenAll(
                Task.Run(() => GM_ChapterMgr.Instance.Settle(910101, first.BattleId, 2, 6, 10, settleOperation,
                    encounters, triggeredReactionIds: [2, 1, 2, 0, -1, 999999])),
                Task.Run(() => GM_ChapterMgr.Instance.Settle(910101, first.BattleId, 2, 6, 10, settleOperation,
                    encounters.Reverse().ToArray(), triggeredReactionIds: [999999, -1, 0, 1, 2])));
            StageSettleResult settled = replays[0];
            long inventoryAfterSettle = await Scalar(db,
                "SELECT COALESCE(SUM(quantity),0) FROM player_item WHERE player_id=910101");
            StageSettleResult duplicateSettle = replays[1];
            var liveProgress = online.uChapter.progress[1];
            StageSettleResult secondOperation = GM_ChapterMgr.Instance.Settle(
                910101, first.BattleId, 2, 6, 10, Guid.NewGuid().ToString("N"));
            Assert.Same(liveProgress, online.uChapter.progress[1]);

            Assert.Equal((int)Respones.OK, settled.Status);
            Assert.Equal(1, await Scalar(db,
                "SELECT COUNT(*) FROM player_battle b JOIN player_battle_operation o " +
                "ON b.battle_id=o.battle_id AND b.player_id=o.player_id " +
                $"WHERE b.battle_id={first.BattleId} AND o.operation_id='{settleOperation}' " +
                "AND b.status=1 AND o.result_status=1 AND BINARY b.reward_json=BINARY o.response_json"));
            Assert.Equal(new[] { 1, 2 }, settled.NewlyUnlockedAtlasIds);
            Assert.Equal(settled.NewlyUnlockedAtlasIds, duplicateSettle.NewlyUnlockedAtlasIds);
            Assert.Equal(settled.NewlyUnlockedAtlasIds, secondOperation.NewlyUnlockedAtlasIds);
            Assert.Equal(new[] { 1, 2 }, settled.NewlyUnlockedReactionIds);
            Assert.Equal(settled.NewlyUnlockedReactionIds, duplicateSettle.NewlyUnlockedReactionIds);
            Assert.Equal(settled.NewlyUnlockedReactionIds, secondOperation.NewlyUnlockedReactionIds);
            Assert.Equal(new[] { 1, 2 }, online.uElementalReactionIds);
            Assert.Same(online.uElementalReactionIds, GM_ElementalReactionMgr.Instance.Get(910101).UnlockedReactionIds);
            Assert.Equal(2, await Scalar(db, "SELECT COUNT(*) FROM player_elemental_reaction WHERE player_id=910101"));
            Assert.Equal((int)Respones.EconomicOperationConflict, GM_ChapterMgr.Instance.Settle(
                910101, first.BattleId, 2, 6, 10, settleOperation, encounters, triggeredReactionIds: [1, 5]).Status);
            Assert.Equal((int)Respones.EconomicOperationConflict, GM_ChapterMgr.Instance.Settle(
                910101, first.BattleId, 2, 6, 10, settleOperation, Array.Empty<MonsterEncounter>(),
                triggeredReactionIds: [999999, -1, 0, 1, 2]).Status);
            Assert.NotNull(online.uMonsterAtlas);
            var atlas = GM_MonsterAtlasMgr.Instance.Get(910101).Entries;
            Assert.Same(online.uMonsterAtlas, atlas);
            Assert.Equal(new[] { 1, 2 }, atlas.Select(entry => entry.AtlasId));
            Assert.All(atlas, entry => Assert.True(entry.UnlockedAtUnix > 0));
            online.uMonsterAtlas = null;
            Assert.Equal(atlas, GM_MonsterAtlasMgr.Instance.Get(910101).Entries);
            Assert.All(atlas, entry => Assert.True(entry.HasNew));
            Assert.Equal(0, await Scalar(db,
                "SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='playerreddot'"));
            Assert.Equal((int)Respones.InvalidParams, GM_MonsterAtlasMgr.Instance.MarkViewed(910101, 3));
            // Known unlocks must not access SQL, even with a new operation ID.
            Assert.Empty(GM_MonsterAtlasMgr.Instance.UnlockLocked(null, 910101, 1, 1, 2, 6, 20, encounters, DateTime.UtcNow));
            var beforeViewed = online.uMonsterAtlas;
            Assert.Equal((int)Respones.InvalidParams, GM_MonsterAtlasMgr.Instance.MarkViewedBatch(910101, new[] { 1, 3 }));
            Assert.Equal(0, await Scalar(db, "SELECT SUM(seen_version) FROM player_monster_atlas WHERE player_id=910101"));
            Assert.Same(beforeViewed, online.uMonsterAtlas);
            Assert.Equal((int)Respones.OK, GM_MonsterAtlasMgr.Instance.MarkViewed(910101, 1));
            Assert.NotNull(online.uMonsterAtlas);
            Assert.True(beforeViewed.Single(entry => entry.AtlasId == 1).HasNew);
            Assert.False(online.uMonsterAtlas.Single(entry => entry.AtlasId == 1).HasNew);
            var afterViewed = online.uMonsterAtlas;
            Assert.Equal(2, Assert.Single(GM_MonsterAtlasMgr.Instance.Get(910101).Entries.Where(entry => entry.HasNew)).AtlasId);
            Assert.Equal((int)Respones.OK, GM_MonsterAtlasMgr.Instance.MarkViewed(910101, 1));
            Assert.Same(afterViewed, online.uMonsterAtlas);
            Assert.Equal((int)Respones.OK, GM_MonsterAtlasMgr.Instance.MarkViewed(910101, 2));
            GM_ChapterMgr.Instance.Settle(910101, first.BattleId, 2, 6, 10, settleOperation, encounters);
            Assert.DoesNotContain(GM_MonsterAtlasMgr.Instance.Get(910101).Entries, entry => entry.HasNew);

            // One batch can contain duplicates and a new entry. Only new IDs may be reported.
            await Execute(db, "DELETE FROM player_monster_atlas WHERE player_id=910101 AND atlas_id=2");
            online.uMonsterAtlas = null;
            var existing = GM_MonsterAtlasMgr.Instance.Get(910101).Entries;
            using (var tx = DBService.Instance.GetGameInstance())
            {
                tx.Ado.BeginTran();
                tx.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=910101 FOR UPDATE");
                var timestamp = DateTime.UtcNow;
                var added = GM_MonsterAtlasMgr.Instance.UnlockLocked(tx, 910101, 1, 1, 2, 6, 20, encounters, timestamp);
                Assert.Equal(new[] { 2 }, added);
                tx.Ado.CommitTran();
                GM_MonsterAtlasMgr.SyncCommittedUnlocks(910101, added, timestamp);
            }
            Assert.Single(existing);
            Assert.False(online.uMonsterAtlas[0].HasNew);
            Assert.True(online.uMonsterAtlas[1].HasNew);
            var snapshot = online.uMonsterAtlas;
            Assert.Equal((int)Respones.OK, GM_MonsterAtlasMgr.Instance.MarkViewedBatch(910101, new[] { 2, 1, 2 }));
            Assert.True(snapshot[1].HasNew);
            Assert.All(online.uMonsterAtlas, e => Assert.False(e.HasNew));
            Assert.Equal(2, await Scalar(db, "SELECT SUM(seen_version) FROM player_monster_atlas WHERE player_id=910101"));
            Assert.Equal((int)Respones.OK, GM_MonsterAtlasMgr.Instance.MarkViewed(910101, 2));

            // Tower uses the same unlock operation with its own spawn and stage scope.
            var manager = GM_MonsterAtlasMgr.Instance;
            using (var atlasTransaction = DBService.Instance.GetGameInstance())
            {
                atlasTransaction.Ado.BeginTran();
                atlasTransaction.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@playerId FOR UPDATE", new { playerId = 910101 });
                var added = manager.UnlockLocked(atlasTransaction, 910101, 2, 3, 1, 7, 7,
                    new[] { new MonsterEncounter(3, 1) }, DateTime.UtcNow);
                Assert.Equal(new[] { 3 }, added);
                atlasTransaction.Ado.CommitTran();
                GM_MonsterAtlasMgr.InvalidateCommitted(910101, added);
            }
            Assert.Equal(3, Assert.Single(manager.Get(910101).Entries.Where(entry => entry.HasNew)).AtlasId);
            Assert.Equal((int)Respones.OK, manager.MarkViewed(910101, 3));

            // Records from before the red-dot rollout have no corresponding instance.
            await Execute(db, "INSERT INTO player_monster_atlas(player_id,atlas_id,unlocked_at,seen_version) VALUES(910101,99,UTC_TIMESTAMP(6),1)");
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
            Assert.Same(cached, GM_ChapterMgr.Instance.GetSnapshot(910101));

            StageStartResult zeroWaveBattle = GM_ChapterMgr.Instance.Start(
                910101, 1, Guid.NewGuid().ToString("N"));
            Assert.Equal((int)Respones.OK, zeroWaveBattle.Status);
            await Execute(db,
                $"UPDATE player_battle SET started_at=UTC_TIMESTAMP(6)-INTERVAL 10 SECOND WHERE battle_id={zeroWaveBattle.BattleId}");

            StageSettleResult zeroWaveSettlement = GM_ChapterMgr.Instance.Settle(
                910101, zeroWaveBattle.BattleId, 2, 0, 10, Guid.NewGuid().ToString("N"));

            Assert.Equal((int)Respones.OK, zeroWaveSettlement.Status);
            Assert.NotSame(cached, GM_ChapterMgr.Instance.GetSnapshot(910101));
            Assert.Empty(zeroWaveSettlement.Rewards);
            Assert.Empty(zeroWaveSettlement.InventoryChanges);
            Assert.Empty(zeroWaveSettlement.NewlyUnlockedReactionIds);
            string legacyHash = MonsterAtlasSettlement.Hash("stage-settle", zeroWaveBattle.BattleId, 2, 0, 10, null);
            Assert.Equal(1, await Scalar(db, "SELECT COUNT(*) FROM player_battle_operation " +
                $"WHERE operation_id='{zeroWaveSettlement.OperationId}' AND request_hash='{legacyHash}'"));
            Assert.Equal(1, await Scalar(db,
                $"SELECT COUNT(*) FROM player_battle WHERE battle_id={zeroWaveBattle.BattleId} AND battle_type=1 AND status=1 AND highest_wave=0"));

            await Task.WhenAll(Task.Run(() => GrantBaseExperience(40, true)), Task.Run(() => GrantBaseExperience(70, true)));
            GrantBaseExperience(1000, false);
            var finalProgress = Game.Core.GM_BaseProgress.GM_BaseProgressMgr.Instance.Calculate(1, 0, awardedExp + 110);
            Assert.Equal(finalProgress.Level, await Scalar(db, "SELECT baseLevel FROM player WHERE id=910101"));
            Assert.Equal(finalProgress.Exp, await Scalar(db, "SELECT base_exp FROM player WHERE id=910101"));
            Assert.Equal(77, await Scalar(db,
                "SELECT quantity FROM player_item WHERE player_id=910101 AND item_id=10004"));
            await VerifyReactionSettlements(db, online);
        }
        finally
        {
            if (playerAttached) GM_EntityMgr.Instance.RemovePlayer(910101);
            connectionField.SetValue(DBService.Instance, previousConnection);
            await Execute(admin, $"DROP DATABASE IF EXISTS `{database}`");
        }
    }

    private static async Task VerifyReactionSettlements(MySqlConnection db, GM_PlayerEntity online)
    {
        const long playerId = 910101;
        var chapter = GM_ChapterMgr.Instance;
        var reactions = GM_ElementalReactionMgr.Instance;
        static string OperationId() => Guid.NewGuid().ToString("N");

        async Task<long> StartChapter(int stageId)
        {
            var battle = chapter.Start(playerId, stageId, OperationId());
            Assert.Equal((int)Respones.OK, battle.Status);
            await Execute(db, "UPDATE player_battle SET started_at=UTC_TIMESTAMP(6)-INTERVAL 10 SECOND " +
                $"WHERE battle_id={battle.BattleId}");
            return battle.BattleId;
        }

        long stage = await StartChapter(1);
        const string firstUnlock = "SELECT TIMESTAMPDIFF(MICROSECOND, '2000-01-01', unlocked_at) " +
            "FROM player_elemental_reaction WHERE player_id=910101 AND reaction_id=1";
        long originalTime = await Scalar(db, firstUnlock);
        // After a rebind the first battle can settle before the first explicit UI query.
        reactions.Invalidate(playerId);
        var invalid = chapter.Settle(playerId, stage, 1, 6, 10, OperationId(), triggeredReactionIds: [8]);
        Assert.Equal((int)Respones.StageSettlementInvalid, invalid.Status);
        Assert.Empty(invalid.NewlyUnlockedReactionIds);
        Assert.Null(online.uElementalReactionIds);
        var win = chapter.Settle(playerId, stage, 1, 20, 10, OperationId(),
            remainingHp: 0.75f, triggeredReactionIds: [1, 3, 3]);
        Assert.Equal((int)Respones.OK, win.Status);
        Assert.Equal(3, Assert.Single(win.NewlyUnlockedReactionIds));
        Assert.Equal(new[] { 1, 2, 3 }, online.uElementalReactionIds);
        Assert.Equal(originalTime, await Scalar(db, firstUnlock));

        long nightmare = await StartChapter(GM_ConfigMgr.Instance.Current.Chapters.NightmareByNormal[1]);
        string operation = OperationId();
        // Force the final battle write to fail after the unlock insert, then retry the same operation.
        await Execute(db, "CREATE TRIGGER fail_settlement BEFORE UPDATE ON player_battle FOR EACH ROW " +
            "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='forced settlement failure'");
        var rollback = chapter.Settle(playerId, nightmare, 2, 0, 10, operation, triggeredReactionIds: [3, 4]);
        await Execute(db, "DROP TRIGGER fail_settlement");
        Assert.Equal((int)Respones.StageBattleFailed, rollback.Status);
        Assert.Null(online.uElementalReactionIds);
        Assert.Equal(0, await Scalar(db, "SELECT COUNT(*) FROM player_elemental_reaction WHERE reaction_id=4"));
        Assert.Equal(new[] { 1, 2, 3 }, reactions.Get(playerId).UnlockedReactionIds);
        var loss = chapter.Settle(playerId, nightmare, 2, 0, 10, operation, triggeredReactionIds: [3, 4]);
        Assert.Equal((int)Respones.OK, loss.Status);
        Assert.Equal(4, Assert.Single(loss.NewlyUnlockedReactionIds));

        // Stage two first-floor battles directly to exercise settlement without starting season jobs.
        var tower = GM_TowerMgr.Instance;
        tower.Configure(new TowerConfiguration
        {
            Seasons = [new() { SeasonId = 91, Name = "Test", StartUtc = DateTime.UtcNow.AddDays(-1),
                EndUtc = DateTime.UtcNow.AddDays(1) }],
            Stages = new Dictionary<int, TowerStageDefinition> { [1] = new() { Floor = 1, ClearDropIds = [2] } }
        });
        await Execute(db, "INSERT INTO player_battle (battle_id,player_id,battle_type,season_id,stage_id,started_at,expires_at) VALUES " +
            "(71,910101,2,91,1,UTC_TIMESTAMP(6)-INTERVAL 10 SECOND,UTC_TIMESTAMP(6)+INTERVAL 1 HOUR)," +
            "(72,910101,2,91,1,UTC_TIMESTAMP(6)-INTERVAL 10 SECOND,UTC_TIMESTAMP(6)+INTERVAL 1 HOUR)");
        var towerLoss = tower.Settle(playerId, 71, 2, 0, 10, OperationId(), triggeredReactionIds: [1, 5, 5]);
        Assert.Equal((int)Respones.OK, towerLoss.Status);
        Assert.Equal(5, Assert.Single(towerLoss.NewlyUnlockedReactionIds));
        string towerOp = OperationId();
        var towerWin = tower.Settle(playerId, 72, 1, 20, 10, towerOp, triggeredReactionIds: [5, 8]);
        Assert.Equal((int)Respones.OK, towerWin.Status);
        Assert.Equal(8, Assert.Single(towerWin.NewlyUnlockedReactionIds));
        var replay = tower.Settle(playerId, 72, 1, 20, 10, towerOp, triggeredReactionIds: [8, 8, 5]);
        Assert.Equal(towerWin.NewlyUnlockedReactionIds, replay.NewlyUnlockedReactionIds);
        Assert.Equal((int)Respones.EconomicOperationConflict, tower.Settle(
            playerId, 72, 1, 20, 10, towerOp, triggeredReactionIds: [9]).Status);
        var second = tower.Settle(playerId, 72, 1, 20, 10, OperationId(), triggeredReactionIds: [9]);
        Assert.Equal(towerWin.NewlyUnlockedReactionIds, second.NewlyUnlockedReactionIds);
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 8 }, online.uElementalReactionIds);
        Assert.Same(online.uElementalReactionIds, reactions.Get(playerId).UnlockedReactionIds);
        Assert.Equal(6, await Scalar(db, "SELECT COUNT(*) FROM player_elemental_reaction WHERE player_id=910101"));
        Assert.Equal(originalTime, await Scalar(db, firstUnlock));
        Assert.Empty(reactions.Get(910102).UnlockedReactionIds);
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
