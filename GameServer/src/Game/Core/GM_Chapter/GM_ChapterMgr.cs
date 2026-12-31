using Game.Core.GM_Config;
using Game.Core.GM_AFK;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Battle;
using Game.Core.GM_ElementalReaction;
using Game.Core.GM_Item;
using Game.Core.GM_Task;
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

        // Only needed when first creating the AFK row. mainStage may be unlocked but uncleared.
        internal int HighestClearedNormalLocked(SqlSugarClient db, long playerId) =>
            HighestClearedNormal(configuration, ReadProgress(db, playerId));

        internal static int HighestClearedNormal(ChapterConfiguration config, IEnumerable<ChapterProgressSnapshot> progress) =>
            progress.Where(p => p.ClearedAt.HasValue && config.Stages.TryGetValue(p.StageId, out var stage) && !stage.IsNightmare)
                .Select(p => p.StageId).DefaultIfEmpty(config.NormalStageIds[0]).Max();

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
            entity.uChapter.snapshot = null;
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
                    var entity = GM_EntityMgr.Instance.Get(playerId);
                    var config = configuration;
                    if (entity != null && entity.uChapter.isLoaded &&
                        ReferenceEquals(entity.uChapter.snapshotConfig, config) &&
                        entity.uChapter.snapshot is { } cached && cached.MainStage == player.mainStage)
                        return cached;
                    var progress = ReadCachedProgress(playerId).AsReadOnly();
                    var result = new ChapterSnapshotResult
                    {
                        Status = (int)Respones.OK,
                        MainStage = player.mainStage,
                        Progress = progress,
                        UnlockedStageIds = Array.AsReadOnly(config.GetUnlocked(progress, player.mainStage).ToArray())
                    };
                    if (entity != null)
                    {
                        entity.uChapter.snapshotConfig = config;
                        entity.uChapter.snapshot = result;
                    }
                    return result;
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
            string hash = OperationRequestHasher.Compute("stage-start", stageId);
            for (int attempt = 0; ; attempt++)
            {
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                try
                {
                    db.Ado.BeginTran();
                    StageStartResult stored = GM_BattleMgr.Instance.TryBegin<StageStartResult>(
                        db, playerId, operationId, GM_BattleMgr.StartOperation, 0, hash);
                    if (stored != null) { db.Ado.CommitTran(); return stored; }

                    Player player = db.Ado.SqlQuery<Player>(
                        "SELECT id,mainStage,baseLevel,createTime FROM player WHERE id=@playerId FOR UPDATE", new { playerId }).SingleOrDefault();
                    StageStartResult result;
                    Player_battle started = null;
                    GM_TaskMgr.PendingProgress taskChanges = default;
                    GM_ItemMgr.StaminaDebit? debit = null;
                    if (player == null) result = StartError(Respones.PlayerIsNotExist, operationId, stageId);
                    else if (!configuration.Stages.TryGetValue(stageId, out ChapterStageDefinition stage))
                        result = StartError(Respones.StageNotFound, operationId, stageId);
                    else
                    {
                        if (!configuration.IsUnlocked(stage, player.mainStage, required =>
                            HasClearedStage(playerId, required) ||
                            db.Ado.SqlQuery<int>("SELECT 1 FROM player_chapter_progress WHERE player_id=@playerId " +
                                "AND stage_id=@required AND cleared_at IS NOT NULL LIMIT 1",
                                new { playerId, required }).Count != 0))
                            result = StartError(Respones.StageLocked, operationId, stageId);
                        else
                        {
                            debit = GM_ItemMgr.Instance.SpendStaminaLocked(
                                db, playerId, stage.StaminaItemId, stage.StaminaCost);
                            long quantity = debit.Value.Before;
                            if (quantity < stage.StaminaCost)
                                result = StartError(Respones.StageStaminaNotEnough, operationId, stageId);
                            else
                            {
                                long battleId = IdGenerator.GetNextId();
                                DateTime now = DateTime.UtcNow;
                                DateTime expires = now.Add(BattleLifetime);
                                started = new Player_battle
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
                                };
                                if (stage.StaminaCost > 0)
                                    taskChanges = GM_TaskMgr.Instance.ApplyTaskProgressForPlayerLocked(db, player, now,
                                        new TaskProgressEvent(20, stage.StaminaCost));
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
                            }
                        }
                    }

                    if (started != null)
                        GM_BattleMgr.Instance.CompleteChapterStart(db, started, operationId, result.Status, result);
                    else
                        GM_BattleMgr.Instance.Complete(db, playerId, operationId, result.BattleId, result.Status, result);
                    db.Ado.CommitTran();
                    taskChanges.Publish();
                    if (debit is { } committed)
                        GM_ItemMgr.Instance.SyncCommittedDebit(playerId, committed);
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

        internal static TaskProgressEvent[] ClearTaskEvents(ChapterStageDefinition stage, float remainingHp)
        {
            var chapter = new TaskProgressEvent(14, 1, SubjectId: stage.StageId);
            var cleared = new TaskProgressEvent(22, 1, Variant: 1, SubjectId: stage.StageId);
            // Preserve the existing strict threshold. Older requests omit HP and default to zero.
            if (remainingHp <= 0.5f) return [chapter, cleared];
            var aboveHalf = cleared with { Variant = 2 };
            if (remainingHp != 1f) return [chapter, cleared, aboveHalf];

            int difficulty = stage.IsNightmare ? 2 : 1;
            return [chapter, cleared, aboveHalf, cleared with { Variant = 3 },
                new TaskProgressEvent(12, 1, Variant: difficulty, SubjectId: stage.StageId),
                new TaskProgressEvent(13, 1, Variant: difficulty, SubjectId: stage.StageId)];
        }

        public StageSettleResult Settle(long playerId, long battleId, int battleResult,
            int highestWave, int elapsedSeconds, string operationId,
            IReadOnlyList<Game.Core.GM_MonsterAtlas.MonsterEncounter> encounters = null, float remainingHp = 0f,
            IReadOnlyList<int> triggeredReactionIds = null)
        {
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter())
                return SettleLocked(playerId, battleId, battleResult, highestWave, elapsedSeconds, operationId,
                    encounters, remainingHp, triggeredReactionIds);
        }

        private StageSettleResult SettleLocked(long playerId, long battleId, int battleResult,
            int highestWave, int elapsedSeconds, string operationId,
            IReadOnlyList<Game.Core.GM_MonsterAtlas.MonsterEncounter> encounters, float remainingHp,
            IReadOnlyList<int> triggeredReactionIds)
        {
            if (configuration == null)
                return SettleError(Respones.StageConfigError, operationId, battleId);
            // Keep the legacy fingerprint for retries of requests sent before HP was added.
            string kind = remainingHp == 0f ? "stage-settle" : FormattableString.Invariant($"stage-settle:hp={remainingHp:R}");
            string hash = Game.Core.GM_MonsterAtlas.MonsterAtlasSettlement.Hash(
                kind, battleId, battleResult, highestWave, elapsedSeconds, encounters);
            int[] reactionIds = ElementalReactionSettlement.Normalize(triggeredReactionIds);
            hash = ElementalReactionSettlement.AddToHash(hash, reactionIds);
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

                    var locked = db.Ado.SqlQuery<Player_battle, Player>(
                        "SELECT player_id,status,stage_id,started_at,expires_at,reward_json FROM player_battle " +
                        "WHERE battle_id=@battleId AND battle_type=1 FOR UPDATE; " +
                        "SELECT id,mainStage,baseLevel,createTime FROM player WHERE id=@playerId FOR UPDATE",
                        new { battleId, playerId });
                    Player_battle battle = locked.Item1.SingleOrDefault();
                    StageSettleResult result;
                    GM_TaskMgr.PendingProgress taskChanges = default;
                    AFKState afk = null;
                    DateTime? settledAt = null;
                    var reactions = ReactionUnlocks.Unchanged;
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
                        Player player = locked.Item2.Single();
                        grant = GM_ItemMgr.Instance.GrantRewardsLocked(db, playerId, rolled);
                        if (grant.BaseProgress != null) player.baseLevel = grant.BaseProgress.Level;
                        DateTime now = DateTime.UtcNow;
                        bool cleared = battleResult == 1;
                        int mainStage = player.mainStage;
                        if (cleared && !stage.IsNightmare)
                            mainStage = Math.Max(mainStage, configuration.GetNextNormal(stage.StageId));
                        // GetUnlocked already includes earlier normal stages and their nightmares.
                        // A legacy mainStage between configured IDs still needs all cleared rows.
                        int fromStage = configuration.NormalStageIds.Contains(mainStage) ? mainStage : int.MinValue;
                        var progress = SaveAndReadProgress(db, playerId, stage.StageId, highestWave,
                            cleared ? now : null, now, fromStage, mainStage != player.mainStage ? mainStage : null);
                        ChapterProgressSnapshot current = progress.Single(item => item.StageId == stage.StageId);
                        if (cleared && !stage.IsNightmare)
                            afk = GM_AFKMgr.Instance.AdvanceChapterLocked(db, playerId, player.baseLevel, stage.StageId, now);
                        reactions = GM_ElementalReactionMgr.Instance.UnlockLocked(db, playerId, reactionIds, now);
                        result = new StageSettleResult
                        {
                            Status = (int)Respones.OK,
                            OperationId = operationId,
                            BattleId = battleId,
                            BattleResult = battleResult,
                            HighestWave = highestWave,
                            NewlyUnlockedAtlasIds = Game.Core.GM_MonsterAtlas.GM_MonsterAtlasMgr.Instance.UnlockLocked(
                                db, playerId, 1, battle.stage_id, battleResult, highestWave, stage.MaxWave, encounters, now),
                            NewlyUnlockedReactionIds = reactions.NewIds,
                            Rewards = new Dictionary<int, long>(grant.Rewards),
                            GemInstances = grant.GemInstances,
                            InventoryChanges = new Dictionary<int, long>(grant.Quantities),
                            Progress = current,
                            UnlockedStageIds = configuration.GetUnlocked(progress, mainStage),
                            MainStage = mainStage
                        };
                        settledAt = now;
                        if (cleared)
                            taskChanges = GM_TaskMgr.Instance.ApplyTaskProgressForPlayerLocked(db, player, now,
                                ClearTaskEvents(stage, remainingHp));
                    }

                    if (settledAt.HasValue)
                        GM_BattleMgr.Instance.CompleteSettlement(db, playerId, operationId, battleId,
                            GM_BattleMgr.ChapterBattleType, battleResult, highestWave, settledAt.Value,
                            result.Status, EconomicOperationPersistence.Serialize(result));
                    else
                        GM_BattleMgr.Instance.Complete(db, playerId, operationId, battleId, result.Status, result);
                    db.Ado.CommitTran();
                    // A replay under another operation ID returns historical balances.
                    // Only a new settlement may publish them to the online components.
                    if (settledAt.HasValue && result.Status == (int)Respones.OK)
                    {
                        Game.Core.GM_MonsterAtlas.GM_MonsterAtlasMgr.SyncCommittedUnlocks(
                            playerId, result.NewlyUnlockedAtlasIds, settledAt.Value);
                        GM_ElementalReactionMgr.Instance.ApplyCommitted(playerId, reactions);
                        GM_ItemMgr.Instance.SyncCommittedGrant(playerId, grant, result.InventoryChanges);
                        SyncCommittedChapterState(playerId, result.MainStage, result.Progress);
                        if (afk != null) GM_AFKMgr.SyncCommitted(playerId, afk);
                        taskChanges.Publish();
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
                    if (reactionIds.Length > 0) GM_ElementalReactionMgr.Instance.Invalidate(playerId);
                    GM_AFKMgr.SyncCommitted(playerId, null);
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
            string hash = OperationRequestHasher.Compute("chapter-sweep", stageId);
            for (int attempt = 0; ; attempt++)
            {
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                ItemGrantResult grant = null;
                try
                {
                    db.Ado.BeginTran();
                    var (stored, cleared) = ChapterSweepOperationRepository.Instance.BeginAndLockStage(
                        db, playerId, operationId, stageId, hash);
                    if (stored != null)
                    {
                        db.Ado.CommitTran();
                        return stored;
                    }

                    ChapterSweepResult result;
                    GM_TaskMgr.PendingProgress taskChanges = default;
                    GM_ItemMgr.StaminaDebit? debit = null;
                    ItemChangeSnapshot change = null;
                    if (cleared == null)
                        result = SweepError(Respones.PlayerIsNotExist, operationId, stageId);
                    else if (!configuration.Stages.TryGetValue(stageId, out ChapterStageDefinition stage) ||
                        stage.IsNightmare)
                        result = SweepError(Respones.StageNotFound, operationId, stageId);
                    else if (!configuration.SweepDropByStage.TryGetValue(stageId, out int dropId))
                        result = SweepError(Respones.ChapterSweepConfigError, operationId, stageId);
                    else
                    {
                        if (cleared == 0)
                            result = SweepError(Respones.ChapterSweepNotCleared, operationId, stageId);
                        else
                        {
                            debit = GM_ItemMgr.Instance.SpendStaminaLocked(db, playerId, SweepTicketItemId, 1);
                            long before = debit.Value.Before;
                            if (before < 1)
                                result = SweepError(Respones.ChapterSweepTicketNotEnough, operationId, stageId);
                            else
                            {
                                change = new ItemChangeSnapshot(SweepTicketItemId, before, before - 1);
                                IReadOnlyDictionary<int, long> rolled =
                                    GM_ItemMgr.Instance.RollConfiguredDrop(dropId);
                                DateTime now = DateTime.UtcNow;
                                grant = GM_ItemMgr.Instance.GrantRewardsLocked(db, playerId, rolled, now);
                                if (GM_TaskMgr.Instance.TracksTaskType(24))
                                    taskChanges = GM_TaskMgr.Instance.ApplyTaskProgressLockedForPlayerId(db, playerId, now,
                                        new TaskProgressEvent(24, 1));
                                if (debit.Value.Cursor is DateTime cursor)
                                    (grant.StaminaCursors ??= new()).TryAdd(SweepTicketItemId, cursor);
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
                    taskChanges.Publish(notifyClient: true);
                    if (result.Status == (int)Respones.OK)
                        GM_ItemMgr.Instance.SyncCommittedGrant(playerId, grant, result.InventoryChanges);
                    else if (debit is { } committed)
                        GM_ItemMgr.Instance.SyncCommittedDebit(playerId, committed);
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

        private const string ProgressSql =
            "SELECT stage_id,highest_wave,cleared_at FROM player_chapter_progress WHERE player_id=@playerId";

        private static List<ChapterProgressSnapshot> ReadProgress(SqlSugarClient db, long playerId) =>
            MapProgress(db.Ado.SqlQuery<Player_chapter_progress>(ProgressSql, new { playerId }));

        private sealed class StageUpdate
        {
            public int Affected { get; set; }
        }

        private static List<ChapterProgressSnapshot> SaveAndReadProgress(SqlSugarClient db, long playerId,
            int stageId, int wave, DateTime? clearedAt, DateTime now, int fromStage, int? mainStage)
        {
            const string saveProgress =
                "INSERT INTO player_chapter_progress(player_id,stage_id,highest_wave,cleared_at,updated_at) " +
                "VALUES(@playerId,@stageId,@wave,@clearedAt,@now) ON DUPLICATE KEY UPDATE " +
                "highest_wave=GREATEST(highest_wave,VALUES(highest_wave))," +
                "cleared_at=COALESCE(cleared_at,VALUES(cleared_at)),updated_at=VALUES(updated_at); " +
                ProgressSql + " AND (stage_id=@stageId OR (stage_id>=@fromStage AND cleared_at IS NOT NULL))";
            var args = new { playerId, stageId, wave, clearedAt, now, fromStage, mainStage };
            if (!mainStage.HasValue)
                return MapProgress(db.Ado.SqlQuery<Player_chapter_progress>(saveProgress, args));

            // Capture the affected count before the progress upsert changes ROW_COUNT().
            var saved = db.Ado.SqlQuery<StageUpdate, Player_chapter_progress>(
                "UPDATE player SET mainStage=@mainStage WHERE id=@playerId; " +
                "SELECT ROW_COUNT() AS Affected; " + saveProgress, args);
            if (saved.Item1.Single().Affected != 1)
                throw new InvalidOperationException("Failed to advance main stage.");
            return MapProgress(saved.Item2);
        }

        private static List<ChapterProgressSnapshot> MapProgress(IEnumerable<Player_chapter_progress> rows) =>
            rows.Select(row => new ChapterProgressSnapshot
                {
                    StageId = row.stage_id,
                    HighestWave = row.highest_wave,
                    ClearedAt = row.cleared_at
                }).ToList();

        private static bool HasClearedStage(long playerId, int stageId)
        {
            var entity = GM_EntityMgr.Instance.Get(playerId);
            return entity != null && entity.uChapter.isLoaded &&
                entity.uChapter.progress?.GetValueOrDefault(stageId)?.ClearedAt != null;
        }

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
            entity.uChapter.snapshot = null;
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
            NewlyUnlockedReactionIds = source.NewlyUnlockedReactionIds,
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
