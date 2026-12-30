using System;
using System.Collections.Generic;
using System.Linq;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_BaseProgress;
using Game.Core.GM_Chapter;
using Game.Core.GM_Config;
using Game.Core.GM_Item;
using Game.Core.GM_Task;
using SqlSugar;

namespace Game.Core.GM_AFK;

public sealed class GM_AFKMgr
{
    public static GM_AFKMgr Instance { get; } = new();
    private static readonly NLog.Logger Log = NLog.LogManager.GetCurrentClassLogger();
    private static AFKConfiguration Config => GM_ConfigMgr.Instance.Current.AFK;
    private GM_AFKMgr() { }

    internal bool StartOnLogin(long playerId)
    {
        using var lease = PlayerOperationLock.Acquire(playerId);
        using (lease.Enter()) return GetInfoLocked(playerId, settle: false).StartedNow;
    }

    internal AFKInfoResult GetInfo(long playerId)
    {
        using var lease = PlayerOperationLock.Acquire(playerId);
        using (lease.Enter()) return GetInfoLocked(playerId, settle: true);
    }

    private static AFKInfoResult GetInfoLocked(long playerId, bool settle)
    {
        try
        {
            var config = Config;
            if (config == null) return new(Respones.AFKUnavailable);
            if (ReadLevel(playerId) < config.RequiredBaseLevel) return new(Respones.LevelIsNotEnough);
            return ReadState(playerId, config, settle);
        }
        catch (Exception error)
        {
            SyncCommitted(playerId, null);
            Log.Error(error, $"Failed to load AFK state for player {playerId}.");
            return new(Respones.SystemErr);
        }
    }

    private static int ReadLevel(long playerId) =>
        (GM_EntityMgr.Instance.Get(playerId)?.uPlayer.playerInfo ??
            GM_AccountEntityMgr.Instance.GetPlayerById(playerId))?.baseLevel ?? 0;

    private static AFKInfoResult ReadState(long playerId, AFKConfiguration config, bool settle)
    {
        var cached = GM_EntityMgr.Instance.Get(playerId)?.uAFK.State;
        DateTime now = DateTime.UtcNow;
        if (cached != null && (!settle || !Due(config, cached, now)))
            return new(Respones.OK, cached, now);

        // Never roll from an unlocked copy. A concurrent claim may have started a new cycle.
        AFKInfoResult result = Transact<AFKInfoResult>(db =>
        {
            if (GM_BaseProgressMgr.Instance.LockBaseLevel(db, playerId) < config.RequiredBaseLevel)
                return new(Respones.LevelIsNotEnough);
            DateTime timestamp = DateTime.UtcNow;
            var state = ReadOrStartLocked(db, playerId, timestamp, out bool created);
            if (settle)
            {
                var next = AFKSettlement.Settle(config, state, timestamp);
                if (!ReferenceEquals(next, state)) Save(db, playerId, next);
                state = next;
            }
            return new(Respones.OK, state, timestamp, created);
        });
        SyncCommitted(playerId, result.State);
        return result;
    }

    internal static bool Due(AFKConfiguration config, AFKState state, DateTime now) =>
        state.SettledAt < state.StartTime.AddSeconds(AFKConfiguration.MaxSeconds) &&
        (now >= state.SettledAt.AddSeconds(config.Stages[state.StageId].IntervalSeconds) ||
         now >= state.StartTime.AddSeconds(AFKConfiguration.MaxSeconds));

    // The caller holds the player lock and the player row in the same transaction as the level change.
    internal void OnLevelChangedLocked(SqlSugarClient db, long playerId, int previous, int current, DateTime now)
    {
        var config = Config;
        if (config == null || previous >= config.RequiredBaseLevel || current < config.RequiredBaseLevel) return;
        ReadOrStartLocked(db, playerId, now, out _);
    }

    internal AFKState AdvanceChapterLocked(SqlSugarClient db, long playerId, int level, int stageId, DateTime now)
    {
        var config = Config;
        if (config == null || level < config.RequiredBaseLevel) return null;
        var state = ReadOrStartLocked(db, playerId, now, out _);
        if (stageId <= state.StageId) return state;
        var next = AFKSettlement.Settle(config, state, now, stageId);
        Save(db, playerId, next);
        return next;
    }

