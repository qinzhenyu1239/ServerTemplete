using Game.Core.GM_Config;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Battle;
using Game.Core.GM_Item;
using Game.Datas.DBEntities;
using Game.Datas.GMEntities;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Core.GM_Chapter
{
    public sealed class GM_ChapterMgr
    {
        public static readonly GM_ChapterMgr Instance = new();
        private static readonly TimeSpan BattleLifetime = TimeSpan.FromHours(2);
        private const int MinimumSettlementSeconds = 5;
        private const int SweepTicketItemId = 10093;
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        private ChapterConfiguration configuration
        { get => GM_ConfigMgr.Instance.Current.Chapters; set => GM_ConfigMgr.Instance.Writable.Chapters = value; }

        private GM_ChapterMgr() { }
        public void Configure(ChapterConfiguration value) =>
            configuration = value ?? throw new ArgumentNullException(nameof(value));

        internal Func<int, int, bool> ReadStageUnlocks(SqlSugarClient db, Player player)
        {
            HashSet<int> unlocked = null;
            return (type, stageId) => configuration.Stages.TryGetValue(stageId, out var stage) &&
                (unlocked ??= configuration.GetUnlocked(ReadProgress(db, player.id), player.mainStage).ToHashSet()).Contains(stageId) &&
                type == (stage.IsNightmare ? 2 : 1);
        }

        internal Func<int, int, bool> ReadCachedStageUnlocks(Player player)
        {
            HashSet<int> unlocked = null;
            return (type, stageId) => configuration.Stages.TryGetValue(stageId, out var stage) &&
                (unlocked ??= configuration.GetUnlocked(ReadCachedProgress(player.id), player.mainStage).ToHashSet()).Contains(stageId) &&
                type == (stage.IsNightmare ? 2 : 1);
        }

        internal void ReloadChapterComponent(GM_PlayerEntity entity)
        {
            if (entity?.uPlayer.playerInfo == null)
                throw new InvalidOperationException("Player component is unavailable.");
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            entity.uChapter.progress = ReadProgress(db, entity.uPlayer.playerInfo.id)
                .ToDictionary(item => item.StageId);
            entity.uChapter.isLoaded = true;
        }

        public ChapterSnapshotResult GetSnapshot(long playerId)
        {
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter())
            {
                try
                {
                    Player player = ReadPlayer(playerId);
                    if (player == null) return new ChapterSnapshotResult { Status = (int)Respones.PlayerIsNotExist };
                    List<ChapterProgressSnapshot> progress = ReadCachedProgress(playerId);
                    return new ChapterSnapshotResult
                    {
                        Status = (int)Respones.OK,
                        MainStage = player.mainStage,
                        Progress = progress,
                        UnlockedStageIds = configuration.GetUnlocked(progress, player.mainStage)
                    };
                }
                catch (Exception exception)
                {
                    InvalidateChapterComponent(playerId);
                    logger.Error(exception, $"Failed to load chapter progress for player {playerId}.");
                    return new ChapterSnapshotResult { Status = (int)Respones.StageBattleFailed };
                }
            }
        }

        public StageStartResult Start(long playerId, int stageId, string operationId)
        {
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter()) return StartLocked(playerId, stageId, operationId);
        }

        private StageStartResult StartLocked(long playerId, int stageId, string operationId)
        {
            if (configuration == null)
                return StartError(Respones.StageConfigError, operationId, stageId);
            for (int attempt = 0; ; attempt++)
            {
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                try
                {
                    db.Ado.BeginTran();
                    string hash = OperationRequestHasher.Compute("stage-start", stageId);
                    StageStartResult stored = GM_BattleMgr.Instance.TryBegin<StageStartResult>(
                        db, playerId, operationId, GM_BattleMgr.StartOperation, 0, hash);
                    if (stored != null) { db.Ado.CommitTran(); return stored; }

                    Player player = db.Ado.SqlQuery<Player>(
                        "SELECT id,mainStage,baseLevel,createTime FROM player WHERE id=@playerId FOR UPDATE", new { playerId }).SingleOrDefault();
                    StageStartResult result;
                    Dictionary<int, long> committedStamina = null;
                    if (player == null) result = StartError(Respones.PlayerIsNotExist, operationId, stageId);
                    else if (!configuration.Stages.TryGetValue(stageId, out ChapterStageDefinition stage))
                        result = StartError(Respones.StageNotFound, operationId, stageId);
                    else
                    {
                        if (!configuration.IsUnlocked(stage, player.mainStage, required =>
                            db.Ado.SqlQuery<int>("SELECT 1 FROM player_chapter_progress WHERE player_id=@playerId " +
                                "AND stage_id=@required AND cleared_at IS NOT NULL LIMIT 1",
                                new { playerId, required }).Count != 0))
                            result = StartError(Respones.StageLocked, operationId, stageId);
                        else
                        {
                            long quantity = GM_ItemMgr.Instance.SettleStaminaQuantityLocked(
                                db, playerId, stage.StaminaItemId);
                            committedStamina = new Dictionary<int, long>
                            {
                                [stage.StaminaItemId] = quantity
                            };
                            if (quantity < stage.StaminaCost)
                                result = StartError(Respones.StageStaminaNotEnough, operationId, stageId);
                            else
                            {
                                if (stage.StaminaCost > 0 && db.Ado.ExecuteCommand(
                                    "UPDATE player_item SET quantity=quantity-@cost WHERE player_id=@playerId AND aggregate_item_id=@itemId AND quantity>=@cost",
                                    new { cost = stage.StaminaCost, playerId, itemId = stage.StaminaItemId }) != 1)
                                    throw new InvalidOperationException("Stage stamina deduction failed.");
                                long battleId = IdGenerator.GetNextId();
                                DateTime now = DateTime.UtcNow;
                                DateTime expires = now.Add(BattleLifetime);
                                if (db.Insertable(new Player_battle
                                {
                                    battle_id = battleId,
                                    player_id = playerId,
                                    battle_type = 1,
                                    season_id = 0,
                                    stage_id = stageId,
                                    status = 0,
                                    battle_result = 0,
                                    highest_wave = 0,
                                    stamina_item_id = stage.StaminaItemId,
                                    stamina_cost = checked((uint)stage.StaminaCost),
                                    item_changes_json = ItemChangeSnapshot.Cost(stage.StaminaItemId, stage.StaminaCost,
                                        quantity - stage.StaminaCost),
                                    reward_json = null,
                                    started_at = now,
                                    settled_at = null,
                                    expires_at = expires
                                }).ExecuteCommand() != 1) throw new InvalidOperationException("Failed to create stage battle.");
                                if (stage.StaminaCost > 0)
                                    Game.Core.GM_Task.GM_TaskMgr.Instance.ApplyTaskProgressForPlayerLocked(db, player, now,
                                        new Game.Core.GM_Task.TaskProgressEvent(20, stage.StaminaCost));
                                result = new StageStartResult
                                {
                                    Status = (int)Respones.OK,
                                    OperationId = operationId,
                                    BattleId = battleId,
                                    StageId = stageId,
                                    StaminaItemId = stage.StaminaItemId,
                                    StaminaCost = stage.StaminaCost,
                                    RemainingStamina = quantity - stage.StaminaCost,
                                    ExpiresAt = expires
                                };
                                committedStamina[stage.StaminaItemId] = result.RemainingStamina;
                            }
                        }
                    }

                    GM_BattleMgr.Instance.Complete(
                        db, playerId, operationId, result.BattleId, result.Status, result);
                    db.Ado.CommitTran();
                    if (result.Status == (int)Respones.OK && result.StaminaCost > 0)
                        Game.Core.GM_Task.GM_TaskMgr.Instance.InvalidateTaskComponent(playerId);
                    if (committedStamina != null)
                        GM_ItemMgr.Instance.SyncCommittedQuantities(playerId, committedStamina);
                    return result;
                }
                catch (IdempotentOperationConflictException)
                {
                    SafeRollback(db);
                    return StartError(Respones.EconomicOperationConflict, operationId, stageId);
                }
                catch (Exception exception)
                {
                    if (DeadlockRetry.TryRollback(db, exception, attempt)) continue;
                    SafeRollback(db);
                    logger.Error(exception, $"Failed to start stage {stageId} for player {playerId}.");
                    return StartError(exception is ItemRewardConfigurationException
                        ? Respones.StageConfigError : Respones.StageBattleFailed, operationId, stageId);
                }
            }
        }

        internal int GetTaskDifficulty(int stageId) =>
            configuration != null && configuration.Stages.TryGetValue(stageId, out var stage) && stage.IsNightmare ? 2 : 1;

        public StageSettleResult Settle(long playerId, long battleId, int battleResult,
            int highestWave, int elapsedSeconds, string operationId, IReadOnlyList<Game.Core.GM_MonsterAtlas.MonsterEncounter> encounters = null)
        {
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter())
                return SettleLocked(playerId, battleId, battleResult, highestWave, elapsedSeconds, operationId, encounters);
        }

        private StageSettleResult SettleLocked(long playerId, long battleId, int battleResult,
            int highestWave, int elapsedSeconds, string operationId, IReadOnlyList<Game.Core.GM_MonsterAtlas.MonsterEncounter> encounters)
        {
            if (configuration == null)
                return SettleError(Respones.StageConfigError, operationId, battleId);
            string hash = Game.Core.GM_MonsterAtlas.MonsterAtlasSettlement.Hash(
                "stage-settle", battleId, battleResult, highestWave, elapsedSeconds, encounters);
            for (int attempt = 0; ; attempt++)
            {
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                ItemGrantResult grant = null;
                try
                {
                    db.Ado.BeginTran();
                    StageSettleResult stored = GM_BattleMgr.Instance.TryBegin<StageSettleResult>(
                        db, playerId, operationId, GM_BattleMgr.SettleOperation, battleId, hash);
                    if (stored != null) { db.Ado.CommitTran(); return stored; }

                    Player_battle battle = db.Ado.SqlQuery<Player_battle>(
                        "SELECT * FROM player_battle WHERE battle_id=@battleId AND battle_type=1 FOR UPDATE", new { battleId })
                        .SingleOrDefault();
                    StageSettleResult result;
                    DateTime? settledAt = null;
                    if (battle == null || battle.player_id != playerId)
                        result = SettleError(Respones.StageBattleNotFound, operationId, battleId);
                    else if (battle.status == 1)
                    {
                        result = EconomicOperationPersistence.Deserialize<StageSettleResult>(battle.reward_json);
                        result = CopyOperationId(result, operationId);
                    }
                    else if (battle.status != 0 || battle.expires_at <= DateTime.UtcNow)
                    {
                        if (battle.status == 0)
                            db.Ado.ExecuteCommand("UPDATE player_battle SET status=2 WHERE battle_id=@battleId AND battle_type=1", new { battleId });
                        result = SettleError(Respones.StageBattleExpired, operationId, battleId);
                    }
                    else if (!configuration.Stages.TryGetValue(battle.stage_id, out ChapterStageDefinition stage))
                        result = SettleError(Respones.StageConfigError, operationId, battleId);
                    else if ((battleResult != 1 && battleResult != 2) || highestWave < 0 ||
                        highestWave > stage.MaxWave || elapsedSeconds < MinimumSettlementSeconds ||
                        DateTime.UtcNow - battle.started_at < TimeSpan.FromSeconds(MinimumSettlementSeconds) ||
                        battleResult == 1 && highestWave != stage.MaxWave)
                        result = SettleError(Respones.StageSettlementInvalid, operationId, battleId);
                    else
                    {
                        IReadOnlyList<int> dropIds = stage.DropsByWave.Where(pair => pair.Key <= highestWave)
                            .OrderByDescending(pair => pair.Key).Select(pair => pair.Value).FirstOrDefault()
                            ?? Array.Empty<int>();
                        var rolled = new Dictionary<int, long>();
                        foreach (int dropId in dropIds)
                        {
                            foreach (var reward in GM_ItemMgr.Instance.RollConfiguredDrop(dropId))
                            {
                                rolled.TryGetValue(reward.Key, out long accumulated);
                                rolled[reward.Key] = checked(accumulated + reward.Value);
                            }
                        }
                        Player player = db.Ado.SqlQuery<Player>(
                            "SELECT id,mainStage,baseLevel,createTime FROM player WHERE id=@playerId FOR UPDATE", new { playerId }).Single();
                        grant = GM_ItemMgr.Instance.GrantRewardsLocked(db, playerId, rolled);
                        if (grant.BaseProgress != null) player.baseLevel = grant.BaseProgress.Level;
                        DateTime now = DateTime.UtcNow;
                        bool cleared = battleResult == 1;
                        db.Ado.ExecuteCommand(
                            "INSERT INTO player_chapter_progress(player_id,stage_id,highest_wave,cleared_at,updated_at) " +
                            "VALUES(@playerId,@stageId,@wave,@clearedAt,@now) ON DUPLICATE KEY UPDATE " +
                            "highest_wave=GREATEST(highest_wave,VALUES(highest_wave))," +
                            "cleared_at=CASE WHEN cleared_at IS NULL THEN VALUES(cleared_at) ELSE cleared_at END,updated_at=VALUES(updated_at)",
                            new SugarParameter("@playerId", playerId),
                            new SugarParameter("@stageId", stage.StageId),
                            new SugarParameter("@wave", highestWave),
                            new SugarParameter("@clearedAt", cleared ? now : null),
                            new SugarParameter("@now", now));

                        int mainStage = player.mainStage;
                        if (cleared && !stage.IsNightmare)
                        {
                            mainStage = Math.Max(mainStage, configuration.GetNextNormal(stage.StageId));
                            if (mainStage != player.mainStage && db.Ado.ExecuteCommand(
                                "UPDATE player SET mainStage=@mainStage WHERE id=@playerId",
                                new { mainStage, playerId }) != 1)
                                throw new InvalidOperationException("Failed to advance main stage.");
                        }
                        // GetUnlocked already includes earlier normal stages and their nightmares.
                        // A legacy mainStage between configured IDs still needs all cleared rows.
                        int fromStage = configuration.NormalStageIds.Contains(mainStage) ? mainStage : int.MinValue;
                        var progress = ReadProgress(db, playerId, stage.StageId, fromStage);
                        ChapterProgressSnapshot current = progress.Single(item => item.StageId == stage.StageId);
                        result = new StageSettleResult
                        {
                            Status = (int)Respones.OK,
                            OperationId = operationId,
                            BattleId = battleId,
                            BattleResult = battleResult,
                            HighestWave = highestWave,
                            NewlyUnlockedAtlasIds = Game.Core.GM_MonsterAtlas.GM_MonsterAtlasMgr.Instance.UnlockLocked(
                                db, playerId, 1, battle.stage_id, battleResult, highestWave, stage.MaxWave, encounters, now),
                            Rewards = new Dictionary<int, long>(grant.Rewards),
                            GemInstances = grant.GemInstances,
                            InventoryChanges = new Dictionary<int, long>(grant.Quantities),
                            Progress = current,
                            UnlockedStageIds = configuration.GetUnlocked(progress, mainStage),
                            MainStage = mainStage
                        };
                        settledAt = now;
                        if (cleared)
                            Game.Core.GM_Task.GM_TaskMgr.Instance.ApplyTaskProgressForPlayerLocked(db, player, now,
                                new Game.Core.GM_Task.TaskProgressEvent(14, 1, SubjectId: stage.StageId),
                                new Game.Core.GM_Task.TaskProgressEvent(22, 1, Variant: 1, SubjectId: stage.StageId));
                    }

                    if (settledAt.HasValue)
                        GM_BattleMgr.Instance.CompleteSettlement(db, playerId, operationId, battleId,
                            GM_BattleMgr.ChapterBattleType, battleResult, highestWave, settledAt.Value,
                            result.Status, EconomicOperationPersistence.Serialize(result));
                    else
                        GM_BattleMgr.Instance.Complete(db, playerId, operationId, battleId, result.Status, result);
                    db.Ado.CommitTran();
                    if (result.Status == (int)Respones.OK)
                    {
                        Game.Core.GM_MonsterAtlas.GM_MonsterAtlasMgr.InvalidateCommitted(playerId, result.NewlyUnlockedAtlasIds);
                        GM_ItemMgr.Instance.SyncCommittedGrant(playerId, grant, result.InventoryChanges);
                        SyncCommittedChapterState(playerId, result.MainStage, result.Progress);
                        if (result.BattleResult == 1)
                            Game.Core.GM_Task.GM_TaskMgr.Instance.InvalidateTaskComponent(playerId);
                    }
                    return result;
                }
                catch (IdempotentOperationConflictException)
                {
                    SafeRollback(db);
                    return SettleError(Respones.EconomicOperationConflict, operationId, battleId);
                }
                catch (Exception exception)
                {
                    if (DeadlockRetry.TryRollback(db, exception, attempt)) continue;
                    SafeRollback(db);
                    logger.Error(exception, $"Failed to settle stage battle {battleId} for player {playerId}.");
                    return SettleError(exception is ItemRewardConfigurationException || exception is OverflowException
                        ? Respones.StageConfigError : Respones.StageBattleFailed, operationId, battleId);
                }
            }
        }

        public ChapterSweepResult Sweep(long playerId, int stageId, string operationId)
        {
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter()) return SweepLocked(playerId, stageId, operationId);
        }

        private ChapterSweepResult SweepLocked(long playerId, int stageId, string operationId)
        {
            if (configuration == null)
                return SweepError(Respones.ChapterSweepConfigError, operationId, stageId);
            for (int attempt = 0; ; attempt++)
            {
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                ItemGrantResult grant = null;
                try
                {
                    db.Ado.BeginTran();
                    string hash = OperationRequestHasher.Compute("chapter-sweep", stageId);
                    ChapterSweepResult stored = ChapterSweepOperationRepository.Instance.TryBegin(
                        db, playerId, operationId, stageId, hash);
                    if (stored != null)
                    {
                        db.Ado.CommitTran();
                        return stored;
                    }

                    ChapterSweepResult result;
                    ItemChangeSnapshot change = null;
                    Player player = db.Ado.SqlQuery<Player>(
                        "SELECT id,mainStage,baseLevel,createTime FROM player WHERE id=@playerId FOR UPDATE", new { playerId })
                        .SingleOrDefault();
                    if (player == null)
                        result = SweepError(Respones.PlayerIsNotExist, operationId, stageId);
                    else if (!configuration.Stages.TryGetValue(stageId, out ChapterStageDefinition stage) ||
                        stage.IsNightmare)
                        result = SweepError(Respones.StageNotFound, operationId, stageId);
                    else if (!configuration.SweepDropByStage.TryGetValue(stageId, out int dropId))
                        result = SweepError(Respones.ChapterSweepConfigError, operationId, stageId);
                    else
                    {
                        Player_chapter_progress progress = db.Ado.SqlQuery<Player_chapter_progress>(
                            "SELECT * FROM player_chapter_progress WHERE player_id=@playerId AND stage_id=@stageId FOR UPDATE",
                            new { playerId, stageId }).SingleOrDefault();
                        if (progress?.cleared_at == null)
                            result = SweepError(Respones.ChapterSweepNotCleared, operationId, stageId);
                        else
                        {
                            long before = GM_ItemMgr.Instance.SettleStaminaQuantityLocked(db, playerId, SweepTicketItemId);
                            if (before < 1)
                                result = SweepError(Respones.ChapterSweepTicketNotEnough, operationId, stageId);
                            else
                            {
                                if (db.Ado.ExecuteCommand(
                                    "UPDATE player_item SET quantity=quantity-1 " +
                                    "WHERE player_id=@playerId AND aggregate_item_id=@itemId AND quantity>=1",
                                    new { playerId, itemId = SweepTicketItemId }) != 1)
                                    throw new InvalidOperationException("Sweep ticket deduction failed.");

                                change = new ItemChangeSnapshot(SweepTicketItemId, before, before - 1);
                                IReadOnlyDictionary<int, long> rolled =
                                    GM_ItemMgr.Instance.RollConfiguredDrop(dropId);
                                grant = GM_ItemMgr.Instance.GrantRewardsLocked(db, playerId, rolled);
                                var inventory = new Dictionary<int, long>(grant.Quantities);
                                long remainingTickets = change.AfterQuantity;
                                if (inventory.TryGetValue(SweepTicketItemId, out long grantedTickets))
                                    remainingTickets = grantedTickets;
                                inventory[SweepTicketItemId] = remainingTickets;
                                result = new ChapterSweepResult
                                {
                                    Status = (int)Respones.OK,
                                    OperationId = operationId,
                                    StageId = stageId,
                                    TicketItemId = SweepTicketItemId,
                                    RemainingTickets = remainingTickets,
                                    Rewards = new Dictionary<int, long>(grant.Rewards),
                                    GemInstances = grant.GemInstances,
                                    InventoryChanges = inventory
                                };
                            }
                        }
                    }

                    ChapterSweepOperationRepository.Instance.Complete(
                        db, playerId, operationId, result, change);
                    db.Ado.CommitTran();
                    if (result.Status == (int)Respones.OK)
                        GM_ItemMgr.Instance.SyncCommittedGrant(playerId, grant, result.InventoryChanges);
                    return result;
                }
                catch (IdempotentOperationConflictException)
                {
                    SafeRollback(db);
                    return SweepError(Respones.EconomicOperationConflict, operationId, stageId);
                }
                catch (Exception exception)
                {
                    if (DeadlockRetry.TryRollback(db, exception, attempt)) continue;
                    SafeRollback(db);
                    logger.Error(exception, $"Failed to sweep chapter {stageId} for player {playerId}.");
                    return SweepError(
                        exception is ItemRewardConfigurationException || exception is OverflowException
                            ? Respones.ChapterSweepConfigError
                            : Respones.ChapterSweepFailed,
                        operationId, stageId);
                }
            }
        }

        private static List<ChapterProgressSnapshot> ReadProgress(SqlSugarClient db, long playerId,
            int? currentStage = null, int fromStage = 0) =>
            db.Ado.SqlQuery<Player_chapter_progress>(
                "SELECT stage_id,highest_wave,cleared_at FROM player_chapter_progress WHERE player_id=@playerId" +
                (currentStage.HasValue
                    ? " AND (stage_id=@currentStage OR (stage_id>=@fromStage AND cleared_at IS NOT NULL))"
                    : ""),
                new { playerId, currentStage, fromStage })
                .Select(row => new ChapterProgressSnapshot
                {
                    StageId = row.stage_id,
                    HighestWave = row.highest_wave,
                    ClearedAt = row.cleared_at
                }).ToList();

        private static Player ReadPlayer(long playerId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity?.uPlayer.playerInfo?.id == playerId) return entity.uPlayer.playerInfo;
            Player player = GM_AccountEntityMgr.Instance.GetPlayerById(playerId);
            if (player != null && entity != null) entity.uPlayer.playerInfo = player;
            return player;
        }

        private static List<ChapterProgressSnapshot> ReadCachedProgress(long playerId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null)
            {
                ChapterComponent.EnsureLoaded(entity);
                return entity.uChapter.progress.Values.OrderBy(item => item.StageId).ToList();
            }

            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            return ReadProgress(db, playerId);
        }

        private static void SyncCommittedChapterState(
            long playerId, int mainStage, ChapterProgressSnapshot progress)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity == null) return;
            if (entity.uPlayer.playerInfo != null)
                entity.uPlayer.playerInfo.mainStage = mainStage;
            if (!entity.uChapter.isLoaded || progress == null) return;
            entity.uChapter.progress ??= new Dictionary<int, ChapterProgressSnapshot>();
            entity.uChapter.progress[progress.StageId] = progress;
        }

        private static void InvalidateChapterComponent(long playerId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null) ChapterComponent.Invalidate(entity);
        }

        private static StageStartResult StartError(
            Respones status, string operationId, int stageId) => new()
        {
            Status = (int)status, OperationId = operationId, StageId = stageId
        };

        private static StageSettleResult SettleError(
            Respones status, string operationId, long battleId) => new()
        {
            Status = (int)status, OperationId = operationId, BattleId = battleId
        };

        private static ChapterSweepResult SweepError(
            Respones status, string operationId, int stageId) => new()
        {
            Status = (int)status,
            OperationId = operationId,
            StageId = stageId,
            TicketItemId = SweepTicketItemId
        };

        private static StageSettleResult CopyOperationId(StageSettleResult source, string operationId) => new()
        {
            Status = source.Status,
            OperationId = operationId,
            BattleId = source.BattleId,
            BattleResult = source.BattleResult,
            HighestWave = source.HighestWave,
            Rewards = source.Rewards,
            InventoryChanges = source.InventoryChanges,
            GemInstances = source.GemInstances,
            NewlyUnlockedAtlasIds = source.NewlyUnlockedAtlasIds,
            Progress = source.Progress,
            UnlockedStageIds = source.UnlockedStageIds,
            MainStage = source.MainStage
        };

        private static void SafeRollback(SqlSugarClient db)
        {
            try { db.Ado.RollbackTran(); }
            catch { }
        }
    }
}
