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
    private MonsterAtlasConfiguration configuration;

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
            return new((int)Respones.OK, ReadEntries(playerId));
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
                new DateTimeOffset(DateTime.SpecifyKind(row.unlocked_at, DateTimeKind.Utc)).ToUnixTimeSeconds())).ToArray();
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
            if (rows == 1) added.Add(atlasId);
        }
        return added.ToArray();
    }

    internal static void InvalidateCommitted(long playerId, IReadOnlyList<int> added)
    {
        if (added?.Count > 0 && GM_EntityMgr.Instance.Get(playerId) is { } entity)
            entity.uMonsterAtlas = null;
    }
}
