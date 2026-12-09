using System;
using System.Collections.Generic;
using System.Linq;
using Framework.Core.Concurrency;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_RedDot;
using Game.Datas.DBEntities;
using SqlSugar;

namespace Game.Core.GM_MonsterAtlas;

public sealed class GM_MonsterAtlasMgr
{
    public static GM_MonsterAtlasMgr Instance { get; } = new();
    private static readonly NLog.Logger Log = NLog.LogManager.GetCurrentClassLogger();
    private const int NewAtlasNodeId = 4001;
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
            var entries = ReadEntries(playerId);
            if (!RedDotEnabled || entries.Length == 0) return new((int)Respones.OK, entries);
            using var db = DBService.Instance.GetGameInstance();
            var unseen = db.Queryable<Playerreddot>().Where(row => row.playerId == playerId &&
                row.nodeId == NewAtlasNodeId && row.instanceId > 0 && row.isActive != 0)
                .Select(row => row.instanceId).ToList().ToHashSet();
            return new((int)Respones.OK,
                entries.Select(row => row with { HasNew = unseen.Contains(row.AtlasId) }).ToArray());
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
            if (rows != 1) continue;
            added.Add(atlasId);
            if (RedDotEnabled)
                db.Ado.ExecuteCommand(
                    "INSERT INTO playerreddot(playerId,nodeId,instanceId,isActive,seenVersion,updateTime) " +
                    "VALUES(@playerId,@nodeId,@atlasId,1,0,@now)",
                    new { playerId, nodeId = NewAtlasNodeId, atlasId, now = new DateTimeOffset(utcNow).ToUnixTimeSeconds() });
        }
        if (added.Count > 0 && RedDotEnabled) WriteSummary(db, playerId, true);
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
                    GM_RedDotMgr.LockPlayer(db, playerId);
                    if (!db.Queryable<Player_monster_atlas>()
                        .Any(row => row.player_id == playerId && row.atlas_id == atlasId))
                    {
                        db.Ado.RollbackTran();
                        return (int)Respones.InvalidParams;
                    }

                    changed = RedDotEnabled ? db.Ado.ExecuteCommand(
                        "UPDATE playerreddot SET isActive=0,updateTime=@now " +
                        "WHERE playerId=@playerId AND nodeId=@nodeId AND instanceId=@atlasId AND isActive<>0",
                        new { playerId, nodeId = NewAtlasNodeId, atlasId, now = DateTimeOffset.UtcNow.ToUnixTimeSeconds() }) : 0;
                    if (changed > 0)
                        WriteSummary(db, playerId, db.Queryable<Playerreddot>().Any(row => row.playerId == playerId &&
                            row.nodeId == NewAtlasNodeId && row.instanceId > 0 && row.isActive != 0));
                    db.Ado.CommitTran();
                }
                catch
                {
                    db.Ado.RollbackTran();
                    throw;
                }
                if (changed > 0) GM_RedDotMgr.Instance.PublishCommitted(playerId);
                return (int)Respones.OK;
            }
            catch (Exception error)
            {
                Log.Error(error, $"Failed to mark atlas entry {atlasId} viewed for player {playerId}.");
                return (int)Respones.SystemErr;
            }
        }
    }

    private static bool RedDotEnabled => GM_RedDotMgr.Instance.Catalog?.IsEnabled(NewAtlasNodeId) == true;

    private static void WriteSummary(SqlSugarClient db, long playerId, bool active)
    {
        var previous = db.Queryable<Playerreddot>().First(row => row.playerId == playerId &&
            row.nodeId == NewAtlasNodeId && row.instanceId == 0);
        if (previous == null || (previous.isActive != 0) != active)
            GM_RedDotMgr.Instance.WriteBusinessState(db, playerId, NewAtlasNodeId, active);
    }

    internal static void InvalidateCommitted(long playerId, IReadOnlyList<int> added)
    {
        if (added == null || added.Count == 0) return;
        if (GM_EntityMgr.Instance.Get(playerId) is { } entity)
            entity.uMonsterAtlas = null;
        if (RedDotEnabled) GM_RedDotMgr.Instance.PublishCommitted(playerId);
    }
}
