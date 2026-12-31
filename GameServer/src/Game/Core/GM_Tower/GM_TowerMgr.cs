using Game.Core.GM_Config;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Battle;
using Game.Core.GM_ElementalReaction;
using Game.Core.GM_Item;
using Game.Core.GM_MailMessage;
using Game.Core.GM_Task;
using Game.Datas.DBEntities;
using Game.Datas.GMEntities;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Core.GM_Tower
{
    public sealed partial class GM_TowerMgr
    {
        public static GM_TowerMgr Instance { get; } = new();
        private static readonly TimeSpan BattleLifetime = TimeSpan.FromHours(2);
        private const int MinimumSettlementSeconds = 5;
        private const int InheritanceOffset = 50;
        private const byte TransitionNoMail = 0;
        private const byte TransitionPending = 1;
        private const byte TransitionSent = 2;
        private const int InheritanceMailSourceType = 100003;
        private const long InheritanceMailLifetimeSeconds = 30 * 86400L;
        private const string TowerActivityCode = "tower-season";
        private const int SeasonActivityType = 3;
        private const int RankRewardPending = 0;
        private const int RankRewardSending = 1;
        private const int RankRewardSent = 2;
        private const int RankRewardFailed = 3;
        private const long RankRewardMailLifetimeSeconds = 30 * 86400L;
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        private TowerConfiguration configuration
        { get => GM_ConfigMgr.Instance.Current.Tower; set => GM_ConfigMgr.Instance.Writable.Tower = value; }

        public TowerConfiguration Configuration => configuration;

        private GM_TowerMgr() { }

        public void Configure(TowerConfiguration value)
        {
            configuration = value ?? throw new ArgumentNullException(nameof(value));
        }

        internal TowerSeasonDefinition GetCurrentSeason(DateTime utcNow) =>
            configuration?.GetCurrentSeason(utcNow);

        public TowerSnapshotResult GetSnapshot(long playerId) => GetSnapshot(playerId, DateTime.UtcNow);

        internal TowerSnapshotResult GetSnapshot(long playerId, DateTime utcNow)
        {
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter()) return GetSnapshotLocked(playerId, GetCurrentSeason(utcNow));
        }

        // Called under the shop's player lock. Purchases still use the authoritative snapshot.
        internal int GetShopFloor(Player player, TowerSeasonDefinition season)
        {
            if (season == null || player.baseLevel < season.OpenLevel) return 0;
            var progress = GetCachedProgressForPlayerLocked(player, season);
            if (progress != null) return progress.HighestFloor;
            var entity = GM_EntityMgr.Instance.Get(player.id);
            if (entity?.uTower.previewSeason == season) return entity.uTower.previewFloor;

            int? previousId = configuration.GetPreviousSeason(season)?.SeasonId;
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            var row = DatabaseTimings.BeginSql(db).Ado.SqlQuery<ShopFloorRow>(
                "SELECT cur.highest_floor AS CurrentFloor, prev.highest_floor AS PreviousFloor, " +
                "t.id AS TransitionId FROM (SELECT @playerId AS player_id) p " +
                "LEFT JOIN player_tower_progress cur ON cur.player_id=p.player_id AND cur.season_id=@seasonId " +
                "LEFT JOIN player_tower_season_transition t ON t.player_id=p.player_id AND t.target_season_id=@seasonId " +
                "LEFT JOIN player_tower_progress prev ON prev.player_id=p.player_id AND prev.season_id=@previousId",
                new { playerId = player.id, seasonId = season.SeasonId, previousId }).Single();
            int floor = row.CurrentFloor > 0 || row.TransitionId.HasValue
                ? row.CurrentFloor : InheritedFloor(row.PreviousFloor);
            if (entity != null)
            {
                entity.uTower.previewSeason = season;
                entity.uTower.previewFloor = floor;
            }
            return floor;
        }

        private sealed class ShopFloorRow
        {
            public int CurrentFloor { get; set; }
            public int PreviousFloor { get; set; }
            public long? TransitionId { get; set; }
        }

        private int InheritedFloor(int previousFloor) =>
            Math.Min(configuration.MaxFloor, Math.Max(0, previousFloor - InheritanceOffset));

        // Profile reads and edits must not start a season or settle rewards.
        internal TowerProgressSnapshot GetCachedProgressForPlayerLocked(Player player, TowerSeasonDefinition season)
        {
            if (season == null || player.baseLevel < season.OpenLevel) return null;
            var entity = GM_EntityMgr.Instance.Get(player.id);
            return entity != null && entity.uTower.isLoaded && entity.uTower.seasonId == season.SeasonId
                ? entity.uTower.progress : null;
        }

        private TowerSnapshotResult GetSnapshotLocked(long playerId, TowerSeasonDefinition season)
        {
            try
            {
                if (season == null) return new TowerSnapshotResult { Status = (int)Respones.TowerSeasonClosed };
                var player = GetPlayer(playerId);
                if (player == null) return new TowerSnapshotResult { Status = (int)Respones.PlayerIsNotExist };
                if (player.baseLevel < season.OpenLevel)
                    return new TowerSnapshotResult { Status = (int)Respones.TowerLevelLocked };
                TowerProgressSnapshot cached = GetCachedProgressForPlayerLocked(player, season);
                if (cached != null)
                    return new TowerSnapshotResult { Status = (int)Respones.OK, Progress = cached };
                return new TowerSnapshotResult
                {
                    Status = (int)Respones.OK,
                    Progress = EnsureCurrentTowerSeasonLocked(player, season)
                };
            }
            catch (Exception error)
            {
                InvalidateComponent(playerId);
                logger.Error(error, $"Failed to query tower progress for player {playerId}.");
                return new TowerSnapshotResult { Status = (int)Respones.TowerOperationFailed };
            }
        }

        public TowerStartResult Start(long playerId, int floor, string operationId)
        {
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter()) return StartLocked(playerId, floor, operationId);
        }

        private TowerStartResult StartLocked(long playerId, int floor, string operationId)
        {
            DateTime utcNow = DateTime.UtcNow;
            TowerSeasonDefinition season = configuration?.GetCurrentSeason(utcNow);
            if (season == null) return StartError(Respones.TowerSeasonClosed, operationId, floor);
            if (!configuration.Stages.ContainsKey(floor))
                return StartError(Respones.TowerFloorNotFound, operationId, floor);
            Player currentPlayer = GetPlayer(playerId);
            if (currentPlayer == null) return StartError(Respones.PlayerIsNotExist, operationId, floor);
            if (currentPlayer.baseLevel < season.OpenLevel)
                return StartError(Respones.TowerLevelLocked, operationId, floor);
            try
            {
                if (GetCachedProgressForPlayerLocked(currentPlayer, season) == null ||
                    GM_EntityMgr.Instance.Get(playerId)?.uTower.retrySettlement == true)
                    EnsureCurrentTowerSeasonLocked(currentPlayer, season);
            }
            catch (Exception error)
            {
                InvalidateComponent(playerId);
                logger.Error(error, $"Failed to initialize tower season for player {playerId}.");
                return StartError(Respones.TowerOperationFailed, operationId, floor);
            }
            for (int attempt = 0; ; attempt++)
            {
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                try
                {
                    db.Ado.BeginTran();
                    string hash = OperationRequestHasher.Compute("tower-start", season.SeasonId, floor);
                    TowerStartResult stored = GM_BattleMgr.Instance.TryBegin<TowerStartResult>(db, playerId,
                        operationId, GM_BattleMgr.StartOperation, 0, hash);
                    if (stored != null) { db.Ado.CommitTran(); return stored; }

                    var player = LockBattlePlayer(db, playerId, season.SeasonId);
                    TowerStartResult result;
                    GM_TaskMgr.PendingProgress taskChanges = default;
                    if (player == null)
                        result = StartError(Respones.PlayerIsNotExist, operationId, floor);
                    else if (player.baseLevel < season.OpenLevel)
                        result = StartError(Respones.TowerLevelLocked, operationId, floor);
                    else
                    {
                        if (!player.HasProgress) EnsureProgressRow(db, playerId, season.SeasonId);
                        // Read the current progress under lock before looking up prior starts.
                        var locked = db.Ado.SqlQuery<Player_tower_progress, ActiveBattle>(
                            ProgressLockSql + "; SELECT battle_id FROM player_battle " +
                            "WHERE player_id=@playerId AND battle_type=2 AND status=0",
                            new { playerId, seasonId = season.SeasonId });
                        Player_tower_progress progress = locked.Item1.Single();
                        if (floor != progress.highest_floor + 1)
                            result = StartError(Respones.TowerFloorLocked, operationId, floor);
                        else
                        {
                            DateTime now = DateTime.UtcNow;
                            // The player lock serializes starts. Avoid a range UPDATE on an
                            // empty idx_battle_player interval before inserting the first battle.
                            foreach (var active in locked.Item2)
                                db.Ado.ExecuteCommand(
                                    "UPDATE player_battle SET status=3 WHERE battle_id=@activeId AND player_id=@playerId AND battle_type=2 AND status=0",
                                    new { activeId = active.battle_id, playerId });
                            long battleId = IdGenerator.GetNextId();
                            DateTime expires = now.Add(BattleLifetime);
                            if (db.Insertable(new Player_battle
                            {
                                battle_id = battleId,
                                player_id = playerId,
                                battle_type = GM_BattleMgr.TowerBattleType,
                                season_id = season.SeasonId,
                                stage_id = floor,
                                status = 0,
                                battle_result = 0,
                                highest_wave = 0,
                                stamina_item_id = 0,
                                stamina_cost = 0,
                                reward_json = null,
                                started_at = now,
                                settled_at = null,
                                expires_at = expires
                            }).ExecuteCommand() != 1)
                                throw new InvalidOperationException("Failed to create tower battle.");
                            if (GM_TaskMgr.Instance.TracksTaskType(28))
                                taskChanges = GM_TaskMgr.Instance.ApplyTaskProgressForPlayerLocked(db, player, now,
                                    new TaskProgressEvent(28, 1));
                            result = new TowerStartResult
                            {
                                Status = (int)Respones.OK,
                                OperationId = operationId,
                                BattleId = battleId,
                                Floor = floor,
                                SeasonId = season.SeasonId,
                                ExpiresAt = expires
                            };
                        }
                    }
                    GM_BattleMgr.Instance.Complete(db, playerId, operationId,
                        result.BattleId, result.Status, result);
                    db.Ado.CommitTran();
                    taskChanges.Publish(notifyClient: true);
                    return result;
                }
                catch (IdempotentOperationConflictException)
                {
                    SafeRollback(db);
                    return StartError(Respones.EconomicOperationConflict, operationId, floor);
                }
                catch (Exception error)
                {
                    if (DeadlockRetry.TryRollback(db, error, attempt)) continue;
                    SafeRollback(db);
                    InvalidateComponent(playerId);
                    logger.Error(error, $"Failed to start tower floor {floor} for player {playerId}.");
                    return StartError(Respones.TowerOperationFailed, operationId, floor);
                }
            }
        }

        public TowerSettleResult Settle(long playerId, long battleId, int battleResult,
            int highestWave, int elapsedSeconds, string operationId,
            IReadOnlyList<Game.Core.GM_MonsterAtlas.MonsterEncounter> encounters = null,
            IReadOnlyList<int> triggeredReactionIds = null)
        {
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter())
                return SettleLocked(playerId, battleId, battleResult, highestWave, elapsedSeconds, operationId,
                    encounters, triggeredReactionIds);
        }

        private TowerSettleResult SettleLocked(long playerId, long battleId, int battleResult,
            int highestWave, int elapsedSeconds, string operationId,
            IReadOnlyList<Game.Core.GM_MonsterAtlas.MonsterEncounter> encounters, IReadOnlyList<int> triggeredReactionIds)
        {
            string hash = Game.Core.GM_MonsterAtlas.MonsterAtlasSettlement.Hash(
                "tower-settle", battleId, battleResult, highestWave, elapsedSeconds, encounters);
            int[] reactionIds = ElementalReactionSettlement.Normalize(triggeredReactionIds);
            hash = ElementalReactionSettlement.AddToHash(hash, reactionIds);
            for (int attempt = 0; ; attempt++)
            {
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                ItemGrantResult grant = null;
                bool advanced = false;
                try
                {
                    db.Ado.BeginTran();
                    TowerSettleResult stored = GM_BattleMgr.Instance.TryBegin<TowerSettleResult>(db, playerId,
                        operationId, GM_BattleMgr.SettleOperation, battleId, hash);
                    if (stored != null) { db.Ado.CommitTran(); return stored; }

                    Player_battle battle = db.Ado.SqlQuery<Player_battle>(
                        "SELECT player_id,status,stage_id,season_id,started_at,expires_at,reward_json " +
                        "FROM player_battle WHERE battle_id=@battleId AND battle_type=2 FOR UPDATE",
                        new { battleId }).SingleOrDefault();
                    TowerSettleResult result;
                    DateTime? settledAt = null;
                    var reactions = ReactionUnlocks.Unchanged;
                    if (battle == null || battle.player_id != playerId)
                        result = SettleError(Respones.StageBattleNotFound, operationId, battleId);
                    else if (battle.status == 1)
                        result = CopyOperationId(
                            EconomicOperationPersistence.Deserialize<TowerSettleResult>(battle.reward_json), operationId);
                    else if (battle.status != 0 || battle.expires_at <= DateTime.UtcNow)
                    {
                        if (battle.status == 0)
                            db.Ado.ExecuteCommand(
                                "UPDATE player_battle SET status=2 WHERE battle_id=@battleId AND battle_type=2",
                                new { battleId });
                        result = SettleError(Respones.StageBattleExpired, operationId, battleId);
                    }
                    else if (configuration?.GetSeason(battle.season_id) is not TowerSeasonDefinition season ||
                             !configuration.Stages.TryGetValue(battle.stage_id, out TowerStageDefinition stage))
                        result = SettleError(Respones.TowerConfigError, operationId, battleId);
                    else if ((battleResult != 1 && battleResult != 2) || highestWave < 0 || highestWave > 20 ||
                             elapsedSeconds < MinimumSettlementSeconds ||
                             DateTime.UtcNow - battle.started_at < TimeSpan.FromSeconds(MinimumSettlementSeconds) ||
                             battleResult == 1 && highestWave != 20)
                        result = SettleError(Respones.StageSettlementInvalid, operationId, battleId);
                    else
                    {
                        // Keep the player-before-progress lock order in one round trip.
                        var locked = db.Ado.SqlQuery<Player, Player_tower_progress>(
                            "SELECT id FROM player WHERE id=@playerId FOR UPDATE; " + ProgressLockSql,
                            new { playerId, seasonId = battle.season_id });
                        if (locked.Item1.Count != 1) throw new InvalidOperationException("Player not found.");
                        var progress = locked.Item2.SingleOrDefault();
                        if (progress == null)
                        {
                            EnsureProgressRow(db, playerId, battle.season_id);
                            progress = LockProgress(db, playerId, battle.season_id);
                        }
                        var rewards = new Dictionary<int, long>();
                        var inventory = new Dictionary<int, long>();
                        DateTime now = DateTime.UtcNow;
                        if (battleResult == 1)
                        {
                            if (progress.highest_floor != battle.stage_id - 1)
                            {
                                result = SettleError(Respones.TowerFloorLocked, operationId, battleId);
                                CompleteAndCommit(result);
                                return result;
                            }
                            foreach (int dropId in stage.ClearDropIds)
                            foreach (KeyValuePair<int, long> reward in GM_ItemMgr.Instance.RollConfiguredDrop(dropId))
                            {
                                rewards.TryGetValue(reward.Key, out long accumulated);
                                rewards[reward.Key] = checked(accumulated + reward.Value);
                            }
                            grant = GM_ItemMgr.Instance.GrantRewardsLocked(db, playerId, rewards);
                            rewards = grant.Rewards;
                            inventory = new Dictionary<int, long>(grant.Quantities);
                            if (now < season.EndUtc)
                            {
                                int changed = db.Ado.ExecuteCommand(
                                    "UPDATE player_tower_progress SET highest_floor=@floor,highest_floor_reached_at=@now," +
                                    "version=version+1,updated_at=@now WHERE player_id=@playerId AND season_id=@seasonId AND highest_floor=@previous",
                                    new SugarParameter("@floor", battle.stage_id),
                                    new SugarParameter("@now", now),
                                    new SugarParameter("@playerId", playerId),
                                    new SugarParameter("@seasonId", battle.season_id),
                                    new SugarParameter("@previous", battle.stage_id - 1));
                                if (changed != 1) throw new InvalidOperationException("Tower progress update conflict.");
                                progress.highest_floor = battle.stage_id;
                                advanced = true;
                                progress.highest_floor_reached_at = now;
                                progress.version++;
                                progress.updated_at = now;
                            }
                        }
                        TowerProgressSnapshot snapshot = MapProgress(progress, season);
                        reactions = GM_ElementalReactionMgr.Instance.UnlockLocked(db, playerId, reactionIds, now);
                        result = new TowerSettleResult
                        {
                            Status = (int)Respones.OK,
                            OperationId = operationId,
                            BattleId = battleId,
                            BattleResult = battleResult,
                            HighestWave = highestWave,
                            NewlyUnlockedAtlasIds = Game.Core.GM_MonsterAtlas.GM_MonsterAtlasMgr.Instance.UnlockLocked(
                                db, playerId, 2, battle.stage_id, battleResult, highestWave, 20, encounters, now),
                            NewlyUnlockedReactionIds = reactions.NewIds,
                            Rewards = rewards,
                            GemInstances = grant?.GemInstances,
                            InventoryChanges = inventory,
                            Progress = snapshot
                        };
                        settledAt = now;
                    }

                    CompleteAndCommit(result);
                    if (advanced) PublishRank(playerId, result.Progress);
                    // A different operation ID can replay an old battle after later floors were cleared.
                    if (settledAt.HasValue && result.Status == (int)Respones.OK)
                    {
                        Game.Core.GM_MonsterAtlas.GM_MonsterAtlasMgr.SyncCommittedUnlocks(
                            playerId, result.NewlyUnlockedAtlasIds, settledAt.Value);
                        GM_ElementalReactionMgr.Instance.ApplyCommitted(playerId, reactions);
                        GM_ItemMgr.Instance.SyncCommittedGrant(playerId, grant, result.InventoryChanges);
                        if (result.Progress != null) SyncCommittedProgress(playerId, result.Progress);
                    }
                    return result;

                    void CompleteAndCommit(TowerSettleResult value)
                    {
                        if (settledAt.HasValue)
                            GM_BattleMgr.Instance.CompleteSettlement(db, playerId, operationId, battleId,
                                GM_BattleMgr.TowerBattleType, battleResult, highestWave, settledAt.Value,
                                value.Status, EconomicOperationPersistence.Serialize(value));
                        else
                            GM_BattleMgr.Instance.Complete(db, playerId, operationId, battleId, value.Status, value);
                        db.Ado.CommitTran();
                    }
                }
                catch (IdempotentOperationConflictException)
                {
                    SafeRollback(db);
                    return SettleError(Respones.EconomicOperationConflict, operationId, battleId);
                }
                catch (Exception error)
                {
                    if (DeadlockRetry.TryRollback(db, error, attempt)) continue;
                    SafeRollback(db);
                    if (reactionIds.Length > 0) GM_ElementalReactionMgr.Instance.Invalidate(playerId);
                    InvalidateComponent(playerId);
                    logger.Error(error, $"Failed to settle tower battle {battleId} for player {playerId}.");
                    return SettleError(Respones.TowerOperationFailed, operationId, battleId);
                }
            }
        }

        public TowerRankResult GetCurrentRank(long playerId, int limit = 10)
        {
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter()) return GetCurrentRankLocked(playerId, Math.Max(1, limit));
        }

        private TowerRankResult GetCurrentRankLocked(long playerId, int limit)
        {
            DateTime utcNow = DateTime.UtcNow;
            TowerSeasonDefinition season = configuration?.GetCurrentSeason(utcNow);
            if (season == null) return new TowerRankResult { Status = (int)Respones.TowerSeasonClosed };
            try
            {
                Player player = GetPlayer(playerId) ?? throw new InvalidOperationException("Player does not exist.");
                if (GetCachedProgressForPlayerLocked(player, season) == null)
                    EnsureCurrentTowerSeasonLocked(player, season);
                return ReadRedisRank(season, playerId, limit) ?? ReadSqlRank(season, playerId, limit);
            }
            catch (Exception error)
            {
                logger.Error(error, "Failed to query tower rank.");
                return new TowerRankResult { Status = (int)Respones.TowerOperationFailed, Season = season };
            }
        }

        private static TowerRankResult ReadSqlRank(TowerSeasonDefinition season, long playerId, int limit)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            TowerRankRow[] topRows = db.Ado.SqlQuery<TowerRankRow>(
                "SELECT p.id player_id,p.name,p.avatarId avatar_id,t.highest_floor,t.highest_floor_reached_at " +
                "FROM player_tower_progress t JOIN player p ON p.id=t.player_id " +
                "WHERE t.season_id=@seasonId AND t.highest_floor>0 " +
                "ORDER BY t.highest_floor DESC,t.highest_floor_reached_at ASC,t.player_id ASC LIMIT @limit",
                new SugarParameter("@seasonId", season.SeasonId),
                new SugarParameter("@limit", Math.Max(1, limit))).ToArray();
            long total = db.Ado.SqlQuery<long>(
                "SELECT COUNT(*) FROM player_tower_progress WHERE season_id=@seasonId AND highest_floor>0",
                new { seasonId = season.SeasonId }).Single();
            var entries = topRows.Select((row, index) => MapRank(row, index + 1L)).ToArray();
            TowerRankRow selfRow = db.Ado.SqlQuery<TowerRankRow>(
                "SELECT p.id player_id,p.name,p.avatarId avatar_id,t.highest_floor,t.highest_floor_reached_at " +
                "FROM player_tower_progress t JOIN player p ON p.id=t.player_id " +
                "WHERE t.season_id=@seasonId AND t.player_id=@playerId AND t.highest_floor>0",
                new { seasonId = season.SeasonId, playerId }).SingleOrDefault();
            TowerRankEntry self = null;
            if (selfRow != null)
            {
                long before = db.Ado.SqlQuery<long>(
                    "SELECT COUNT(*) FROM player_tower_progress WHERE season_id=@seasonId AND highest_floor>0 AND " +
                    "(highest_floor>@floor OR (highest_floor=@floor AND highest_floor_reached_at<@reached) OR " +
                    "(highest_floor=@floor AND highest_floor_reached_at=@reached AND player_id<@playerId))",
                    new SugarParameter("@seasonId", season.SeasonId),
                    new SugarParameter("@floor", selfRow.highest_floor),
                    new SugarParameter("@reached", selfRow.highest_floor_reached_at),
                    new SugarParameter("@playerId", playerId)).Single();
                self = MapRank(selfRow, before + 1);
            }
            return new TowerRankResult
            {
                Status = (int)Respones.OK,
                Season = season,
                TotalCount = total,
                Self = self,
                Top = entries
            };
        }

        internal TowerProgressSnapshot EnsureCurrentTowerSeason(long playerId, DateTime utcNow)
        {
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter())
            {
                TowerSeasonDefinition season = configuration?.GetCurrentSeason(utcNow) ??
                    throw new InvalidOperationException("Tower season is not open.");
                var player = GetPlayer(playerId) ?? throw new InvalidOperationException("Player does not exist.");
                return EnsureCurrentTowerSeasonLocked(player, season);
            }
        }

        private TowerProgressSnapshot EnsureCurrentTowerSeasonLocked(
            Player player, TowerSeasonDefinition season)
        {
            long playerId = player.id;
            var cached = GetCachedProgressForPlayerLocked(player, season);
            if (cached != null && GM_EntityMgr.Instance.Get(playerId)?.uTower.retrySettlement == false)
                return cached;
            Player_tower_season_transition transition;
            Player_tower_progress progress;
            List<Rank_settlement> pendingRankRewards;
            bool inherited = false;
            using (var dbLease = DBService.Instance.RentGame())
            {
                var db = dbLease.Client;
                try
                {
                    db.Ado.BeginTran();
                    // An inserted row is already exclusively locked by this transaction.
                    // A duplicate still needs a current locking read, even under REPEATABLE READ.
                    progress = EnsureProgressRow(db, playerId, season.SeasonId) == 1
                        ? new Player_tower_progress { player_id = playerId, season_id = season.SeasonId }
                        : LockProgress(db, playerId, season.SeasonId);
                    // The locked progress row serializes transition creation for this player and season.
                    transition = DatabaseTimings.BeginSql(db).Ado.SqlQuery<Player_tower_season_transition>(
                        "SELECT * FROM player_tower_season_transition " +
                        "WHERE player_id=@playerId AND target_season_id=@seasonId",
                        new { playerId, seasonId = season.SeasonId }).SingleOrDefault();
                    TowerSeasonDefinition previousSeason = null;
                    Player_tower_progress previousProgress = null;
                    bool firstTransition = transition == null;
                    if (firstTransition)
                    {
                        previousSeason = configuration.GetPreviousSeason(season);
                        previousProgress = previousSeason == null ? null :
                            DatabaseTimings.BeginSql(db).Ado.SqlQuery<Player_tower_progress>(
                                "SELECT * FROM player_tower_progress " +
                                "WHERE player_id=@playerId AND season_id=@seasonId FOR UPDATE",
                                new { playerId, seasonId = previousSeason.SeasonId }).SingleOrDefault();
                        int sourceHighestFloor = previousProgress?.highest_floor ?? 0;
                        // A non-zero target-season row predating this feature has already granted
                        // real clear rewards. Preserve it and avoid retroactive duplicate mail.
                        bool existingProgress = progress.highest_floor > 0;
                        int inheritedFloor = existingProgress ? 0 : InheritedFloor(sourceHighestFloor);
                        Dictionary<int, long> rewards = inheritedFloor > 0
                            ? RollInheritanceRewards(inheritedFloor)
                            : new Dictionary<int, long>();
                        if (rewards.Count > 256)
                            throw new InvalidOperationException(
                                "Tower inheritance reward snapshot exceeds 256 item types.");
                        DateTime now = DateTime.UtcNow;
                        if (inheritedFloor > 0)
                        {
                            int changed = db.Ado.ExecuteCommand(
                                "UPDATE player_tower_progress SET highest_floor=@floor," +
                                "highest_floor_reached_at=@reachedAt,version=version+1,updated_at=@now " +
                                "WHERE player_id=@playerId AND season_id=@seasonId AND highest_floor=0",
                                new SugarParameter("@floor", inheritedFloor),
                                new SugarParameter("@reachedAt", season.StartUtc),
                                new SugarParameter("@now", now),
                                new SugarParameter("@playerId", playerId),
                                new SugarParameter("@seasonId", season.SeasonId));
                            if (changed != 1)
                                throw new InvalidOperationException("Tower inheritance progress update conflict.");
                            progress.highest_floor = inheritedFloor;
                            inherited = true;
                            progress.highest_floor_reached_at = season.StartUtc;
                            progress.version++;
                            progress.updated_at = now;
                        }
                        transition = new Player_tower_season_transition
                        {
                            id = IdGenerator.GetNextId(),
                            player_id = playerId,
                            source_season_id = previousSeason?.SeasonId,
                            target_season_id = season.SeasonId,
                            source_highest_floor = sourceHighestFloor,
                            inherited_floor = inheritedFloor,
                            reward_snapshot = rewards.Count == 0 ? null :
                                EconomicOperationPersistence.Serialize(rewards),
                            mail_status = rewards.Count == 0 ? TransitionNoMail : TransitionPending,
                            mail_id = null,
                            created_at = now,
                            updated_at = now
                        };
                        if (db.Insertable(transition).ExecuteCommand() != 1)
                            throw new InvalidOperationException("Failed to create tower season transition.");
                    }
                    // Unknown creation times and returning players must still check older seasons.
                    bool newPlayer = firstTransition && previousProgress == null && progress.highest_floor == 0 &&
                        player.createTime > 0 && player.createTime >= ToUnix(season.StartUtc);
                    pendingRankRewards = newPlayer ? new() :
                        EnsureRankSettlementsLocked(db, playerId, season, previousSeason, previousProgress);
                    db.Ado.CommitTran();
                }
                catch
                {
                    SafeRollback(db);
                    throw;
                }
            }

            TowerProgressSnapshot snapshot = MapProgress(progress, season);
            if (inherited) PublishRank(playerId, snapshot);
            SyncCommittedProgress(playerId, snapshot);
            bool retry = false;
            foreach (Rank_settlement rankReward in pendingRankRewards)
                retry |= !TrySendRankRewardMail(rankReward);
            if (transition.mail_status == TransitionPending)
                retry |= !TrySendInheritanceMail(transition);
            var online = GM_EntityMgr.Instance.Get(playerId);
            if (online != null && online.uTower.seasonId == season.SeasonId)
                online.uTower.retrySettlement = retry;
            return snapshot;
        }

        // Activity identities are stable across updates to names and dates. Publish only
        // after startup upserts succeed. A newly published season can fall back to SQL.
        private volatile IReadOnlyDictionary<int, long> seasonActivityIds = new Dictionary<int, long>();

        internal void EnsureSeasonActivities()
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            DateTime now = DateTime.UtcNow;
            foreach (TowerSeasonDefinition season in configuration.Seasons)
            {
                int status = now < season.StartUtc ? 0 : now < season.EndUtc ? 1 : 2;
                db.Ado.ExecuteCommand(
                    "INSERT INTO activity(activity_code,activity_type,rank_type,period_code,name," +
                    "start_time,end_time,settle_time,status,frozen_time,settled_time,reward_finished_time,version) " +
                    "VALUES(@code,@activityType,@rankType,@period,@name,@start,@end,@end,@status,0,0,0,0) " +
                    "ON DUPLICATE KEY UPDATE activity_type=VALUES(activity_type),rank_type=VALUES(rank_type)," +
                    "name=VALUES(name),start_time=VALUES(start_time),end_time=VALUES(end_time)," +
                    "settle_time=VALUES(settle_time),status=IF(status>=3,status,VALUES(status))",
                    new SugarParameter("@code", TowerActivityCode),
                    new SugarParameter("@activityType", SeasonActivityType),
                    new SugarParameter("@rankType", (int)RankType.TowerSeason),
                    new SugarParameter("@period", season.SeasonId.ToString()),
                    new SugarParameter("@name", season.Name),
                    new SugarParameter("@start", ToUnix(season.StartUtc)),
                    new SugarParameter("@end", ToUnix(season.EndUtc)),
                    new SugarParameter("@status", status));
            }
            var ids = db.Ado.SqlQuery<Activity>(
                "SELECT id,period_code FROM activity WHERE activity_code=@code", new { code = TowerActivityCode })
                .ToDictionary(row => row.period_code, row => row.id);
            seasonActivityIds = configuration.Seasons.ToDictionary(
                season => season.SeasonId, season => ids[season.SeasonId.ToString()]);
        }

        private List<Rank_settlement> EnsureRankSettlementsLocked(
            SqlSugarClient db, long playerId, TowerSeasonDefinition currentSeason,
            TowerSeasonDefinition lockedSeason, Player_tower_progress lockedProgress)
        {
            var pending = new List<Rank_settlement>();
            foreach (TowerSeasonDefinition endedSeason in configuration.Seasons
                         .Where(value => value.EndUtc <= currentSeason.StartUtc))
            {
                if (!seasonActivityIds.TryGetValue(endedSeason.SeasonId, out long activityId))
                    activityId = db.Ado.SqlQuery<long>(
                        "SELECT id FROM activity WHERE activity_code=@code AND period_code=@period",
                        new { code = TowerActivityCode, period = endedSeason.SeasonId.ToString() }).Single();
                Rank_settlement settlement = db.Ado.SqlQuery<Rank_settlement>(
                    "SELECT * FROM rank_settlement WHERE activity_id=@activityId AND player_id=@playerId FOR UPDATE",
                    new { activityId, playerId }).SingleOrDefault();
                if (settlement == null)
                {
                    Player_tower_progress progress = endedSeason.SeasonId == lockedSeason?.SeasonId
                        ? lockedProgress : DatabaseTimings.BeginSql(db).Ado.SqlQuery<Player_tower_progress>(
                        ProgressLockSql,
                        new { playerId, seasonId = endedSeason.SeasonId }).SingleOrDefault();
                    if (progress == null || progress.highest_floor <= 0) continue;
                    if (!progress.highest_floor_reached_at.HasValue)
                        throw new InvalidOperationException(
                            $"Tower season {endedSeason.SeasonId} progress has no reached time for player {playerId}.");
                    long preceding = db.Ado.SqlQuery<long>(
                        "SELECT COUNT(*) FROM player_tower_progress WHERE season_id=@seasonId AND highest_floor>0 AND " +
                        "(highest_floor>@floor OR (highest_floor=@floor AND highest_floor_reached_at<@reached) OR " +
                        "(highest_floor=@floor AND highest_floor_reached_at=@reached AND player_id<@playerId))",
                        new SugarParameter("@seasonId", endedSeason.SeasonId),
                        new SugarParameter("@floor", progress.highest_floor),
                        new SugarParameter("@reached", progress.highest_floor_reached_at.Value),
                        new SugarParameter("@playerId", playerId)).Single();
                    int rank = checked((int)(preceding + 1));
                    TowerRankRewardDefinition reward = configuration.GetRankReward(endedSeason.SeasonId, rank) ??
                        throw new InvalidOperationException(
                            $"Tower season {endedSeason.SeasonId} has no rank reward for rank {rank}.");
                    settlement = new Rank_settlement
                    {
                        activity_id = activityId,
                        player_id = playerId,
                        rank_no = rank,
                        score = progress.highest_floor,
                        reward_snapshot = EconomicOperationPersistence.Serialize(reward.Rewards),
                        reward_status = RankRewardPending,
                        mail_id = 0,
                        settled_time = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                        reward_attempts = 0,
                        reward_error = null
                    };
                    settlement.id = db.Insertable(settlement).ExecuteReturnBigIdentity();
                    if (settlement.id <= 0)
                        throw new InvalidOperationException("Failed to create tower rank settlement.");
                }
                else if (string.IsNullOrWhiteSpace(settlement.reward_snapshot))
                {
                    TowerRankRewardDefinition reward =
                        configuration.GetRankReward(endedSeason.SeasonId, settlement.rank_no) ??
                        throw new InvalidOperationException(
                            $"Tower season {endedSeason.SeasonId} has no rank reward for rank {settlement.rank_no}.");
                    settlement.reward_snapshot = EconomicOperationPersistence.Serialize(reward.Rewards);
                    if (db.Ado.ExecuteCommand(
                        "UPDATE rank_settlement SET reward_snapshot=@snapshot WHERE id=@id AND reward_snapshot IS NULL",
                        new SugarParameter("@snapshot", settlement.reward_snapshot),
                        new SugarParameter("@id", settlement.id)) != 1)
                        throw new InvalidOperationException("Failed to backfill tower rank reward snapshot.");
                }
                if (settlement.reward_status is RankRewardPending or RankRewardSending)
                    pending.Add(settlement);
            }
            return pending;
        }

        private bool TrySendRankRewardMail(Rank_settlement settlement)
        {
            try
            {
                using (var dbLease = DBService.Instance.RentGame())
                {
                    int changed = dbLease.Client.Ado.ExecuteCommand(
                        "UPDATE rank_settlement SET reward_status=@sending,reward_attempts=reward_attempts+1," +
                        "reward_error=NULL WHERE id=@id AND reward_status IN (@pending,@sending)",
                        new SugarParameter("@sending", RankRewardSending),
                        new SugarParameter("@id", settlement.id),
                        new SugarParameter("@pending", RankRewardPending));
                    if (changed != 1) return false;
                }

                Dictionary<int, long> rewards =
                    EconomicOperationPersistence.Deserialize<Dictionary<int, long>>(
                        settlement.reward_snapshot);
                if (rewards.Count == 0)
                    throw new InvalidOperationException("Pending tower rank mail has no rewards.");
                Activity activity;
                using (var dbLease = DBService.Instance.RentGame())
                    activity = dbLease.Client.Ado.SqlQuery<Activity>(
                        "SELECT * FROM activity WHERE id=@id", new { id = settlement.activity_id }).SingleOrDefault();
                if (activity == null)
                    throw new InvalidOperationException("Tower rank activity does not exist.");
                MailResult result = GM_MailMsgMgr.Instance.Send(new MailSendCommand
                {
                    PlayerId = settlement.player_id,
                    MailType = 1,
                    Title = "爬塔赛季排名奖励",
                    Body = $"你在“{activity.name}”中获得第 {settlement.rank_no} 名，请领取排名奖励。",
                    LifetimeSeconds = RankRewardMailLifetimeSeconds,
                    SourceType = (int)RankType.TowerSeason,
                    SourceKey = $"tower-rank:{activity.period_code}",
                    Rewards = rewards.OrderBy(pair => pair.Key).Select(pair => new MailReward
                    {
                        ItemId = pair.Key,
                        Quantity = pair.Value
                    }).ToArray()
                });
                bool success = result.Status == MailStatus.Success;
                bool permanent = result.Status is MailStatus.Invalid or MailStatus.InvalidReward or MailStatus.SourceConflict;
                int recorded;
                using (var dbLease = DBService.Instance.RentGame())
                    recorded = dbLease.Client.Ado.ExecuteCommand(
                        "UPDATE rank_settlement SET reward_status=@status,mail_id=@mailId,reward_error=@error " +
                        "WHERE id=@id AND reward_status=@sending",
                        new SugarParameter("@status", success ? RankRewardSent :
                            permanent ? RankRewardFailed : RankRewardPending),
                        new SugarParameter("@mailId", success ? result.MailId : 0),
                        new SugarParameter("@error", success ? null : result.Status.ToString()),
                        new SugarParameter("@id", settlement.id),
                        new SugarParameter("@sending", RankRewardSending));
                if (!success)
                    logger.Error(
                        $"Tower rank mail failed for player {settlement.player_id}: {result.Status}.");
                return recorded == 1 && (success || permanent);
            }
            catch (Exception error)
            {
                try
                {
                    using var dbLease = DBService.Instance.RentGame();
                    var db = dbLease.Client;
                    db.Ado.ExecuteCommand(
                            "UPDATE rank_settlement SET reward_status=@pending,reward_error=@error " +
                            "WHERE id=@id AND reward_status=@sending",
                            new SugarParameter("@pending", RankRewardPending),
                            new SugarParameter("@error", Truncate(error.Message, 512)),
                            new SugarParameter("@id", settlement.id),
                            new SugarParameter("@sending", RankRewardSending));
                }
                catch (Exception updateError)
                {
                    logger.Error(updateError,
                        $"Failed to reset tower rank mail state {settlement.id}.");
                }
                logger.Error(error,
                    $"Failed to deliver tower rank mail for player {settlement.player_id}.");
                return false;
            }
        }

        private Dictionary<int, long> RollInheritanceRewards(int inheritedFloor)
        {
            var rewards = new Dictionary<int, long>();
            for (int floor = 1; floor <= inheritedFloor; floor++)
            {
                if (!configuration.Stages.TryGetValue(floor, out TowerStageDefinition stage) ||
                    stage.ClearDropIds.Count == 0)
                    throw new InvalidOperationException($"Tower floor {floor} has no clear reward.");
                foreach (int dropId in stage.ClearDropIds)
                foreach (KeyValuePair<int, long> reward in GM_ItemMgr.Instance.RollConfiguredDrop(dropId))
                {
                    rewards.TryGetValue(reward.Key, out long accumulated);
                    rewards[reward.Key] = checked(accumulated + reward.Value);
                }
            }
            return rewards;
        }

        private bool TrySendInheritanceMail(Player_tower_season_transition transition)
        {
            try
            {
                Dictionary<int, long> rewards =
                    EconomicOperationPersistence.Deserialize<Dictionary<int, long>>(
                        transition.reward_snapshot);
                if (rewards.Count == 0)
                    throw new InvalidOperationException("Pending tower inheritance mail has no rewards.");
                MailResult result = GM_MailMsgMgr.Instance.Send(new MailSendCommand
                {
                    PlayerId = transition.player_id,
                    MailType = 1,
                    Title = "爬塔赛季继承奖励",
                    Body = $"新赛季已继承至第 {transition.inherited_floor} 层，附件为第 1～{transition.inherited_floor} 层累计通关奖励。",
                    LifetimeSeconds = InheritanceMailLifetimeSeconds,
                    SourceType = InheritanceMailSourceType,
                    SourceKey = $"tower-inherit:{transition.source_season_id ?? 0}:{transition.target_season_id}",
                    Rewards = rewards.OrderBy(pair => pair.Key).Select(pair => new Game.Core.GM_MailMessage.MailReward
                    {
                        ItemId = pair.Key,
                        Quantity = pair.Value
                    }).ToArray()
                });
                if (result.Status != MailStatus.Success)
                {
                    logger.Error($"Tower inheritance mail failed for player {transition.player_id}: {result.Status}.");
                    return false;
                }
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                return db.Ado.ExecuteCommand(
                    "UPDATE player_tower_season_transition SET mail_status=@sent,mail_id=@mailId," +
                    "updated_at=UTC_TIMESTAMP(6) WHERE id=@id AND mail_status=@pending",
                    new SugarParameter("@sent", TransitionSent),
                    new SugarParameter("@mailId", result.MailId),
                    new SugarParameter("@id", transition.id),
                    new SugarParameter("@pending", TransitionPending)) == 1;
            }
            catch (Exception error)
            {
                logger.Error(error,
                    $"Failed to deliver tower inheritance mail for player {transition.player_id}.");
                return false;
            }
        }

        private TowerProgressSnapshot MapProgress(Player_tower_progress row, TowerSeasonDefinition season) => new()
        {
            SeasonId = season.SeasonId,
            SeasonName = season.Name,
            SeasonStartUtc = season.StartUtc,
            SeasonEndUtc = season.EndUtc,
            HighestFloor = row.highest_floor,
            NextFloor = Math.Min(configuration.MaxFloor + 1, row.highest_floor + 1),
            MaxFloor = configuration.MaxFloor,
            HighestFloorReachedAt = row.highest_floor_reached_at
        };

        private sealed class BattlePlayer : Player
        {
            public bool HasProgress { get; set; }
        }

        // The existence check only skips redundant initialization. LockProgress reads the current row.
        private static BattlePlayer LockBattlePlayer(SqlSugarClient db, long playerId, int seasonId) =>
            db.Ado.SqlQuery<BattlePlayer>(
                "SELECT id,baseLevel,createTime, EXISTS(SELECT 1 FROM player_tower_progress " +
                "WHERE player_id=@playerId AND season_id=@seasonId) AS HasProgress " +
                "FROM player WHERE id=@playerId FOR UPDATE", new { playerId, seasonId }).SingleOrDefault();

        private static int EnsureProgressRow(SqlSugarClient db, long playerId, int seasonId) =>
            DatabaseTimings.BeginSql(db).Ado.ExecuteCommand(
                "INSERT IGNORE INTO player_tower_progress(player_id,season_id,highest_floor,version,created_at,updated_at) " +
                "VALUES(@playerId,@seasonId,0,0,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6))",
                new { playerId, seasonId });

        private sealed class ActiveBattle
        {
            public long battle_id { get; set; }
        }

        private const string ProgressLockSql =
            "SELECT * FROM player_tower_progress WHERE player_id=@playerId AND season_id=@seasonId FOR UPDATE";

        private static Player_tower_progress LockProgress(SqlSugarClient db, long playerId, int seasonId) =>
            DatabaseTimings.BeginSql(db).Ado.SqlQuery<Player_tower_progress>(
                "SELECT * FROM player_tower_progress WHERE player_id=@playerId AND season_id=@seasonId FOR UPDATE",
                new { playerId, seasonId }).Single();

        private static Player GetPlayer(long playerId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            return entity?.uPlayer.playerInfo?.id == playerId
                ? entity.uPlayer.playerInfo
                : GM_AccountEntityMgr.Instance.GetPlayerById(playerId);
        }

        private static void SyncCommittedProgress(long playerId, TowerProgressSnapshot progress)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity == null) return;
            entity.uTower.isLoaded = true;
            entity.uTower.seasonId = progress.SeasonId;
            entity.uTower.progress = progress;
            entity.uTower.previewSeason = null;
        }

        private static void InvalidateComponent(long playerId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null) TowerComponent.Invalidate(entity);
        }

        private static TowerStartResult StartError(Respones status, string operationId, int floor) => new()
        {
            Status = (int)status,
            OperationId = operationId,
            Floor = floor
        };

        private static TowerSettleResult SettleError(Respones status, string operationId, long battleId) => new()
        {
            Status = (int)status,
            OperationId = operationId,
            BattleId = battleId
        };

        private static TowerSettleResult CopyOperationId(TowerSettleResult value, string operationId) =>
            value == null ? SettleError(Respones.TowerOperationFailed, operationId, 0) : new TowerSettleResult
            {
                Status = value.Status,
                OperationId = operationId,
                BattleId = value.BattleId,
                BattleResult = value.BattleResult,
                HighestWave = value.HighestWave,
                Rewards = value.Rewards,
                InventoryChanges = value.InventoryChanges,
                GemInstances = value.GemInstances,
                NewlyUnlockedAtlasIds = value.NewlyUnlockedAtlasIds,
                NewlyUnlockedReactionIds = value.NewlyUnlockedReactionIds,
                Progress = value.Progress
            };

        private static TowerRankEntry MapRank(TowerRankRow row, long rank) => new()
        {
            PlayerId = row.player_id,
            Name = row.name ?? string.Empty,
            AvatarId = row.avatar_id,
            HighestFloor = row.highest_floor,
            ReachedAtUtc = row.highest_floor_reached_at,
            Rank = rank
        };

        private static long ToUnix(DateTime value) =>
            new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)).ToUnixTimeSeconds();

        private static string Truncate(string value, int maxLength) =>
            string.IsNullOrEmpty(value) || value.Length <= maxLength
                ? value
                : value[..maxLength];

        private static void SafeRollback(SqlSugarClient db)
        {
            try { db.Ado.RollbackTran(); } catch { }
        }

        internal sealed class TowerRankRow
        {
            public long player_id { get; set; }
            public string name { get; set; }
            public int avatar_id { get; set; }
            public int highest_floor { get; set; }
            public DateTime highest_floor_reached_at { get; set; }
        }

        // Never run season settlement or retry mail during inspection.
        internal List<Player_tower_progress> ReadForAdmin(long id, int offset, int limit)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            var rows = db.Queryable<Player_tower_progress>().Where(t => t.player_id == id)
                .OrderBy("season_id DESC").Skip(offset).Take(limit).ToList();
            var entity = GM_EntityMgr.Instance.Get(id);
            var cached = entity?.uTower.isLoaded == true ? entity.uTower.progress : null;
            var row = rows.Find(r => r.season_id == cached?.SeasonId);
            if (row != null)
            {
                row.highest_floor = cached.HighestFloor;
                row.highest_floor_reached_at = cached.HighestFloorReachedAt;
            }
            return rows;
        }

        internal List<Player_tower_season_transition> ReadTransitionsForAdmin(long id, int offset, int limit)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            return db.Queryable<Player_tower_season_transition>().Where(t => t.player_id == id)
                .OrderBy("target_season_id DESC").Skip(offset).Take(limit).ToList();
        }
    }
}