    internal AFKClaimResult Claim(long playerId, long cycleId, string operationId)
    {
        if (Config == null) return new(Respones.AFKUnavailable);
        using var lease = PlayerOperationLock.Acquire(playerId);
        using (lease.Enter())
        {
            try
            {
                var claim = Transact(db => ClaimLocked(db, playerId, cycleId, operationId));
                claim.TaskChanges.Publish(notifyClient: true);
                SyncCommitted(playerId, claim.State);
                if (claim.Grant != null)
                    GM_ItemMgr.Instance.SyncCommittedGrant(playerId, claim.Grant, claim.Grant.Quantities);
                return claim.Result;
            }
            catch (Exception error)
            {
                SyncCommitted(playerId, null);
                GM_ItemMgr.InvalidateCommittedRewards(playerId);
                Log.Error(error, $"Failed to claim AFK rewards for player {playerId}.");
                return new(Respones.SystemErr);
            }
        }
    }

    private sealed record ClaimCommit(AFKClaimResult Result, AFKState State = null, ItemGrantResult Grant = null,
        GM_TaskMgr.PendingProgress TaskChanges = default);

    private static ClaimCommit ClaimLocked(SqlSugarClient db, long playerId, long cycleId, string operationId)
    {
        // All writers lock the player first, then the AFK state. A second server must wait for commit
        // before checking the operation ID, even if it has a different in-memory player component.
        int level = GM_BaseProgressMgr.Instance.LockBaseLevel(db, playerId);
        string hash = OperationRequestHasher.Compute("afk-claim", cycleId);
        var stored = db.Ado.SqlQuery<ClaimSnapshot>(
            "SELECT request_hash AS RequestHash,response_json AS ResponseJson FROM player_afk_claim_operation " +
            "WHERE player_id=@playerId AND operation_id=@operationId FOR UPDATE",
            new { playerId, operationId }).SingleOrDefault();
        if (stored != null)
            return new(Replay(stored.RequestHash, hash, stored.ResponseJson));

        var config = Config;
        if (level < config.RequiredBaseLevel) return new(new AFKClaimResult(Respones.LevelIsNotEnough));
        DateTime now = DateTime.UtcNow;
        var state = ReadOrStartLocked(db, playerId, now, out _);
        var result = PrepareClaim(config, state, cycleId, now, out var settled);
        ItemGrantResult grant = null;
        GM_TaskMgr.PendingProgress taskChanges = default;
        if (result.Status == Respones.OK)
        {
            // The preview contains wrappers. Expand them only once, in the actual inventory transaction.
            grant = GM_ItemMgr.Instance.GrantRewardsLocked(db, playerId, settled.Rewards, now);
            result = new(Respones.OK, grant.Rewards, grant.Overflow, grant.GemInstances);
            state = Start(state.StageId, now);
            Save(db, playerId, state);
            if (GM_TaskMgr.Instance.TracksTaskType(25))
                taskChanges = GM_TaskMgr.Instance.ApplyTaskProgressLockedForPlayerId(db, playerId, now,
                    new TaskProgressEvent(25, 1));
        }
        int affected = db.Ado.ExecuteCommand(
            "INSERT INTO player_afk_claim_operation " +
            "(id,player_id,operation_id,stage_id,request_hash,result_status,response_json,created_at,completed_at,expires_at) " +
            "VALUES(@id,@playerId,@operationId,@stageId,@hash,@status,@response,@now,@completed,@expires)",
            new { id = IdGenerator.GetNextId(), playerId, operationId, stageId = state.StageId, hash,
                status = (int)result.Status, response = EconomicOperationPersistence.Serialize(result), now,
                completed = DateTime.UtcNow, expires = now.AddDays(EconomicOperationPersistence.StandardRetentionDays) });
        if (affected != 1) throw new InvalidOperationException("AFK claim receipt was not saved.");
        return new(result, state, grant, taskChanges);
    }

