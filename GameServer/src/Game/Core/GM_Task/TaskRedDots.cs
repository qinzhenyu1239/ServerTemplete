using Framework.Core.Concurrency;
using Game.Core.EntityMgr;
using Game.Core.GM_Item;
using Game.Core.GM_RedDot;
using Game.Datas.DBEntities;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Core.GM_Task
{
    public sealed partial class GM_TaskMgr
    {
        private const int DailyTaskDot = 2011;
        private const int WeeklyTaskDot = 2012;
        private const int SevenDayTaskDot = 2013;
        private const int CompletionDot = 2014;
        private const int SpecialAchievementDot = 2015;

        private static int ActivityDot(int series) => series switch
        {
            102 => DailyTaskDot,
            103 => WeeklyTaskDot,
            101 => SevenDayTaskDot,
            _ => 0
        };

        private static IEnumerable<int> EnabledTaskDots()
        {
            var catalog = GM_RedDotMgr.Instance.Catalog;
            if (catalog == null) return Array.Empty<int>();
            return new[] { DailyTaskDot, WeeklyTaskDot, SevenDayTaskDot, CompletionDot, SpecialAchievementDot }
                .Where(catalog.IsEnabled);
        }

        // Called inside the same transaction that changes task or reward state.
        private bool SyncTaskRedDots(SqlSugarClient db, long playerId, DateTime utc)
        {
            if (configuration == null) return false;
            var desired = EnabledTaskDots().ToDictionary(id => id, _ => new Dictionary<long, bool>());
            if (desired.Count == 0) return false;

            var active = ActiveActivities(ReadPlayer(db, playerId), utc).ToArray();
            var tasks = ReadTasks(db, playerId, ScopeTasks(active, utc).ToArray());
            foreach (var task in tasks.Where(task => task.category == 2))
            {
                int nodeId = configuration.AchievementGroups.GetValueOrDefault(task.taskId) switch
                {
                    1 => CompletionDot,
                    2 => SpecialAchievementDot,
                    _ => 0
                };
                if (desired.TryGetValue(nodeId, out var instances))
                    instances.Add(task.taskId, task.state == Claimable);
            }

            var mapped = active.Where(value => desired.ContainsKey(ActivityDot(value.Activity.Series))).ToArray();
            if (mapped.Length > 0)
            {
                var claims = ReadActivityClaims(db, playerId,
                    mapped.Select(value => ((long)value.Activity.Id, value.Cycle)).ToArray());
                var balances = mapped.SelectMany(value => value.Activity.Rewards).Select(reward => reward.ItemId)
                    .Distinct().ToDictionary(id => id, id => GM_ItemMgr.Instance.ReadEffectiveActivityPoints(db, playerId, id, utc));
                foreach (var value in mapped)
                {
                    var activity = value.Activity;
                    var instances = desired[ActivityDot(activity.Series)];
                    foreach (var task in tasks.Where(task => task.category == 5 &&
                        task.periodId == activity.Id && task.cycleStartAt == value.Cycle))
                        instances.Add(task.taskId, task.state == Claimable);

                    foreach (var reward in activity.Rewards)
                        instances.Add(-((long)reward.Id),
                            !claims.Contains((activity.Type, (long)activity.Id, value.Cycle, reward.Id)) &&
                            balances[reward.ItemId] >= reward.Threshold);
                }
            }

            bool changed = false;
            var nodeIds = desired.Keys.ToArray();
            var persisted = db.Queryable<Playerreddot>()
                .Where(row => row.playerId == playerId && nodeIds.Contains(row.nodeId)).ToList().ToLookup(row => row.nodeId);
            long now = new DateTimeOffset(utc).ToUnixTimeSeconds();
            foreach (var pair in desired)
            {
                int nodeId = pair.Key;
                var rows = persisted[nodeId].ToDictionary(row => row.instanceId);
                var missing = new List<Playerreddot>();
                foreach (var instance in pair.Value)
                {
                    if (!rows.TryGetValue(instance.Key, out var row))
                    {
                        missing.Add(new Playerreddot
                        {
                            playerId = playerId, nodeId = nodeId, instanceId = instance.Key,
                            isActive = instance.Value ? (byte)1 : (byte)0, updateTime = now
                        });
                    }
                    else if ((row.isActive != 0) != instance.Value)
                    {
                        db.Ado.ExecuteCommand(
                            "UPDATE playerreddot SET isActive=@active,updateTime=@now " +
                            "WHERE playerId=@pid AND nodeId=@nid AND instanceId=@instanceId",
                            new { pid = playerId, nid = nodeId, instanceId = instance.Key, active = instance.Value, now });
                    }
                }
                if (missing.Count > 0) db.Insertable(missing).ExecuteCommand();
                var stale = rows.Keys.Where(id => id != 0 && !pair.Value.ContainsKey(id)).ToArray();
                if (stale.Length > 0)
                    db.Deleteable<Playerreddot>().Where(row => row.playerId == playerId &&
                        row.nodeId == nodeId && stale.Contains(row.instanceId)).ExecuteCommand();

                bool visible = pair.Value.Values.Any(value => value);
                if (rows.TryGetValue(0, out var previous) && (previous.isActive != 0) == visible) continue;
                GM_RedDotMgr.Instance.WriteBusinessState(db, playerId, nodeId, visible);
                changed = true;
            }
            return changed;
        }

        internal void RefreshTaskRedDotsForCurrentPeriods(long playerId)
        {
            if (configuration == null || !EnabledTaskDots().Any()) return;
            using var lease = PlayerOperationLock.Acquire(playerId);
            lock (lease.SyncRoot)
            {
                var entity = GM_EntityMgr.Instance.Get(playerId);
                if (entity == null) return;

                DateTime utc = DateTime.UtcNow;
                var periods = GetActiveActivities(playerId, utc)
                    .Where(activity => ActivityDot(activity.Activity.Series) != 0)
                    .OrderBy(activity => activity.Activity.Id)
                    .Select(activity => (activity.Activity.Id, activity.Cycle, activity.OpenDay))
                    .ToArray();
                if (entity.TaskRedDotPeriods?.SequenceEqual(periods) == true) return;

                bool changed = InTransaction(db =>
                {
                    GM_RedDotMgr.LockPlayer(db, playerId);
                    return SyncTaskRedDots(db, playerId, utc);
                });
                entity.TaskRedDotPeriods = periods;
                if (changed) GM_RedDotMgr.Instance.PublishCommitted(playerId);
            }
        }

        private static void PublishTaskRedDots(long playerId)
        {
            if (EnabledTaskDots().Any()) GM_RedDotMgr.Instance.PublishCommitted(playerId);
        }
    }
}
