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

namespace Game.Core.GM_Tower
{
    public sealed class GM_TowerMgr
    {
        public static GM_TowerMgr Instance { get; } = new();
        private static readonly TimeSpan BattleLifetime = TimeSpan.FromHours(2);
        private const int MinimumSettlementSeconds = 5;
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        private TowerConfiguration configuration;

        private GM_TowerMgr() { }

        public void Configure(TowerConfiguration value) =>
            configuration = value ?? throw new ArgumentNullException(nameof(value));

        internal TowerSeasonDefinition GetCurrentSeason(DateTime utcNow) =>
            configuration?.GetCurrentSeason(utcNow);

        public TowerSnapshotResult GetSnapshot(long playerId) => GetSnapshot(playerId, DateTime.UtcNow);

        internal TowerSnapshotResult GetSnapshot(long playerId, DateTime utcNow)
        {
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(playerId);
            lock (lease.SyncRoot) return GetSnapshotLocked(playerId, utcNow);
        }

        private TowerSnapshotResult GetSnapshotLocked(long playerId, DateTime utcNow)
        {
            try
            {
                TowerSeasonDefinition season = GetCurrentSeason(utcNow);
                if (season == null) return new TowerSnapshotResult { Status = (int)Respones.TowerSeasonClosed };
                Player player = GetPlayer(playerId);
                if (player == null) return new TowerSnapshotResult { Status = (int)Respones.PlayerIsNotExist };
                if (player.baseLevel < season.OpenLevel)
                    return new TowerSnapshotResult { Status = (int)Respones.TowerLevelLocked };
                return new TowerSnapshotResult
                {
                    Status = (int)Respones.OK,
                    Progress = GetProgress(playerId, season, true)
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
            lock (lease.SyncRoot) return StartLocked(playerId, floor, operationId);
        }

        private TowerStartResult StartLocked(long playerId, int floor, string operationId)
        {
            TowerSeasonDefinition season = configuration?.GetCurrentSeason(DateTime.UtcNow);
            if (season == null) return StartError(Respones.TowerSeasonClosed, operationId, floor);
            if (!configuration.Stages.ContainsKey(floor))
                return StartError(Respones.TowerFloorNotFound, operationId, floor);
            using SqlSugarClient db = DBService.Instance.GetGameInstance();
            try
            {
                db.Ado.BeginTran();
                string hash = OperationRequestHasher.Compute("tower-start", season.SeasonId, floor);
                TowerStartResult stored = GM_BattleMgr.Instance.TryBegin<TowerStartResult>(db, playerId,
                    operationId, GM_BattleMgr.StartOperation, 0, hash);
                if (stored != null) { db.Ado.CommitTran(); return stored; }

                Player player = db.Ado.SqlQuery<Player>("SELECT * FROM player WHERE id=@playerId FOR UPDATE",
                    new { playerId }).SingleOrDefault();
                TowerStartResult result;
                if (player == null)
                    result = StartError(Respones.PlayerIsNotExist, operationId, floor);
                else if (player.baseLevel < season.OpenLevel)
                    result = StartError(Respones.TowerLevelLocked, operationId, floor);
                else
                {
                    EnsureProgressRow(db, playerId, season.SeasonId);
                    Player_tower_progress progress = LockProgress(db, playerId, season.SeasonId);
                    if (floor != progress.highest_floor + 1)
                        result = StartError(Respones.TowerFloorLocked, operationId, floor);
                    else
                    {
                        DateTime now = DateTime.UtcNow;
                        db.Ado.ExecuteCommand(
                            "UPDATE player_battle SET status=3 WHERE player_id=@playerId AND battle_type=2 AND status=0",
                            new { playerId });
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
                return result;
            }
            catch (IdempotentOperationConflictException)
            {
                SafeRollback(db);
                return StartError(Respones.EconomicOperationConflict, operationId, floor);
            }
            catch (Exception error)
            {
                SafeRollback(db);
                InvalidateComponent(playerId);
                logger.Error(error, $"Failed to start tower floor {floor} for player {playerId}.");
                return StartError(Respones.TowerOperationFailed, operationId, floor);
            }
        }

        public TowerSettleResult Settle(long playerId, long battleId, int battleResult,
            int highestWave, int elapsedSeconds, string operationId)
        {
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(playerId);
            lock (lease.SyncRoot)
                return SettleLocked(playerId, battleId, battleResult, highestWave, elapsedSeconds, operationId);
        }

        private TowerSettleResult SettleLocked(long playerId, long battleId, int battleResult,
            int highestWave, int elapsedSeconds, string operationId)
        {
            using SqlSugarClient db = DBService.Instance.GetGameInstance();
            try
            {
                db.Ado.BeginTran();
                string hash = OperationRequestHasher.Compute(
                    "tower-settle", battleId, battleResult, highestWave, elapsedSeconds);
                TowerSettleResult stored = GM_BattleMgr.Instance.TryBegin<TowerSettleResult>(db, playerId,
                    operationId, GM_BattleMgr.SettleOperation, battleId, hash);
                if (stored != null) { db.Ado.CommitTran(); return stored; }

                Player_battle battle = db.Ado.SqlQuery<Player_battle>(
                    "SELECT * FROM player_battle WHERE battle_id=@battleId AND battle_type=2 FOR UPDATE",
                    new { battleId }).SingleOrDefault();
                TowerSettleResult result;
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
                    EnsureProgressRow(db, playerId, battle.season_id);
                    Player_tower_progress progress = LockProgress(db, playerId, battle.season_id);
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
                        ItemGrantResult grant = GM_ItemMgr.Instance.GrantRewardsLocked(db, playerId, rewards);
                        inventory = new Dictionary<int, long>(grant.Quantities);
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
                        progress.highest_floor_reached_at = now;
                        progress.version++;
                        progress.updated_at = now;
                    }
                    TowerProgressSnapshot snapshot = MapProgress(progress, season);
                    result = new TowerSettleResult
                    {
                        Status = (int)Respones.OK,
                        OperationId = operationId,
                        BattleId = battleId,
                        BattleResult = battleResult,
                        HighestWave = highestWave,
                        Rewards = rewards,
                        InventoryChanges = inventory,
                        Progress = snapshot
                    };
                    string response = EconomicOperationPersistence.Serialize(result);
                    if (db.Ado.ExecuteCommand(
                        "UPDATE player_battle SET status=1,battle_result=@battleResult,highest_wave=@wave," +
                        "reward_json=@response,settled_at=@now WHERE battle_id=@battleId AND battle_type=2 AND status=0",
                        new SugarParameter("@battleResult", battleResult),
                        new SugarParameter("@wave", highestWave),
                        new SugarParameter("@response", response),
                        new SugarParameter("@now", now),
                        new SugarParameter("@battleId", battleId)) != 1)
                        throw new InvalidOperationException("Failed to settle tower battle.");
                }

                CompleteAndCommit(result);
                if (result.Status == (int)Respones.OK)
                {
                    GM_ItemMgr.Instance.SyncCommittedQuantities(playerId, result.InventoryChanges);
                    if (result.Progress != null) SyncCommittedProgress(playerId, result.Progress);
                }
                return result;

                void CompleteAndCommit(TowerSettleResult value)
                {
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
                SafeRollback(db);
                InvalidateComponent(playerId);
                logger.Error(error, $"Failed to settle tower battle {battleId} for player {playerId}.");
                return SettleError(Respones.TowerOperationFailed, operationId, battleId);
            }
        }

        public TowerRankResult GetCurrentRank(long playerId, int limit = 10)
        {
            TowerSeasonDefinition season = configuration?.GetCurrentSeason(DateTime.UtcNow);
            if (season == null) return new TowerRankResult { Status = (int)Respones.TowerSeasonClosed };
            using SqlSugarClient db = DBService.Instance.GetGameInstance();
            try
            {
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
            catch (Exception error)
            {
                logger.Error(error, "Failed to query tower rank.");
                return new TowerRankResult { Status = (int)Respones.TowerOperationFailed, Season = season };
            }
        }

        private TowerProgressSnapshot GetProgress(long playerId, TowerSeasonDefinition season, bool create)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null && entity.uTower.isLoaded && entity.uTower.seasonId == season.SeasonId)
                return entity.uTower.progress;
            using SqlSugarClient db = DBService.Instance.GetGameInstance();
            if (create) EnsureProgressRow(db, playerId, season.SeasonId);
            Player_tower_progress row = db.Queryable<Player_tower_progress>()
                .Where(value => value.player_id == playerId && value.season_id == season.SeasonId)
                .Single();
            TowerProgressSnapshot snapshot = MapProgress(row, season);
            if (entity != null)
            {
                entity.uTower.isLoaded = true;
                entity.uTower.seasonId = season.SeasonId;
                entity.uTower.progress = snapshot;
            }
            return snapshot;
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

        private static void EnsureProgressRow(SqlSugarClient db, long playerId, int seasonId) =>
            db.Ado.ExecuteCommand(
                "INSERT IGNORE INTO player_tower_progress(player_id,season_id,highest_floor,version,created_at,updated_at) " +
                "VALUES(@playerId,@seasonId,0,0,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6))",
                new { playerId, seasonId });

        private static Player_tower_progress LockProgress(SqlSugarClient db, long playerId, int seasonId) =>
            db.Ado.SqlQuery<Player_tower_progress>(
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

        private static void SafeRollback(SqlSugarClient db)
        {
            try { db.Ado.RollbackTran(); } catch { }
        }

        private sealed class TowerRankRow
        {
            public long player_id { get; set; }
            public string name { get; set; }
            public int avatar_id { get; set; }
            public int highest_floor { get; set; }
            public DateTime highest_floor_reached_at { get; set; }
        }
    }
}
