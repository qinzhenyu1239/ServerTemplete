using Game.Core.GM_Config;
using System;
using System.Collections.Generic;
using System.Linq;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Chapter;
using Game.Core.GM_Item;
using Game.Core.GM_Resonance;
using Game.Core.GM_Task;
using Game.Datas.DBEntities;
using SqlSugar;

namespace Game.Core.GM_Trap;

public sealed class GM_TrapMgr
{
    public static GM_TrapMgr Instance { get; } = new();
    private static readonly NLog.Logger Log = NLog.LogManager.GetCurrentClassLogger();
    private TrapConfiguration configuration => GM_ConfigMgr.Instance.Current.Traps;

    internal void Configure(TrapConfiguration value)
    {
        var snapshot = GM_ConfigMgr.Instance.Writable;
        snapshot.Traps = value;
        snapshot.RegisterGroups(value.RowsById);
    }

    public TrapQueryResult Query(long playerId)
    {
        using var lease = PlayerOperationLock.Acquire(playerId);
        using (lease.Enter())
        {
            try
            {
                var entity = GM_EntityMgr.Instance.Get(playerId);
                if (entity?.uPlayer.playerInfo?.id == playerId)
                {
                    var cachedLevels = GetLevels(playerId);
                    var cachedChapterMet = GM_ChapterMgr.Instance.ReadCachedStageUnlocks(entity.uPlayer.playerInfo);
                    return new(TrapStatus.Success, configuration.TrapIds.Select(id =>
                        configuration.Describe(id, cachedLevels.GetValueOrDefault(id), cachedChapterMet)).ToArray());
                }

                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                var player = DatabaseTimings.BeginSql(db).Queryable<Player>().Where(row => row.id == playerId).Single();
                if (player == null) return new(TrapStatus.Unauthorized);
                var levels = LoadLevels(db, playerId);
                var chapterMet = GM_ChapterMgr.Instance.ReadStageUnlocks(db, player);
                return new(TrapStatus.Success, configuration.TrapIds.Select(id =>
                    configuration.Describe(id, levels.GetValueOrDefault(id), chapterMet)).ToArray());
            }
            catch (Exception error)
            {
                Log.Error(error, $"Failed to query traps for {playerId}.");
                return new(TrapStatus.Failed);
            }
        }
    }

    private static Dictionary<int, int> LoadLevels(SqlSugarClient db, long playerId) =>
        DatabaseTimings.BeginSql(db).Queryable<Player_trap>().Where(row => row.player_id == playerId).ToList()
            .ToDictionary(row => row.trap_id, row => (int)row.level);

    private static Dictionary<int, int> GetLevels(long playerId)
    {
        var entity = GM_EntityMgr.Instance.Get(playerId);
        if (entity?.uTrapLevels != null) return entity.uTrapLevels;
        using var lease = DBService.Instance.RentGame();
        var levels = LoadLevels(lease.Client, playerId);
        if (entity != null) entity.uTrapLevels = levels;
        return levels;
    }

    internal IEnumerable<(int Level, int Quality)> TaskLevels(long playerId, SqlSugarClient transaction)
    {
        var levels = transaction == null ? GetLevels(playerId) : LoadLevels(transaction, playerId);
        var config = configuration;
        // The level dictionary has one entry per owned TrapID, including newly unlocked level-one traps.
        foreach (var (trapId, level) in levels)
        {
            if (level <= 0 || config != null && !config.Contains(trapId)) continue;
            yield return (level, config?.Quality(trapId) ?? 0);
        }
    }

    public TrapResult Change(TrapCommand command)
    {
        if (command.PlayerId <= 0 || command.TrapId <= 0 || command.ExpectedLevel < 0 ||
            command.ExpectedLevel > ushort.MaxValue || !OperationIdValidator.IsValid(command.OperationId) ||
            command.Operation != (command.ExpectedLevel == 0 ? TrapOperation.Unlock : TrapOperation.Upgrade))
            return new(TrapStatus.Invalid);
        using var lease = PlayerOperationLock.Acquire(command.PlayerId);
        using (lease.Enter()) return ChangeLocked(command);
    }

