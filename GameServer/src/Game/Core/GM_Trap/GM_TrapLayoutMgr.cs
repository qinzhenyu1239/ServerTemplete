using Game.Core.GM_Config;
using System;
using System.Linq;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Item;
using Game.Core.GM_Task;
using Game.Datas.DBEntities;
using SqlSugar;

namespace Game.Core.GM_Trap;

// Buying cells can create a layout row before the first placement (version zero).
internal sealed record TrapLayoutState(ulong Version, TrapPlacement[] Placements, int[] ExtraCellIds, bool Exists = false);

public sealed class GM_TrapLayoutMgr
{
    public static GM_TrapLayoutMgr Instance { get; } = new();
    private static readonly NLog.Logger Log = NLog.LogManager.GetCurrentClassLogger();
    private TrapLayoutConfiguration configuration
    { get => GM_ConfigMgr.Instance.Current.TrapLayout; set => GM_ConfigMgr.Instance.Writable.TrapLayout = value; }

    internal void Configure(TrapLayoutConfiguration value) => configuration = value;

    public TrapLayoutResult Get(long playerId)
    {
        using var lease = PlayerOperationLock.Acquire(playerId);
        using (lease.Enter()) return GetLocked(playerId);
    }

    private TrapLayoutResult GetLocked(long playerId)
    {
        try
        {
            return ReadLayout(playerId);
        }
        catch (Exception exception)
        {
            Log.Error(exception, "Failed to read trap layout for {0}.", playerId);
            return new(TrapLayoutStatus.Failed);
        }
    }

    private TrapLayoutResult ReadLayout(long playerId)
    {
        var (player, state) = GetState(playerId);
        if (player == null) return new(TrapLayoutStatus.Unauthorized);
        // Limits depend on the current base level and configuration, not the cached layout.
        var placements = state.Placements.Select(p => new TrapPlacement(p.TrapId, p.CellIds.ToArray())).ToArray();
        return new(TrapLayoutStatus.Success, configuration.Snapshot(player.baseLevel, state.Version, placements, state.ExtraCellIds));
    }

