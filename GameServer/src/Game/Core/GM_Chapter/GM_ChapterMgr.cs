using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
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
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        private ChapterConfiguration configuration;

        private GM_ChapterMgr() { }
        public void Configure(ChapterConfiguration value) =>
            configuration = value ?? throw new ArgumentNullException(nameof(value));

        internal void ReloadChapterComponent(GM_PlayerEntity entity)
        {
            if (entity?.uPlayer.playerInfo == null)
                throw new InvalidOperationException("Player component is unavailable.");
            using SqlSugarClient db = DBService.Instance.GetGameInstance();
            entity.uChapter.progress = ReadProgress(db, entity.uPlayer.playerInfo.id)
                .ToDictionary(item => item.StageId);
            entity.uChapter.isLoaded = true;
        }

        public ChapterSnapshotResult GetSnapshot(long playerId)
        {
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(playerId);
            lock (lease.SyncRoot)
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
            lock (lease.SyncRoot) return StartLocked(playerId, stageId, operationId);
        }

        private StageStartResult StartLocked(long playerId, int stageId, string operationId)
        {
            if (configuration == null)
                return StartError(Respones.StageConfigError, operationId, stageId);
            using SqlSugarClient db = DBService.Instance.GetGameInstance();
            try
            {
                db.Ado.BeginTran();
                string hash = OperationRequestHasher.Compute("stage-start", stageId);
                StageStartResult stored = StageBattleOperationRepository.Instance.TryBegin<StageStartResult>(
                    db, playerId, operationId, 1, 0, hash);
                if (stored != null) { db.Ado.CommitTran(); return stored; }

                Player player = db.Ado.SqlQuery<Player>(
                    "SELECT * FROM player WHERE id=@playerId FOR UPDATE", new { playerId }).SingleOrDefault();
                StageStartResult result;
                if (player == null) result = StartError(Respones.PlayerIsNotExist, operationId, stageId);
                else if (!configuration.Stages.TryGetValue(stageId, out ChapterStageDefinition stage))
                    result = StartError(Respones.StageNotFound, operationId, stageId);
                else
                {
                    List<ChapterProgressSnapshot> progress = ReadProgress(db, playerId);
                    if (!configuration.GetUnlocked(progress, player.mainStage).Contains(stageId))
                        result = StartError(Respones.StageLocked, operationId, stageId);
                    else
                    {
                        long quantity = GM_ItemMgr.Instance.LockRewardQuantities(
                            db, playerId, new[] { stage.StaminaItemId })[stage.StaminaItemId];
                        if (quantity < stage.StaminaCost)
                            result = StartError(Respones.StageStaminaNotEnough, operationId, stageId);
                        else
                        {
                            if (stage.StaminaCost > 0 && db.Ado.ExecuteCommand(
                                "UPDATE player_item SET quantity=quantity-@cost WHERE player_id=@playerId AND item_id=@itemId AND quantity>=@cost",
                                new { cost = stage.StaminaCost, playerId, itemId = stage.StaminaItemId }) != 1)
                                throw new InvalidOperationException("Stage stamina deduction failed.");
                            long battleId = IdGenerator.GetNextId();
                            DateTime now = DateTime.UtcNow;
                            DateTime expires = now.Add(BattleLifetime);
                            if (db.Insertable(new Player_stage_battle
                            {
                                battle_id = battleId,
                                player_id = playerId,
                                stage_id = stageId,
                                status = 0,
                                battle_result = 0,
                                highest_wave = 0,
                                stamina_item_id = stage.StaminaItemId,
                                stamina_cost = checked((uint)stage.StaminaCost),
                                reward_json = null,
                                started_at = now,
                                settled_at = null,
                                expires_at = expires
                            }).ExecuteCommand() != 1) throw new InvalidOperationException("Failed to create stage battle.");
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

                StageBattleOperationRepository.Instance.Complete(
                    db, playerId, operationId, result.BattleId, result.Status, result);
                db.Ado.CommitTran();
                if (result.Status == (int)Respones.OK)
                    GM_ItemMgr.Instance.SyncCommittedQuantities(playerId,
                        new Dictionary<int, long> { [result.StaminaItemId] = result.RemainingStamina });
                return result;
            }
            catch (IdempotentOperationConflictException)
            {
                SafeRollback(db);
                return StartError(Respones.EconomicOperationConflict, operationId, stageId);
            }
            catch (Exception exception)
            {
                SafeRollback(db);
                logger.Error(exception, $"Failed to start stage {stageId} for player {playerId}.");
                return StartError(exception is ItemRewardConfigurationException
                    ? Respones.StageConfigError : Respones.StageBattleFailed, operationId, stageId);
            }
        }

        public StageSettleResult Settle(long playerId, long battleId, int battleResult,
            int highestWave, int elapsedSeconds, string operationId)
        {
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(playerId);
            lock (lease.SyncRoot)
                return SettleLocked(playerId, battleId, battleResult, highestWave, elapsedSeconds, operationId);
        }

        private StageSettleResult SettleLocked(long playerId, long battleId, int battleResult,
            int highestWave, int elapsedSeconds, string operationId)
        {
            if (configuration == null)
                return SettleError(Respones.StageConfigError, operationId, battleId);
            using SqlSugarClient db = DBService.Instance.GetGameInstance();
            try
            {
                db.Ado.BeginTran();
                string hash = OperationRequestHasher.Compute(
                    "stage-settle", battleId, battleResult, highestWave, elapsedSeconds);
                StageSettleResult stored = StageBattleOperationRepository.Instance.TryBegin<StageSettleResult>(
                    db, playerId, operationId, 2, battleId, hash);
                if (stored != null) { db.Ado.CommitTran(); return stored; }

                Player_stage_battle battle = db.Ado.SqlQuery<Player_stage_battle>(
                    "SELECT * FROM player_stage_battle WHERE battle_id=@battleId FOR UPDATE", new { battleId })
                    .SingleOrDefault();
                StageSettleResult result;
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
                        db.Ado.ExecuteCommand("UPDATE player_stage_battle SET status=2 WHERE battle_id=@battleId", new { battleId });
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
                        .OrderBy(pair => pair.Key).Last().Value;
                    var rolled = new Dictionary<int, long>();
                    foreach (int dropId in dropIds)
                    {
                        foreach (var reward in GM_ItemMgr.Instance.RollConfiguredDrop(dropId))
                        {
                            rolled.TryGetValue(reward.Key, out long accumulated);
                            rolled[reward.Key] = checked(accumulated + reward.Value);
                        }
                    }
                    ItemGrantResult grant = GM_ItemMgr.Instance.GrantRewardsLocked(db, playerId, rolled);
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

                    Player player = db.Ado.SqlQuery<Player>(
                        "SELECT * FROM player WHERE id=@playerId FOR UPDATE", new { playerId }).Single();
                    int mainStage = player.mainStage;
                    if (cleared && !stage.IsNightmare)
                    {
                        mainStage = Math.Max(mainStage, configuration.GetNextNormal(stage.StageId));
                        db.Ado.ExecuteCommand("UPDATE player SET mainStage=@mainStage WHERE id=@playerId",
                            new { mainStage, playerId });
                    }
                    List<ChapterProgressSnapshot> progress = ReadProgress(db, playerId);
                    ChapterProgressSnapshot current = progress.Single(item => item.StageId == stage.StageId);
                    result = new StageSettleResult
                    {
                        Status = (int)Respones.OK,
                        OperationId = operationId,
                        BattleId = battleId,
                        BattleResult = battleResult,
                        HighestWave = highestWave,
                        Rewards = new Dictionary<int, long>(grant.Rewards),
                        InventoryChanges = new Dictionary<int, long>(grant.Quantities),
                        Progress = current,
                        UnlockedStageIds = configuration.GetUnlocked(progress, mainStage),
                        MainStage = mainStage
                    };
                    string snapshot = EconomicOperationPersistence.Serialize(result);
                    if (db.Ado.ExecuteCommand(
                        "UPDATE player_stage_battle SET status=1,battle_result=@battleResult,highest_wave=@wave,reward_json=@snapshot,settled_at=@now " +
                        "WHERE battle_id=@battleId AND status=0",
                        new SugarParameter("@battleResult", battleResult),
                        new SugarParameter("@wave", highestWave),
                        new SugarParameter("@snapshot", snapshot),
                        new SugarParameter("@now", now),
                        new SugarParameter("@battleId", battleId)) != 1)
                        throw new InvalidOperationException("Failed to settle stage battle.");
                }

                StageBattleOperationRepository.Instance.Complete(
                    db, playerId, operationId, battleId, result.Status, result);
                db.Ado.CommitTran();
                if (result.Status == (int)Respones.OK)
                {
                    GM_ItemMgr.Instance.SyncCommittedQuantities(playerId, result.InventoryChanges);
                    SyncCommittedChapterState(playerId, result.MainStage, result.Progress);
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
                SafeRollback(db);
                logger.Error(exception, $"Failed to settle stage battle {battleId} for player {playerId}.");
                return SettleError(exception is ItemRewardConfigurationException || exception is OverflowException
                    ? Respones.StageConfigError : Respones.StageBattleFailed, operationId, battleId);
            }
        }

        private static List<ChapterProgressSnapshot> ReadProgress(SqlSugarClient db, long playerId) =>
            db.Queryable<Player_chapter_progress>().Where(row => row.player_id == playerId).ToList()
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

            using SqlSugarClient db = DBService.Instance.GetGameInstance();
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

        private static StageSettleResult CopyOperationId(StageSettleResult source, string operationId) => new()
        {
            Status = source.Status,
            OperationId = operationId,
            BattleId = source.BattleId,
            BattleResult = source.BattleResult,
            HighestWave = source.HighestWave,
            Rewards = source.Rewards,
            InventoryChanges = source.InventoryChanges,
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
