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
        using (lease.Enter()) return GetLocked(playerId);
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

    // The player/atlas primary key makes each row one unlock, including viewed entries.
    internal int TaskUnlockCount(long playerId, SqlSugarClient transaction)
    {
        if (transaction == null) return ReadEntries(playerId).Length;
        return transaction.Queryable<Player_monster_atlas>().Where(row => row.player_id == playerId).Count();
    }

    private static MonsterAtlasEntry[] ReadEntries(long playerId)
    {
        var entity = GM_EntityMgr.Instance.Get(playerId);
        if (entity?.uMonsterAtlas != null) return entity.uMonsterAtlas;
        using var dbLease = DBService.Instance.RentGame();
        var db = dbLease.Client;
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
        var ids = config.Resolve(type, stageId, eligibleWave, encounters);
        // Unlocks are permanent. Both sequences are sorted. A missing ID
        // still goes through INSERT IGNORE to handle concurrent sessions.
        if (GM_EntityMgr.Instance.Get(playerId)?.uMonsterAtlas is { Length: > 0 } known)
        {
            int index = 0, count = 0;
            foreach (int id in ids)
            {
                while (index < known.Length && known[index].AtlasId < id) index++;
                if (index == known.Length || known[index].AtlasId != id) ids[count++] = id;
            }
            if (count != ids.Length) Array.Resize(ref ids, count);
        }
        if (ids.Length == 0) return ids;
        const string insert = "INSERT IGNORE INTO player_monster_atlas(player_id,atlas_id,unlocked_at) ";
        if (ids.Length == 1)
            return db.Ado.ExecuteCommand(insert + "VALUES(@playerId,@atlasId,@utcNow)",
                new { playerId, atlasId = ids[0], utcNow }) == 1 ? ids : Array.Empty<int>();

        // Preserve the per-ID insert result on retries, even when a batch mixes
        // newly unlocked and existing entries. Use one network trip per batch.
        var added = new List<int>();
        foreach (var batch in ids.Chunk(64))
        {
            var sql = new System.Text.StringBuilder();
            var args = new List<SugarParameter> { new("@playerId", playerId), new("@utcNow", utcNow) };
            for (int i = 0; i < batch.Length; i++)
            {
                sql.Append(insert).Append($"VALUES(@playerId,@id{i},@utcNow);SELECT ROW_COUNT();");
                args.Add(new SugarParameter($"@id{i}", batch[i]));
            }
            using var reader = db.Ado.GetDataReader(sql.ToString(), args.ToArray());
            for (int i = 0; i < batch.Length; i++)
            {
                if ((i != 0 && !reader.NextResult()) || !reader.Read())
                    throw new InvalidOperationException("Missing atlas insert result.");
                if (reader.GetInt64(0) == 1) added.Add(batch[i]);
            }
        }
        return added.ToArray();
    }

    internal const int MaxViewedBatch = 64;

    public int MarkViewedBatch(long playerId, IReadOnlyList<int> atlasIds)
    {
        if (atlasIds == null || atlasIds.Count is 0 or > MaxViewedBatch || atlasIds.Any(id => id <= 0))
            return (int)Respones.InvalidParams;
        var ids = atlasIds.Distinct().OrderBy(id => id).ToArray();
        if (ids.Length == 1) return MarkViewed(playerId, ids[0]);

        using var lease = PlayerOperationLock.Acquire(playerId);
        using (lease.Enter())
        {
            try
            {
                var entity = GM_EntityMgr.Instance.Get(playerId);
                var entries = entity?.uMonsterAtlas;
                if (entries != null && ids.All(id => Array.Exists(entries, e => e.AtlasId == id && !e.HasNew)))
                    return (int)Respones.OK;

                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                var args = ids.Select((id, i) => new SugarParameter($"@id{i}", id))
                    .Append(new SugarParameter("@playerId", playerId)).ToArray();
                string filter = "player_id=@playerId AND atlas_id IN (" +
                    string.Join(",", ids.Select((_, i) => $"@id{i}")) + ")";
                db.Ado.BeginTran();
                try
                {
                    var versions = db.Ado.SqlQuery<int>(
                        "SELECT a.seen_version FROM player_monster_atlas a JOIN player p ON p.id=a.player_id " +
                        "WHERE " + filter + " ORDER BY a.atlas_id FOR UPDATE", args);
                    if (versions.Count != ids.Length)
                    {
                        db.Ado.RollbackTran();
                        return (int)Respones.InvalidParams;
                    }
                    int unseen = versions.Count(version => version < 1);
                    if (unseen > 0 && db.Ado.ExecuteCommand(
                        "UPDATE player_monster_atlas SET seen_version=1 WHERE " + filter + " AND seen_version<1", args) != unseen)
                        throw new InvalidOperationException("Incomplete atlas batch.");
                    db.Ado.CommitTran();
                }
                catch
                {
                    db.Ado.RollbackTran();
                    throw;
                }
                if (entries != null)
                {
                    var updated = (MonsterAtlasEntry[])entries.Clone();
                    int matched = 0;
                    for (int i = 0; i < updated.Length; i++)
                    {
                        if (Array.BinarySearch(ids, updated[i].AtlasId) < 0) continue;
                        updated[i] = updated[i] with { HasNew = false };
                        matched++;
                    }
                    entity.uMonsterAtlas = matched == ids.Length ? updated : null;
                }
                return (int)Respones.OK;
            }
            catch (Exception error)
            {
                if (GM_EntityMgr.Instance.Get(playerId) is { } entity) entity.uMonsterAtlas = null;
                Log.Error(error, $"Failed to mark atlas entries viewed for player {playerId}.");
                return (int)Respones.SystemErr;
            }
        }
    }

    public int MarkViewed(long playerId, int atlasId)
    {
        if (atlasId <= 0) return (int)Respones.InvalidParams;
        using var lease = PlayerOperationLock.Acquire(playerId);
        using (lease.Enter())
        {
            try
            {
                // Seen is monotonic. A cached positive result is sufficient, but
                // a missing entry may have just been unlocked by another session.
                if (GM_EntityMgr.Instance.Get(playerId)?.uMonsterAtlas is { } entries &&
                    Array.Exists(entries, entry => entry.AtlasId == atlasId && !entry.HasNew))
                    return (int)Respones.OK;

                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                // One atomic statement covers ownership, unlock and the version guard.
                var key = new { playerId, atlasId };
                int changed = db.Ado.ExecuteCommand(
                    "UPDATE player_monster_atlas a JOIN player p ON p.id=a.player_id " +
                    "SET a.seen_version=1 WHERE p.id=@playerId AND a.atlas_id=@atlasId AND a.seen_version<1", key);
                if (changed == 0)
                {
                    var seen = db.Ado.SqlQuery<int>(
                        "SELECT EXISTS(SELECT 1 FROM player_monster_atlas a WHERE a.player_id=p.id " +
                        "AND a.atlas_id=@atlasId AND a.seen_version>=1) FROM player p WHERE p.id=@playerId", key);
                    if (seen.Count == 0) return (int)Respones.SystemErr;
                    if (seen[0] == 0) return (int)Respones.InvalidParams;
                }
                else if (changed != 1) throw new InvalidOperationException("Unexpected atlas update count.");
                SyncViewed(playerId, atlasId);
                return (int)Respones.OK;
            }
            catch (Exception error)
            {
                if (GM_EntityMgr.Instance.Get(playerId) is { } entity) entity.uMonsterAtlas = null;
                Log.Error(error, $"Failed to mark atlas entry {atlasId} viewed for player {playerId}.");
                return (int)Respones.SystemErr;
            }
        }
    }

    private static void SyncViewed(long playerId, int atlasId)
    {
        var entity = GM_EntityMgr.Instance.Get(playerId);
        if (entity?.uMonsterAtlas is not { } entries) return;
        int index = Array.FindIndex(entries, entry => entry.AtlasId == atlasId);
        if (index < 0)
        {
            entity.uMonsterAtlas = null;
            return;
        }
        if (!entries[index].HasNew) return;
        // A previous response may still hold the original array.
        var updated = (MonsterAtlasEntry[])entries.Clone();
        updated[index] = entries[index] with { HasNew = false };
        entity.uMonsterAtlas = updated;
    }

    internal static void SyncCommittedUnlocks(long playerId, IReadOnlyList<int> added, DateTime unlockedAt)
    {
        if (added == null || added.Count == 0) return;
        var entity = GM_EntityMgr.Instance.Get(playerId);
        if (GM_ConfigMgr.Instance.Current.Tasks?.HasMonsterAtlasTasks == true)
            entity?.uOnlineTime?.NotifyChange();
        if (entity?.uMonsterAtlas is not { } previous) return;
        long unix = new DateTimeOffset(DateTime.SpecifyKind(unlockedAt, DateTimeKind.Utc)).ToUnixTimeSeconds();
        // Both inputs are ordered. Do not mutate an array held by an earlier response.
        var merged = new MonsterAtlasEntry[previous.Length + added.Count];
        int i = 0, j = 0;
        while (i < previous.Length || j < added.Count)
        {
            int next = i + j;
            if (j == added.Count || (i < previous.Length && previous[i].AtlasId < added[j]))
                merged[next] = previous[i++];
            else if (i == previous.Length || previous[i].AtlasId > added[j])
                merged[next] = new MonsterAtlasEntry(added[j++], unix, true);
            else
            {
                InvalidateCommitted(playerId, added);
                return;
            }
        }
        entity.uMonsterAtlas = merged;
    }

    internal static void InvalidateCommitted(long playerId, IReadOnlyList<int> added)
    {
        if (added == null || added.Count == 0) return;
        if (GM_EntityMgr.Instance.Get(playerId) is { } entity)
            entity.uMonsterAtlas = null;
    }
}
