using Game.Core.GM_Config;
using System;
using System.Collections.Generic;
using System.Linq;
using Framework.Core.Concurrency;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Datas.DBEntities;
using SqlSugar;

namespace Game.Core.GM_MonsterAtlas;

public sealed class GM_MonsterAtlasMgr
{
    public static GM_MonsterAtlasMgr Instance { get; } = new();
    private static readonly NLog.Logger Log = NLog.LogManager.GetCurrentClassLogger();
    private MonsterAtlasConfiguration configuration
    { get => GM_ConfigMgr.Instance.Current.MonsterAtlas; set => GM_ConfigMgr.Instance.Writable.MonsterAtlas = value; }

    internal void Configure(MonsterAtlasConfiguration value) => configuration = value;

    public MonsterAtlasQueryResult Get(long playerId)
    {
        using var lease = PlayerOperationLock.Acquire(playerId);
        lock (lease.SyncRoot) return GetLocked(playerId);
    }

    private static MonsterAtlasQueryResult GetLocked(long playerId)
    {
        try
        {
            var entries = ReadEntries(playerId);
            return new((int)Respones.OK, entries);
        }
        catch (Exception error)
        {
            Log.Error(error, $"Failed to load monster atlas for player {playerId}.");
            return new((int)Respones.SystemErr, Array.Empty<MonsterAtlasEntry>());
        }
    }

    private static MonsterAtlasEntry[] ReadEntries(long playerId)
    {
        var entity = GM_EntityMgr.Instance.Get(playerId);
        if (entity?.uMonsterAtlas != null) return entity.uMonsterAtlas;
        using var db = DBService.Instance.GetGameInstance();
        var entries = db.Queryable<Player_monster_atlas>().Where(row => row.player_id == playerId)
            .OrderBy(row => row.atlas_id).ToList()
            .Select(row => new MonsterAtlasEntry(row.atlas_id,
                new DateTimeOffset(DateTime.SpecifyKind(row.unlocked_at, DateTimeKind.Utc)).ToUnixTimeSeconds(),
                row.seen_version < 1)).ToArray();
        if (entity != null) entity.uMonsterAtlas = entries;
        return entries;
    }

    // Called after battle validation, inside its existing player lock and transaction.
    internal int[] UnlockLocked(SqlSugarClient db, long playerId, int type, int stageId, int result,
        int highestWave, int maximumWave, IReadOnlyList<MonsterEncounter> encounters, DateTime utcNow)
    {
        if (encounters == null || encounters.Count == 0 || encounters.Count > MonsterAtlasSettlement.MaxEncounters)
            return Array.Empty<int>();
        var config = configuration ?? throw new InvalidOperationException("Monster atlas configuration has not been loaded.");
        int eligibleWave = result == 1 ? maximumWave : Math.Min(maximumWave, highestWave + 1);
        var added = new List<int>();
        foreach (int atlasId in config.Resolve(type, stageId, eligibleWave, encounters))
        {
            int rows = db.Ado.ExecuteCommand(
                "INSERT IGNORE INTO player_monster_atlas(player_id,atlas_id,unlocked_at) VALUES(@playerId,@atlasId,@utcNow)",
                new { playerId, atlasId, utcNow });
            if (rows != 1) continue;
            added.Add(atlasId);
        }
        return added.ToArray();
    }

    public int MarkViewed(long playerId, int atlasId)
    {
        if (atlasId <= 0) return (int)Respones.InvalidParams;
        using var lease = PlayerOperationLock.Acquire(playerId);
        lock (lease.SyncRoot)
        {
            try
            {
                using var db = DBService.Instance.GetGameInstance();
                db.Ado.BeginTran();
                int changed;
                try
                {
                    if (db.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@playerId FOR UPDATE", new { playerId }).Count != 1)
                        throw new InvalidOperationException("Player does not exist.");
                    if (!db.Queryable<Player_monster_atlas>()
                        .Any(row => row.player_id == playerId && row.atlas_id == atlasId))
                    {
                        db.Ado.RollbackTran();
                        return (int)Respones.InvalidParams;
                    }

                    const long seenVersion = 1;
                    changed = db.Ado.ExecuteCommand(
                        "UPDATE player_monster_atlas SET seen_version=GREATEST(seen_version,@seenVersion) " +
                        "WHERE player_id=@playerId AND atlas_id=@atlasId AND seen_version<@seenVersion",
                        new { playerId, atlasId, seenVersion });
                    db.Ado.CommitTran();
                }
                catch
                {
                    db.Ado.RollbackTran();
                    throw;
                }
                if (changed > 0 && GM_EntityMgr.Instance.Get(playerId) is { } entity)
                    entity.uMonsterAtlas = null;
                return (int)Respones.OK;
            }
            catch (Exception error)
            {
                Log.Error(error, $"Failed to mark atlas entry {atlasId} viewed for player {playerId}.");
                return (int)Respones.SystemErr;
            }
        }
    }

    internal static void InvalidateCommitted(long playerId, IReadOnlyList<int> added)
    {
        if (added == null || added.Count == 0) return;
        if (GM_EntityMgr.Instance.Get(playerId) is { } entity)
            entity.uMonsterAtlas = null;
    }
}