    private TrapResult ChangeLocked(TrapCommand command)
    {
        long playerId = command.PlayerId;
        int trapId = command.TrapId;
        string operationId = command.OperationId;
        string hash = OperationRequestHasher.Compute("trap", (short)command.Operation, trapId, command.ExpectedLevel);
        for (int attempt = 0; ; attempt++)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            TrapResult result;
            bool tasksChanged;
            GM_TaskMgr.PendingProgress spending = default;
            Player player;
            try
            {
                db.Ado.BeginTran();
                player = db.Ado.SqlQuery<Player>("SELECT id,baseLevel,mainStage,resonanceLevel,resonance_exp FROM player WHERE id=@playerId FOR UPDATE", new { playerId }).Single();
                var prior = DatabaseTimings.BeginSql(db).Queryable<Player_trap_operation>().Where(row => row.player_id == playerId && row.operation_id == operationId).Single();
                if (prior != null)
                {
                    result = prior.request_hash == hash ? EconomicOperationPersistence.Deserialize<TrapResult>(prior.response_json) : new(TrapStatus.OperationConflict);
                    db.Ado.CommitTran();
                    return result;
                }
                if (!configuration.Contains(trapId))
                {
                    db.Ado.RollbackTran();
                    return new(TrapStatus.Invalid);
                }
                var row = DatabaseTimings.BeginSql(db).Queryable<Player_trap>().Where(item => item.player_id == playerId && item.trap_id == trapId).Single();
                var chapterMet = GM_ChapterMgr.Instance.ReadStageUnlocks(db, player);
                var state = configuration.Describe(trapId, row?.level ?? 0, chapterMet);
                var now = DateTime.UtcNow;
                result = Execute(db, command, state, chapterMet, now, ref spending);
                if (result.Status == TrapStatus.Success)
                    GM_ResonanceMgr.GrantExperienceLocked(db, player, configuration.ResonanceExperience(trapId, result.Trap.Level));
                tasksChanged = result.Status == TrapStatus.Success && ApplyTasks(db, command, result.Trap.Level, now);
                if (db.Insertable(new Player_trap_operation
                    {
                        player_id = playerId, operation_id = operationId, trap_id = trapId,
                        operation_type = (short)command.Operation, expected_level = checked((ushort)command.ExpectedLevel),
                        request_hash = hash, result_status = (int)result.Status,
                        cost_snapshot_json = result.Status == TrapStatus.Success ? EconomicOperationPersistence.Serialize(state.Costs) : null,
                        item_changes_json = result.Status == TrapStatus.Success
                            ? ItemChangeSnapshot.Costs(state.Costs.Select(x => (x.ItemId, x.Quantity)),
                                result.Items.Select(x => (x.ItemId, x.Quantity))) : null,
                        response_json = EconomicOperationPersistence.Serialize(result), created_at = now, completed_at = now,
                        expires_at = now.AddDays(EconomicOperationPersistence.StandardRetentionDays)
                    }).ExecuteCommand() != 1)
                    throw new InvalidOperationException("Trap operation could not be recorded.");
                db.Ado.CommitTran();
            }
            catch (Exception error)
            {
                if (DeadlockRetry.TryRollback(db, error, attempt)) continue;
                db.Ado.RollbackTran();
                Log.Error(error, $"Failed to change trap {trapId} for {playerId}.");
                return new(TrapStatus.Failed);
            }
            spending.Publish(notifyClient: true);
            if (tasksChanged) GM_TaskMgr.Instance.InvalidateTaskComponent(playerId);
            if (result.Status == TrapStatus.Success)
            {
                var levels = GM_EntityMgr.Instance.Get(playerId)?.uTrapLevels;
                if (levels != null) levels[trapId] = command.ExpectedLevel + 1;
                GM_ResonanceMgr.SyncCommitted(player);
                GM_ItemMgr.Instance.SyncCommittedQuantities(playerId, result.Items.ToDictionary(item => item.ItemId, item => item.Quantity));
            }
            return result;
        }
    }

    private TrapResult Execute(SqlSugarClient db, TrapCommand command, TrapState state,
        Func<int, int, bool> chapterMet, DateTime now, ref GM_TaskMgr.PendingProgress spending)
    {
        if (command.ExpectedLevel != state.Level) return new(TrapStatus.LevelChanged, state);
        if (state.Level == state.MaxLevel) return new(TrapStatus.MaxLevel, state);
        if (!state.ChapterMet) return new(TrapStatus.ChapterRequired, state);

        var items = GM_ItemMgr.Instance;
        var remaining = new List<TrapItem>();
        if (state.Costs.Length > 0)
        {
            var quantities = items.LockRewardQuantities(db, command.PlayerId, state.Costs.Select(cost => cost.ItemId));
            var missing = state.Costs.FirstOrDefault(cost => quantities[cost.ItemId] < cost.Quantity);
            if (missing != null)
                return new(TrapStatus.InsufficientItems, state, MissingItemId: missing.ItemId);
            foreach (var cost in state.Costs)
            {
                long amount = items.DeductItemLocked(db, command.PlayerId, cost.ItemId, cost.Quantity, ref spending, now);
                if (amount < 0) throw new InvalidOperationException("Trap material balance changed during deduction.");
                remaining.Add(new(cost.ItemId, amount));
            }
        }
        int nextLevel = state.Level + 1;
        var args = new { playerId = command.PlayerId, trapId = command.TrapId, level = state.Level, nextLevel, now };
        int updated = state.Level == 0
            ? db.Ado.ExecuteCommand("INSERT INTO player_trap(player_id, trap_id, level, unlocked_at, updated_at) VALUES(@playerId,@trapId,@nextLevel,@now,@now)", args)
            : db.Ado.ExecuteCommand("UPDATE player_trap SET level=@nextLevel, updated_at=@now WHERE player_id=@playerId AND trap_id=@trapId AND level=@level", args);
        if (updated != 1) throw new InvalidOperationException("Trap level changed during the operation.");
        return new(TrapStatus.Success, configuration.Describe(command.TrapId, nextLevel, chapterMet), remaining.ToArray());
    }

    private bool ApplyTasks(SqlSugarClient db, TrapCommand command, int level, DateTime now)
    {
        int quality = configuration.Quality(command.TrapId);
        var operation = command.Operation == TrapOperation.Unlock
            ? new TaskProgressEvent(6, 1, Variant: quality, SubjectId: command.TrapId)
            : new TaskProgressEvent(5, 1);
        return GM_TaskMgr.Instance.ApplyTaskProgressLocked(db, command.PlayerId, now, operation,
            new TaskProgressEvent(7, 1, Variant: level, SubjectId: command.TrapId),
            new TaskProgressEvent(8, 1, Variant: quality, SubjectId: command.TrapId, Level: level)).Count > 0;
    }


    internal Dictionary<int, Player_trap> ReadForAdmin(long id)
    {
        using var dbLease = DBService.Instance.RentGame();
        var db = dbLease.Client;
        return DatabaseTimings.BeginSql(db).Queryable<Player_trap>().Where(t => t.player_id == id).ToList().ToDictionary(t => t.trap_id);
    }
}