    private static (Player Player, TrapLayoutState State) GetState(long playerId, Player player = null)
    {
        var entity = GM_EntityMgr.Instance.Get(playerId);
        player ??= entity?.uPlayer.playerInfo;
        var state = entity?.uTrapLayout;
        if (state == null || player == null)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            player ??= db.Ado.SqlQuery<Player>("SELECT id,baseLevel FROM player WHERE id=@playerId", new { playerId }).SingleOrDefault();
            if (player == null) return (null, null);
            state = ReadState(db, player);
            if (entity != null) entity.uTrapLayout = state;
        }
        return (player, state);
    }

    internal (int Type, int Quality)[] TaskDeployment(Player player, SqlSugarClient transaction)
    {
        var state = transaction == null ? GetState(player.id, player).State : ReadState(transaction, player);
        return GM_ConfigMgr.Instance.Current.Traps.Deployment(state.Placements);
    }

    public TrapCellUnlockResult UnlockCell(long playerId, int cellId, string operationId)
    {
        if (playerId <= 0 || cellId <= 0 || !OperationIdValidator.IsValid(operationId))
            return new(TrapLayoutStatus.Invalid, cellId);
        using var lease = PlayerOperationLock.Acquire(playerId);
        using (lease.Enter()) return UnlockCellLocked(playerId, cellId, operationId);
    }

    private TrapCellUnlockResult UnlockCellLocked(long playerId, int cellId, string operationId)
    {
        const short unlockCellOperation = 3;
        string hash = OperationRequestHasher.Compute("trap", unlockCellOperation, cellId, 0);
        for (int attempt = 0; ; attempt++)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            GM_TaskMgr.PendingProgress spending = default;
            TrapCellUnlockResult result;
            try
            {
                db.Ado.BeginTran();
                // Serialize purchases and layout saves even when no layout row exists yet.
                var player = db.Ado.SqlQuery<Player>("SELECT id FROM player WHERE id=@playerId FOR UPDATE",
                    new { playerId }).SingleOrDefault();
                if (player == null)
                {
                    db.Ado.RollbackTran();
                    return new(TrapLayoutStatus.Unauthorized, cellId);
                }
                var prior = DatabaseTimings.BeginSql(db).Queryable<Player_trap_operation>()
                    .Where(row => row.player_id == playerId && row.operation_id == operationId).Single();
                if (prior != null)
                {
                    result = prior.request_hash == hash
                        ? EconomicOperationPersistence.Deserialize<TrapCellUnlockResult>(prior.response_json)
                        : new(TrapLayoutStatus.OperationConflict, cellId);
                    db.Ado.CommitTran();
                    return result;
                }
                if (!configuration.HasCell(cellId))
                {
                    db.Ado.RollbackTran();
                    return new(TrapLayoutStatus.Invalid, cellId);
                }
                var now = DateTime.UtcNow;
                var cost = configuration.UnlockCost(cellId);
                result = PurchaseCell(db, player, cellId, cost, now, ref spending);
                if (db.Insertable(new Player_trap_operation
                    {
                        player_id = playerId, operation_id = operationId, trap_id = cellId,
                        operation_type = unlockCellOperation, request_hash = hash, result_status = (int)result.Status,
                        cost_snapshot_json = result.Changed ? EconomicOperationPersistence.Serialize(new[] { cost }) : null,
                        item_changes_json = result.Changed ? ItemChangeSnapshot.Cost(cost.ItemId, cost.Quantity, result.Items[0].Quantity) : null,
                        response_json = EconomicOperationPersistence.Serialize(result), created_at = now, completed_at = now,
                        expires_at = now.AddDays(EconomicOperationPersistence.StandardRetentionDays)
                    }).ExecuteCommand() != 1)
                    throw new InvalidOperationException("Trap cell purchase could not be recorded.");
                db.Ado.CommitTran();
            }
            catch (Exception error)
            {
                if (DeadlockRetry.TryRollback(db, error, attempt)) continue;
                db.Ado.RollbackTran();
                Log.Error(error, "Failed to unlock trap cell {0} for {1}.", cellId, playerId);
                return new(TrapLayoutStatus.Failed, cellId);
            }
            if (result.Status == TrapLayoutStatus.Success)
            {
                var entity = GM_EntityMgr.Instance.Get(playerId);
                if (entity != null) entity.uTrapLayout = null;
                if (result.Changed)
                {
                    GM_ItemMgr.Instance.SyncCommittedQuantities(playerId, result.Items.ToDictionary(x => x.ItemId, x => x.Quantity));
                    spending.Publish(notifyClient: true);
                }
            }
            return result;
        }
    }

    private static TrapCellUnlockResult PurchaseCell(SqlSugarClient db, Player player, int cellId, TrapItem cost,
        DateTime now, ref GM_TaskMgr.PendingProgress spending)
    {
        if (cost == null) return new(TrapLayoutStatus.Success, cellId);
        var state = ReadState(db, player);
        if (state.ExtraCellIds.Contains(cellId)) return new(TrapLayoutStatus.Success, cellId);

        long balance = GM_ItemMgr.Instance.DeductItemLocked(db, player.id, cost.ItemId, cost.Quantity, ref spending, now);
        if (balance < 0) return new(TrapLayoutStatus.InsufficientItems, cellId);

        // Only placements advance the layout version. A purchase must not overwrite a saved draft.
        var extra = state.ExtraCellIds.Append(cellId).OrderBy(id => id).ToArray();
        var args = new { playerId = player.id, cells = EconomicOperationPersistence.Serialize(extra) };
        int affected = state.Exists
            ? db.Ado.ExecuteCommand("UPDATE player_trap_layout SET unlocked_cell_ids_json=@cells WHERE player_id=@playerId", args)
            : db.Ado.ExecuteCommand("INSERT INTO player_trap_layout(player_id,placements_json,unlocked_cell_ids_json,version) VALUES(@playerId,'[]',@cells,0)", args);
        if (affected != 1) throw new InvalidOperationException("Failed to unlock trap cell.");
        return new(TrapLayoutStatus.Success, cellId, true, [new(cost.ItemId, balance)]);
    }

    public TrapLayoutResult Save(long playerId, ulong expectedVersion, TrapPlacement[] placements)
    {
        using var lease = PlayerOperationLock.Acquire(playerId);
        using (lease.Enter())
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            try
            {
                db.Ado.BeginTran();
                bool trackTasks = GM_ConfigMgr.Instance.Current.Tasks?.HasTrapLayoutTasks == true;
                string columns = trackTasks ? "id,baseLevel,createTime" : "id,baseLevel";
                var player = db.Ado.SqlQuery<Player>($"SELECT {columns} FROM player WHERE id=@playerId FOR UPDATE", new { playerId }).SingleOrDefault();
                if (player == null)
                {
                    db.Ado.RollbackTran();
                    return new(TrapLayoutStatus.Unauthorized);
                }
                var previous = ReadState(db, player);
                var result = SaveLocked(db, player, previous, expectedVersion, placements);
                bool tasksChanged = trackTasks && result.Status == TrapLayoutStatus.Success &&
                    result.Layout.Version != previous.Version && GM_TaskMgr.Instance.ApplyTrapLayoutLocked(
                        db, player, DateTime.UtcNow, previous.Placements, result.Layout.Placements);
                db.Ado.CommitTran();
                var entity = GM_EntityMgr.Instance.Get(playerId);
                if (entity != null) entity.uTrapLayout = null;
                if (tasksChanged) GM_TaskMgr.Instance.InvalidateTaskComponent(playerId, notifyClient: true);
                return result;
            }
            catch (Exception exception)
            {
                db.Ado.RollbackTran();
                Log.Error(exception, "Failed to save trap layout for {0}.", playerId);
                return new(TrapLayoutStatus.Failed);
            }
        }
    }

    private TrapLayoutResult SaveLocked(SqlSugarClient db, Player player, TrapLayoutState state,
        ulong expectedVersion, TrapPlacement[] placements)
    {
        var current = configuration.Snapshot(player.baseLevel, state.Version, state.Placements, state.ExtraCellIds);
        if (placements == null || placements.Length > TrapLayoutConfiguration.CellLimit) return new(TrapLayoutStatus.Invalid, current);
        bool same = current.Placements.Length == placements.Length && placements.All(row => row?.CellIds != null) &&
            placements.OrderBy(row => row.TrapId).Zip(current.Placements, (left, right) =>
                left.TrapId == right.TrapId && left.CellIds.OrderBy(id => id).SequenceEqual(right.CellIds)).All(equal => equal);
        if (!same && expectedVersion != current.Version) return new(TrapLayoutStatus.Conflict, current);
        var levels = DatabaseTimings.BeginSql(db).Queryable<Player_trap>().Where(row => row.player_id == player.id).ToList()
            .ToDictionary(row => row.trap_id, row => row.level);
        var status = configuration.Validate(current, levels, placements);
        if (status != TrapLayoutStatus.Success || same) return new(status, current);

        var normalized = placements.OrderBy(row => row.TrapId)
            .Select(row => new TrapPlacement(row.TrapId, row.CellIds.OrderBy(id => id).ToArray())).ToArray();
        ulong version = checked(current.Version + 1);
        var parameters = new { playerId = player.id, version, expectedVersion, json = EconomicOperationPersistence.Serialize(normalized),
            cells = EconomicOperationPersistence.Serialize(state.ExtraCellIds) };
        int updated = !state.Exists
            ? db.Ado.ExecuteCommand("INSERT INTO player_trap_layout(player_id,placements_json,unlocked_cell_ids_json,version) VALUES(@playerId,@json,@cells,@version)", parameters)
            : db.Ado.ExecuteCommand("UPDATE player_trap_layout SET placements_json=@json,unlocked_cell_ids_json=COALESCE(unlocked_cell_ids_json,@cells),version=@version,updated_at=UTC_TIMESTAMP(6) WHERE player_id=@playerId AND version=@expectedVersion", parameters);
        if (updated != 1) throw new InvalidOperationException("Trap layout changed during save.");
        return new(TrapLayoutStatus.Success, current with { Version = version, Placements = normalized });
    }

    private static TrapLayoutState ReadState(SqlSugarClient db, Player player)
    {
        var saved = DatabaseTimings.BeginSql(db).Queryable<Player_trap_layout>().Where(row => row.player_id == player.id).Single();
        if (saved == null) return new(0, [], []);
        var placements = EconomicOperationPersistence.Deserialize<TrapPlacement[]>(saved.placements_json);
        // Only old, server-validated placements grant legacy cells. Never derive ownership from a submitted draft.
        int[] extra = saved.unlocked_cell_ids_json == null
            ? placements.SelectMany(row => row.CellIds).Distinct().OrderBy(id => id).ToArray()
            : EconomicOperationPersistence.Deserialize<int[]>(saved.unlocked_cell_ids_json);
        return new(saved.version, placements, extra, true);
    }
}