    internal static AFKClaimResult Replay(string storedHash, string hash, string response) =>
        string.Equals(storedHash, hash, StringComparison.Ordinal)
            ? EconomicOperationPersistence.Deserialize<AFKClaimResult>(response)
            : new(Respones.EconomicOperationConflict);

    internal static AFKClaimResult PrepareClaim(AFKConfiguration config, AFKState state, long cycleId,
        DateTime now, out AFKState settled)
    {
        settled = state;
        if (state.CycleId != cycleId) return new(Respones.AFKCycleChanged);
        settled = AFKSettlement.Settle(config, state, now);
        return new(settled.Rewards.Count == 0 ? Respones.AFKNoRewards : Respones.OK);
    }

    // MySQL DATETIME(6) stores microseconds. Deriving the ID from the persisted start time
    // keeps it stable across reconnects without maintaining a second counter.
    internal static AFKState Start(int stageId, DateTime now)
    {
        DateTime start = new(now.Ticks - now.Ticks % 10, DateTimeKind.Utc);
        return new(stageId, start, start, new Dictionary<int, long>(), CycleId(start));
    }

    private static long CycleId(DateTime start) => (start.Ticks - DateTime.UnixEpoch.Ticks) / 10;

    // SQL projections only. DbEntities are generated independently after the operator imports the schema.
    private sealed class StateSnapshot
    {
        public int StageId { get; set; }
        public DateTime StartTime { get; set; }
        public DateTime SettledAt { get; set; }
        public string RewardsJson { get; set; }
    }

    private sealed class ClaimSnapshot
    {
        public string RequestHash { get; set; }
        public string ResponseJson { get; set; }
    }

    private static AFKState ReadOrStartLocked(SqlSugarClient db, long playerId, DateTime now, out bool created)
    {
        var row = db.Ado.SqlQuery<StateSnapshot>(
            "SELECT stage_id AS StageId,start_time AS StartTime,settled_at AS SettledAt,rewards_json AS RewardsJson " +
            "FROM player_afk_state WHERE player_id=@playerId FOR UPDATE", new { playerId }).SingleOrDefault();
        created = row == null;
        if (row != null)
            return new(row.StageId, DateTime.SpecifyKind(row.StartTime, DateTimeKind.Utc),
                DateTime.SpecifyKind(row.SettledAt, DateTimeKind.Utc),
                EconomicOperationPersistence.Deserialize<Dictionary<int, long>>(row.RewardsJson), CycleId(row.StartTime));

        var state = Start(GM_ChapterMgr.Instance.HighestClearedNormalLocked(db, playerId), now);
        if (db.Ado.ExecuteCommand(
            "INSERT INTO player_afk_state (player_id,stage_id,start_time,settled_at,rewards_json) " +
            "VALUES(@playerId,@stageId,@start,@start,'{}')",
            new { playerId, stageId = state.StageId, start = state.StartTime }) != 1)
            throw new InvalidOperationException("AFK state was not initialized.");
        return state;
    }

    private static void Save(SqlSugarClient db, long playerId, AFKState state)
    {
        if (db.Ado.ExecuteCommand(
            "UPDATE player_afk_state SET stage_id=@stageId,start_time=@start,settled_at=@cursor,rewards_json=@rewards " +
            "WHERE player_id=@playerId", new { playerId, stageId = state.StageId, start = state.StartTime,
                cursor = state.SettledAt, rewards = EconomicOperationPersistence.Serialize(state.Rewards) }) != 1)
            throw new InvalidOperationException("AFK state was not updated.");
    }

    internal static void SyncCommitted(long playerId, AFKState state)
    {
        var entity = GM_EntityMgr.Instance.Get(playerId);
        if (entity != null) entity.uAFK.State = state;
    }

    private static T Transact<T>(Func<SqlSugarClient, T> action)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var lease = DBService.Instance.RentGame();
            var db = lease.Client;
            try
            {
                db.Ado.BeginTran();
                T result = action(db);
                db.Ado.CommitTran();
                return result;
            }
            catch (Exception error)
            {
                if (DeadlockRetry.TryRollback(db, error, attempt)) continue;
                if (db.Ado.Transaction != null) db.Ado.RollbackTran();
                throw;
            }
        }
    }
}
