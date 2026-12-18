using Game.Core.GM_Config;
using System;
using System.Linq;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Game.Core.Db;
using Game.Datas.DBEntities;
using SqlSugar;

namespace Game.Core.GM_Trap;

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
        lock (lease.SyncRoot)
        {
            try
            {
                using var db = DBService.Instance.GetGameInstance();
                var player = db.Ado.SqlQuery<Player>("SELECT id,baseLevel FROM player WHERE id=@playerId", new { playerId }).SingleOrDefault();
                return player == null ? new(TrapLayoutStatus.Unauthorized) : new(TrapLayoutStatus.Success, Read(db, player));
            }
            catch (Exception exception)
            {
                Log.Error(exception, "Failed to read trap layout for {0}.", playerId);
                return new(TrapLayoutStatus.Failed);
            }
        }
    }

    public TrapLayoutResult Save(long playerId, ulong expectedVersion, TrapPlacement[] placements)
    {
        using var lease = PlayerOperationLock.Acquire(playerId);
        lock (lease.SyncRoot)
        {
            using var db = DBService.Instance.GetGameInstance();
            try
            {
                db.Ado.BeginTran();
                var player = db.Ado.SqlQuery<Player>("SELECT id,baseLevel FROM player WHERE id=@playerId FOR UPDATE", new { playerId }).SingleOrDefault();
                var result = player == null ? new TrapLayoutResult(TrapLayoutStatus.Unauthorized) : SaveLocked(db, player, expectedVersion, placements);
                db.Ado.CommitTran();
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

    private TrapLayoutResult SaveLocked(SqlSugarClient db, Player player, ulong expectedVersion, TrapPlacement[] placements)
    {
        var current = Read(db, player);
        if (placements == null || placements.Length > TrapLayoutConfiguration.CellLimit) return new(TrapLayoutStatus.Invalid, current);
        bool same = current.Placements.Length == placements.Length && placements.All(row => row?.CellIds != null) &&
            placements.OrderBy(row => row.TrapId).Zip(current.Placements, (left, right) =>
                left.TrapId == right.TrapId && left.CellIds.OrderBy(id => id).SequenceEqual(right.CellIds)).All(equal => equal);
        if (!same && expectedVersion != current.Version) return new(TrapLayoutStatus.Conflict, current);
        var levels = db.Queryable<Player_trap>().Where(row => row.player_id == player.id).ToList()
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

    private TrapLayoutSnapshot Read(SqlSugarClient db, Player player)
    {
        var saved = db.Queryable<Player_trap_layout>().Where(row => row.player_id == player.id).Single();
        return configuration.Snapshot(player.baseLevel, saved?.version ?? 0, saved == null
            ? Array.Empty<TrapPlacement>() : EconomicOperationPersistence.Deserialize<TrapPlacement[]>(saved.placements_json));
    }
}
