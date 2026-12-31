using System;
using System.Collections.Generic;
using System.Linq;
using Framework.Core.Concurrency;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Config;
using Game.Datas.DBEntities;
using Game.Datas.Excels;
using SqlSugar;

namespace Game.Core.GM_ElementalReaction;

public sealed class GM_ElementalReactionMgr
{
    public static GM_ElementalReactionMgr Instance { get; } = new();
    private static readonly NLog.Logger Log = NLog.LogManager.GetCurrentClassLogger();

    public ElementalReactionQueryResult Get(long playerId)
    {
        using var lease = PlayerOperationLock.Acquire(playerId);
        using (lease.Enter()) return GetLocked(playerId);
    }

    private static ElementalReactionQueryResult GetLocked(long playerId)
    {
        try
        {
            return new((int)Respones.OK, ReadUnlockedIds(playerId));
        }
        catch (Exception error)
        {
            Log.Error(error, $"Failed to load elemental reactions for player {playerId}.");
            return new((int)Respones.SystemErr, Array.Empty<int>());
        }
    }

    private static int[] ReadUnlockedIds(long playerId)
    {
        var entity = GM_EntityMgr.Instance.Get(playerId);
        if (entity?.uElementalReactionIds is { } cached) return cached;
        using var lease = DBService.Instance.RentGame();
        var ids = lease.Client.Queryable<Player_elemental_reaction>()
            .Where(row => row.player_id == playerId).OrderBy(row => row.reaction_id)
            .Select(row => row.reaction_id).ToArray();
        if (entity != null) entity.uElementalReactionIds = ids;
        return ids;
    }

    // Chapter and tower have already locked the player row in this settlement transaction.
    internal ReactionUnlocks UnlockLocked(SqlSugarClient db, long playerId, IReadOnlyList<int> reactionIds, DateTime utcNow)
    {
        if (reactionIds == null || reactionIds.Count == 0) return ReactionUnlocks.Unchanged;
        var known = GM_EntityMgr.Instance.Get(playerId)?.uElementalReactionIds;
        var config = GM_ConfigMgr.Instance.Current;
        var candidates = reactionIds.Where(id => id > 0 && (known == null || Array.BinarySearch(known, id) < 0)
            && config.Get<ElementalReaction>(id) != null).ToArray();
        if (candidates.Length == 0) return ReactionUnlocks.Unchanged;

        // A current read also sees unlocks from an earlier session on another game process.
        var existing = db.Ado.SqlQuery<int>(
            "SELECT reaction_id FROM player_elemental_reaction WHERE player_id=@playerId FOR UPDATE",
            new { playerId });
        var added = candidates.Except(existing).ToArray();
        if (added.Length > 0)
        {
            var rows = added.Select(id => new Player_elemental_reaction
                { player_id = playerId, reaction_id = id, unlocked_at = utcNow }).ToArray();
            if (db.Insertable(rows).ExecuteCommand() != added.Length)
                throw new InvalidOperationException("Incomplete elemental reaction unlock.");
        }
        return new(added, existing.Concat(added).OrderBy(id => id).ToArray());
    }

    internal void ApplyCommitted(long playerId, ReactionUnlocks changes)
    {
        if (changes.AllIds != null && GM_EntityMgr.Instance.Get(playerId) is { } entity)
            entity.uElementalReactionIds = changes.AllIds;
    }

    internal void Invalidate(long playerId)
    {
        if (GM_EntityMgr.Instance.Get(playerId) is { } entity) entity.uElementalReactionIds = null;
    }
}
