using Game.Datas.DBEntities;
using Game.Datas.Messages;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Core.GM_Task;

public sealed partial class GM_TaskMgr
{
    internal DateTime? FirstOnlineUnlock(Player player, DateTime start)
    {
        var config = configuration;
        if (config == null) return null;
        var created = DateTimeOffset.FromUnixTimeSeconds(player.createTime).UtcDateTime;
        return config.Activities.Where(a => a.Enabled && a.OpenHours > 0 &&
                config.ActivityTasks(a.Id).Any(row => row.Task.Type == 18))
            .Select(a => (DateTime?)created.AddHours(a.OpenHours)).Where(time => time > start).Min();
    }

    // The caller holds the player operation lock and the player row lock for the transaction.
    internal PendingProgress ApplyLoginDayLocked(SqlSugarClient db, Player player, DateTime utc)
    {
        if (configuration == null) return default;
        var increments = ScopeTasks(ActiveActivities(player, utc), utc)
            .Where(scope => scope.Task.Type == 23).Select(scope => (scope, 1L)).ToArray();
        return ApplySessionProgress(db, player, increments, utc, oncePerDay: true);
    }

    internal PendingProgress ApplyOnlineTimeLocked(SqlSugarClient db, Player player, DateTime sessionStartUtc,
        DateTime settledUtc, DateTime throughUtc)
    {
        var config = configuration;
        if (config == null) return default;
        var increments = OnlineMinuteDeltas(config, player, sessionStartUtc, settledUtc, throughUtc);
        return ApplySessionProgress(db, player, increments, throughUtc, oncePerDay: false);
    }

    private static PendingProgress ApplySessionProgress(SqlSugarClient db, Player player,
        IReadOnlyCollection<(TaskScope Scope, long Amount)> increments, DateTime utc, bool oncePerDay)
    {
        if (increments.Count == 0) return default;

        var scopes = increments.Select(entry => entry.Scope).ToArray();
        var updates = oncePerDay ? new Dictionary<(int, long, long, int), DateTime>() : null;
        DateTime todayUtc = TaskConfiguration.BusinessDate(utc) - TaskConfiguration.BusinessOffset;
        var snapshot = ReadTaskSnapshot(db, player.id, GetTaskPeriods(scopes),
            taskIds: scopes.Select(scope => scope.Task.Id).Distinct().ToArray(), updatedAt: updates);
        var changed = new List<TaskProgressState>(scopes.Length);
        foreach (var (scope, amount) in increments)
        {
            long previous = snapshot.Progress.GetValueOrDefault(scope.Key);
            if (previous >= scope.Task.Target || snapshot.TaskClaims.Contains(scope.Key)) continue;
            // A late retry must never move the last credited day backwards.
            if (updates != null && updates.TryGetValue(scope.Key, out var last) && last >= todayUtc) continue;
            long progress = previous + Math.Min(amount, scope.Task.Target - previous);
            changed.Add(MapTask(ProgressView(scope, progress, false)));
        }
        SaveProgress(db, player.id, changed, utc);
        return new PendingProgress(player.id, changed);
    }

    internal static IReadOnlyCollection<(TaskScope Scope, long Minutes)> OnlineMinuteDeltas(
        TaskConfiguration config, Player player, DateTime sessionStartUtc, DateTime settledUtc, DateTime throughUtc)
    {
        if (settledUtc < sessionStartUtc) settledUtc = sessionStartUtc;
        if (throughUtc <= settledUtc || throughUtc - sessionStartUtc < TimeSpan.FromMinutes(1))
            return Array.Empty<(TaskScope, long)>();

        // Subtract completed minute counts measured from the same origin. An intermediate
        // save cannot discard seconds, while a new connection or cycle always starts fresh.
        static long Minutes(long origin, DateTime from, DateTime to) =>
            (to.Ticks - origin) / TimeSpan.TicksPerMinute - (from.Ticks - origin) / TimeSpan.TicksPerMinute;

        var deltas = new Dictionary<(int, long, long, int), (TaskScope Scope, long Minutes)>();
        long regular = Minutes(sessionStartUtc.Ticks, settledUtc, throughUtc);
        if (regular > 0)
            foreach (var task in config.RegularTasks(0))
            {
                if (task.Type != 18) continue;
                var scope = new TaskScope(task, TaskConfiguration.Period(task.Category, settledUtc), 0, 0, 0);
                deltas.Add(scope.Key, (scope, regular));
            }

        var created = DateTimeOffset.FromUnixTimeSeconds(player.createTime).UtcDateTime;
        DateTime from = settledUtc;
        while (from < throughUtc)
        {
            // Every cycle and configured date starts at a business midnight. The player's
            // hours-since-creation gate can also change the active group in the middle of a day.
            DateTime midnight = new DateTimeOffset(TaskConfiguration.BusinessDate(from).AddDays(1),
                TaskConfiguration.BusinessOffset).UtcDateTime;
            DateTime to = throughUtc < midnight ? throughUtc : midnight;
            foreach (var activity in config.Activities)
            {
                if (!activity.Enabled || activity.OpenHours == 0) continue;
                DateTime unlock = created.AddHours(activity.OpenHours);
                if (unlock > from && unlock < to) to = unlock;
            }
            foreach (var active in ActiveActivities(config, player, from))
            {
                var activity = active.Activity;
                long origin = Math.Max(sessionStartUtc.Ticks, activity.StartsAt.Ticks);
                origin = Math.Max(origin, created.AddHours(activity.OpenHours).Ticks);
                if (activity.Cycle != 0)
                    origin = Math.Max(origin, DateTimeOffset.FromUnixTimeSeconds(active.Cycle).UtcDateTime.Ticks);
                long minutes = Minutes(origin, from, to);
                if (minutes <= 0) continue;
                foreach (var (task, day) in config.ActivityTasks(activity.Id))
                {
                    if (task.Type != 18) continue;
                    var scope = new TaskScope(task, activity.Id, active.Cycle, day, active.OpenDay);
                    // Weekly and fixed activities may span several daily slices under one key.
                    deltas[scope.Key] = (scope, deltas.GetValueOrDefault(scope.Key).Minutes + minutes);
                }
            }
            from = to;
        }
        return deltas.Values;
    }
}
