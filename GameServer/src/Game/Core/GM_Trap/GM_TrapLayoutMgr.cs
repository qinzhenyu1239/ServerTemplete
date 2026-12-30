using Game.Core.GM_Config;
using System;
using System.Linq;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Task;
using Game.Datas.DBEntities;
using SqlSugar;

namespace Game.Core.GM_Trap;

internal sealed record TrapLayoutState(ulong Version, TrapPlacement[] Placements);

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
        return new(TrapLayoutStatus.Success, configuration.Snapshot(player.baseLevel, state.Version, placements));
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
        var current = configuration.Snapshot(player.baseLevel, state.Version, state.Placements);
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
        var parameters = new { playerId = player.id, version, expectedVersion, json = EconomicOperationPersistence.Serialize(normalized) };
        int updated = current.Version == 0
            ? db.Ado.ExecuteCommand("INSERT INTO player_trap_layout(player_id,placements_json,version) VALUES(@playerId,@json,@version)", parameters)
            : db.Ado.ExecuteCommand("UPDATE player_trap_layout SET placements_json=@json,version=@version,updated_at=UTC_TIMESTAMP(6) WHERE player_id=@playerId AND version=@expectedVersion", parameters);
        if (updated != 1) throw new InvalidOperationException("Trap layout changed during save.");
        return new(TrapLayoutStatus.Success, current with { Version = version, Placements = normalized });
    }

    private static TrapLayoutState ReadState(SqlSugarClient db, Player player)
    {
        var saved = DatabaseTimings.BeginSql(db).Queryable<Player_trap_layout>().Where(row => row.player_id == player.id).Single();
        return new(saved?.version ?? 0, saved == null
            ? Array.Empty<TrapPlacement>() : EconomicOperationPersistence.Deserialize<TrapPlacement[]>(saved.placements_json));
    }
}
