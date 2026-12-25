using Game.Core.GM_Config;
using Game.Core.GM_SkillUpgrade;
using Game.Core.GM_Trap;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Battle;
using Game.Core.GM_Item;
using Game.Datas.DBEntities;
using Game.Datas.GMEntities;
using Game.Datas.Messages;
using NLog;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace Game.Core.GM_Task
{
    public sealed partial class GM_TaskMgr
    {
        public static GM_TaskMgr Instance { get; } = new();
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();
        private const short ReportOperation = 3;
        private const int Locked = 1, InProgress = 2, Claimable = 3, Claimed = 4;
        private static readonly JsonSerializerOptions SnapshotOptions = new() { IncludeFields = true };
        private TaskConfiguration configuration
        { get => GM_ConfigMgr.Instance.Current.Tasks; set => GM_ConfigMgr.Instance.Writable.Tasks = value; }

        internal void Init() => configuration = TaskConfiguration.Load();

        public void ApplyTaskProgress(long playerId, params TaskProgressEvent[] events) =>
            InPlayerTransaction(playerId, db => ApplyTaskProgressLocked(db, playerId, DateTime.UtcNow, events),
                result => result.Count > 0);

        // Callers owning a transaction synchronize or invalidate the component after commit.
        public List<TaskProgressState> ApplyTaskProgressLocked(SqlSugarClient db, long playerId, DateTime utc,
            params TaskProgressEvent[] events)
        {
            if (configuration == null || events.Length == 0) return new();
            return ApplyProgress(db, ReadPlayer(db, playerId), utc, events);
        }

        // The caller holds the player lock and supplies the current baseLevel and createTime.
        internal PendingProgress ApplyTaskProgressForPlayerLocked(SqlSugarClient db, Player player,
            DateTime utc, params TaskProgressEvent[] events) =>
            new(player.id, ApplyProgress(db, player, utc, events));

        private List<TaskProgressState> ApplyProgress(SqlSugarClient db, Player player,
            DateTime utc, TaskProgressEvent[] events)
        {
            if (configuration == null || events.Length == 0) return new();
            long playerId = player.id;
            var active = ActiveActivities(player, utc).ToArray();
            var changed = new List<TaskProgressState>();
            var levels = new LevelProgress(player, db);
            var scopes = ScopeTasks(active, utc).Where(scope => events.Any(scope.Task.Matches)).ToArray();
            if (scopes.Length == 0) return changed;
            var periods = GetTaskPeriods(scopes);
            var snapshot = ReadTaskSnapshot(db, playerId, periods);
            foreach (var scope in scopes)
            {
                var definition = scope.Task;
                var key = (definition.Category, scope.Period, scope.Cycle, definition.Id);
                long progress = snapshot.Progress.GetValueOrDefault(key);
                long original = progress;
                if (snapshot.TaskClaims.Contains(key)) continue;
                if (definition.Type is 1 or 3 or 7)
                    progress = levels.Resolve(definition, original);
                else
                {
                    if (progress >= definition.Target) continue;
                    foreach (var value in events)
                    {
                        if (!definition.Matches(value)) continue;
                        if (definition.Type is 9 or 10)
                            progress = Math.Min(definition.Target, value.Amount);
                        else
                            progress += Math.Min(definition.Target - progress, value.Amount);
                        if (progress >= definition.Target) break;
                    }
                }
                if (progress == original) continue;
                changed.Add(MapTask(ProgressView(scope, progress, false)));
            }
            SaveProgress(db, playerId, changed, utc);
            return changed;
        }

        internal ResUpdateTaskProgress UpdateTaskProgress(long playerId, ReqUpdateTaskProgress request)
        {
            bool changed = false;
            try
            {
                return InPlayerTransaction(playerId, db =>
                {
                    string hash = OperationRequestHasher.Compute(
                        string.Join(";", request.taskProgress.OrderBy(entry => entry.Key)
                            .Select(entry => FormattableString.Invariant($"{entry.Key}:{entry.Value}"))));
                    var previous = GM_BattleMgr.Instance.TryBegin<ProgressReportResult>(db, playerId, request.operationId,
                        ReportOperation, 0, hash);
                    if (previous != null) return previous.ToMessage();
                    var result = new ProgressReportResult
                    {
                        Tasks = ApplyReportedProgress(db, playerId, request.taskProgress)
                    };
                    changed = result.Tasks.Count > 0;
                    GM_BattleMgr.Instance.Complete(db, playerId, request.operationId, 0,
                        (int)Respones.OK, result);
                    return result.ToMessage();
                }, _ => changed);
            }
            catch (IdempotentOperationConflictException)
            {
                return new ResUpdateTaskProgress { status = (int)Respones.EconomicOperationConflict, errorMessage = "操作编号已用于其他请求。" };
            }
            catch (TaskRequestException error)
            {
                return new ResUpdateTaskProgress { status = (int)Respones.InvalidParams, errorMessage = error.Message };
            }
        }

        private List<TaskProgressState> ApplyReportedProgress(SqlSugarClient db, long playerId,
            IReadOnlyDictionary<int, long> increments)
        {
            DateTime utc = DateTime.UtcNow;
            var scopes = ScopeTasks(ActiveActivities(ReadPlayer(db, playerId), utc), utc)
                .Where(scope => increments.ContainsKey(scope.Task.Id) && scope.Task.Type is not (1 or 3 or 5 or 7 or 20 or 29 or 35 or 36))
                .ToArray();
            if (scopes.Select(scope => scope.Task.Id).Distinct().Count() != increments.Count)
                throw new TaskRequestException("包含无效任务或仅由服务端更新的任务。");

            var periods = GetTaskPeriods(scopes);
            var snapshot = ReadTaskSnapshot(db, playerId, periods);
            var changed = new List<TaskProgressState>();
            foreach (var scope in scopes)
            {
                var task = scope.Task;
                var key = (task.Category, scope.Period, scope.Cycle, task.Id);
                long progress = snapshot.Progress.GetValueOrDefault(key);
                if (progress >= task.Target || snapshot.TaskClaims.Contains(key)) continue;
                long increment = increments[task.Id];
                changed.Add(MapTask(ProgressView(scope, progress + Math.Min(increment, task.Target - progress), false)));
            }
            SaveProgress(db, playerId, changed, utc);
            return changed;
        }

        // Preserve task order and the caller's transaction, including on a multi-batch rollback.
        private static void SaveProgress(SqlSugarClient db, long playerId, List<TaskProgressState> changed, DateTime utc)
        {
            const int batchSize = 128;
            for (int start = 0; start < changed.Count; start += batchSize)
            {
                int count = Math.Min(batchSize, changed.Count - start);
                var values = new string[count];
                var args = new List<SugarParameter>(2 + 5 * count) { new("@playerId", playerId), new("@utc", utc) };
                for (int i = 0; i < count; i++)
                {
                    var row = changed[start + i];
                    string completed = row.progress >= row.target ? "@utc" : "NULL";
                    values[i] = $"(@playerId,@category{i},@period{i},@cycle{i},@task{i},@progress{i},{completed},@utc)";
                    args.Add(new SugarParameter($"@category{i}", row.category));
                    args.Add(new SugarParameter($"@period{i}", row.periodId));
                    args.Add(new SugarParameter($"@cycle{i}", row.cycleStartAt));
                    args.Add(new SugarParameter($"@task{i}", row.taskId));
                    args.Add(new SugarParameter($"@progress{i}", row.progress));
                }
                int affected = db.Ado.ExecuteCommand(
                    "INSERT INTO player_task_progress(player_id,task_category,period_id,cycle_start_at,task_id,progress,completed_at,updated_at) VALUES " +
                    string.Join(",", values) +
                    " ON DUPLICATE KEY UPDATE progress=VALUES(progress),completed_at=IF(VALUES(completed_at) IS NULL,NULL,COALESCE(completed_at,VALUES(completed_at))),updated_at=VALUES(updated_at)",
                    args.ToArray());
                if (affected < 0 || affected > 2 * count)
                    throw new InvalidOperationException("Invalid task progress update count.");
            }
        }

        private sealed class ProgressReportResult
        {
            [System.Text.Json.Serialization.JsonIgnore]
            public List<TaskProgressState> Tasks { get; set; } = new();

            // The battle operation serializer uses properties. Keep protobuf fields in the nested JSON snapshot.
            public string TaskSnapshot
            {
                get => JsonSerializer.Serialize(Tasks, SnapshotOptions);
                set => Tasks = JsonSerializer.Deserialize<List<TaskProgressState>>(value, SnapshotOptions) ?? new();
            }

            internal ResUpdateTaskProgress ToMessage() =>
                new() { status = (int)Respones.OK, tasks = Tasks };
        }

        internal List<TaskProgressState> GetTasks(long playerId, int category, int taskId = 0) =>
            GetTaskViews(playerId, category, taskId).Select(MapTask).ToList();

        internal List<TaskProgressView> GetTaskViews(long playerId, int category, int taskId) =>
            WithPlayerLock(playerId, () => GetTaskViewsLocked(playerId, category, taskId));

        private List<TaskProgressView> GetTaskViewsLocked(long playerId, int category, int taskId)
        {
            DateTime now = DateTime.UtcNow;
            var player = GetTaskPlayer(playerId);
            var active = ActiveActivities(player, now).ToArray();
            var requested = ScopeTasks(active, now, category, taskId).ToArray();
            if (requested.Length == 0) return new();
            // Full online refreshes also request activity rewards. Include their claims in
            // the cold snapshot only, so a task cache hit never triggers a speculative read.
            var state = GetTaskState(playerId, GetCurrentPeriods(configuration, active, now),
                preloadActivities: category == 0 && taskId == 0 ? active : null);
            return ProgressViews(requested, state.Progress, state.TaskClaims, new LevelProgress(player)).ToList();
        }

        internal List<TaskActivityState> GetActivities(long playerId, int activityType, int activityId = 0,
            bool compact = false, long taskStamp = 0) =>
            WithPlayerLock(playerId, () => GetActivitiesLocked(playerId, activityType, activityId, compact, taskStamp));

        private List<TaskActivityState> GetActivitiesLocked(long playerId, int activityType, int activityId, bool compact, long taskStamp)
        {
            DateTime now = DateTime.UtcNow;
            var player = GetTaskPlayer(playerId);
            var allActivities = ActiveActivities(player, now).ToArray();
            var active = activityType == 0 && activityId == 0 ? allActivities :
                allActivities.Where(value => (activityType == 0 || value.Activity.Type == activityType) &&
                    (activityId == 0 || value.Activity.Id == activityId)).ToArray();
            if (active.Length == 0) return new();
            // The client stamp covers all active tasks, even for a single-activity response.
            var scopes = ScopeTasks(compact && taskStamp != 0 ? allActivities : active, now, category: 5);
            var activityPeriods = GetActivityPeriods(allActivities);
            var state = GetTaskState(playerId, GetCurrentPeriods(configuration, allActivities, now), activityPeriods);
            var tasks = ProgressViews(scopes, state.Progress, state.TaskClaims, new LevelProgress(player)).ToArray();
            var itemIds = active.Length == 1 ? active[0].Activity.RewardItemIds :
                active.SelectMany(value => value.Activity.RewardItemIds).Distinct().ToArray();
            var balances = GM_ItemMgr.Instance.GetQuantitiesLocked(playerId, itemIds, now, settleExpired: true);
            return MapActivities(active, tasks, balances, state.ActivityClaims, compact, taskStamp);
        }

        internal static List<TaskActivityState> MapActivities(ActiveActivity[] active, TaskProgressView[] tasks,
            IReadOnlyDictionary<int, long> balances, HashSet<(int, long, long, int)> claims, bool compact, long taskStamp)
        {
            bool reuse = compact && taskStamp != 0 && taskStamp == ActivityTaskStamp(tasks);
            var byCycle = reuse ? null : tasks.ToLookup(task => (task.Period, task.Cycle));
            var result = new List<TaskActivityState>(active.Length);
            foreach (var value in active)
            {
                var activity = value.Activity;
                var row = new TaskActivityState
                {
                    activityId = activity.Id, activityType = activity.Type, periodId = activity.Id, cycleStartAt = value.Cycle,
                    openDay = value.OpenDay, endsAtUnix = Math.Min(new DateTimeOffset(activity.EndsAt).ToUnixTimeSeconds(),
                        TaskConfiguration.CycleEnd(activity.Cycle, value.Cycle)),
                    reuseTasks = reuse, localRewards = compact
                };
                if (!reuse)
                {
                    var cycleTasks = byCycle[(activity.Id, value.Cycle)];
                    if (compact) row.groups = GroupProgress(cycleTasks);
                    else
                    {
                        if (cycleTasks.TryGetNonEnumeratedCount(out int count)) row.tasks.EnsureCapacity(count);
                        foreach (var task in cycleTasks) row.tasks.Add(MapTask(task));
                    }
                }
                row.rewards.EnsureCapacity(activity.Rewards.Count);
                foreach (var reward in activity.Rewards)
                {
                    long points = balances[reward.ItemId];
                    var entry = new ActivityRewardState
                    {
                        rewardId = reward.Id, itemId = reward.ItemId, requiredPoints = reward.Threshold,
                        points = points,
                        state = claims.Contains((activity.Type, (long)activity.Id, value.Cycle, reward.Id)) ? Claimed :
                            points >= reward.Threshold ? Claimable : InProgress
                    };
                    if (!compact) CopyRewards(reward.OrderedRewards, entry.rewards);
                    row.rewards.Add(entry);
                }
                result.Add(row);
            }
            return result;
        }

        internal static long ActivityTaskStamp(IEnumerable<TaskProgressView> rows) =>
            SnapshotStamp.Tasks(rows.Select(r => (r.Period, r.Cycle, r.Day, r.Task.Id, r.Progress, r.State)));

        // Every scope is a replacement, including scopes with no exceptions.
        internal static List<TaskProgressScope> SparseProgress(IEnumerable<TaskProgressView> rows)
        {
            var scopes = new List<TaskProgressScope>();
            TaskProgressScope scope = null;
            foreach (var row in rows)
            {
                if (scope == null || scope.category != row.Task.Category || scope.periodId != row.Period ||
                    scope.cycleStartAt != row.Cycle || scope.openDay != row.OpenDay)
                {
                    scope = new TaskProgressScope { category = row.Task.Category, periodId = row.Period,
                        cycleStartAt = row.Cycle, openDay = row.OpenDay };
                    scopes.Add(scope);
                }
                int defaultState = row.Day > row.OpenDay ? Locked : InProgress;
                if (row.Progress == 0 && row.State == defaultState) continue;
                scope.entries.Add(CompactEntry(row));
            }
            return scopes;
        }

        private static TaskProgressEntry CompactEntry(TaskProgressView row) => new()
        {
            taskId = row.Task.Id,
            state = row.State == TaskProgressEntry.DefaultState ? null : row.State,
            progress = row.Progress == 0 ? null : row.Progress
        };

        internal static List<TaskProgressGroup> GroupProgress(IEnumerable<TaskProgressView> rows)
        {
            var groups = new List<TaskProgressGroup>();
            // Only combine adjacent scopes: preserve order and repeated IDs across activities.
            TaskProgressGroup group = null;
            foreach (var row in rows)
            {
                if (group == null || group.category != row.Task.Category || group.periodId != row.Period ||
                    group.cycleStartAt != row.Cycle || group.day != row.Day)
                {
                    group = new TaskProgressGroup { category = row.Task.Category, periodId = row.Period,
                        cycleStartAt = row.Cycle, day = row.Day };
                    groups.Add(group);
                }
                group.entries.Add(CompactEntry(row));
            }
            return groups;
        }

        private static Player GetTaskPlayer(long playerId)
        {
            var player = GM_EntityMgr.Instance.Get(playerId)?.uPlayer.playerInfo;
            if (player?.id != playerId) player = GM_AccountEntityMgr.Instance.GetPlayerById(playerId);
            if (player == null) throw new TaskRequestException("角色不存在。");
            return player;
        }

        // A filtered response still shares the player's complete task cache.
        internal static (int Category, long Period, long Cycle)[] GetCurrentPeriods(
            TaskConfiguration config, ActiveActivity[] active, DateTime now) =>
            config.RegularCategories.Select(category => (category, TaskConfiguration.Period(category, now), 0L))
                .Concat(active.Where(value => config.ActivityTasks(value.Activity.Id).Count != 0)
                    .Select(value => (5, (long)value.Activity.Id, value.Cycle)))
                .Distinct().OrderBy(period => period).ToArray();

        private static (long Period, long Cycle)[] GetActivityPeriods(ActiveActivity[] active) =>
            active.Select(value => ((long)value.Activity.Id, value.Cycle)).OrderBy(id => id).ToArray();

        private static TaskComponent GetTaskState(long playerId, (int Category, long Period, long Cycle)[] periods,
            (long Period, long Cycle)[] activityPeriods = null, ActiveActivity[] preloadActivities = null)
        {
            var entity = GM_EntityMgr.Instance.Get(playerId);
            var cached = entity?.uTask;
            // A known-empty component needs no database read until the first committed change.
            if (cached?.KnownEmpty == true)
            {
                if (cached.Periods == null || !cached.Periods.SequenceEqual(periods))
                    entity.uTask = cached = new TaskComponent
                    {
                        KnownEmpty = true, Periods = periods, Progress = new(), TaskClaims = new(), ActivityClaims = new()
                    };
                if (activityPeriods != null) cached.ActivityPeriods = activityPeriods;
                return cached;
            }
            if (cached != null && cached.Periods.SequenceEqual(periods))
            {
                if (activityPeriods != null &&
                    (cached.ActivityPeriods == null || !cached.ActivityPeriods.SequenceEqual(activityPeriods)))
                {
                    using var dbLease = DBService.Instance.RentGame();
                    var db = dbLease.Client;
                    var claims = ReadActivityClaims(db, playerId, activityPeriods);
                    cached.ActivityClaims = claims;
                    cached.ActivityPeriods = activityPeriods;
                }
                return cached;
            }

            if (entity != null && preloadActivities is { Length: > 0 })
                activityPeriods ??= GetActivityPeriods(preloadActivities);
            using var lease = DBService.Instance.RentGame();
            var state = ReadTaskSnapshot(lease.Client, playerId, periods, activityPeriods);
            if (entity != null) entity.uTask = state;
            return state;
        }

        private static HashSet<(int, long, long, int)> ReadActivityClaims(
            SqlSugarClient db, long playerId, (long Period, long Cycle)[] activityPeriods)
        {
            if (activityPeriods.Length == 0) return new();
            return ReadTaskSnapshot(db, playerId, Array.Empty<(int, long, long)>(), activityPeriods).ActivityClaims;
        }

        // The owner publishes absolute progress only after the battle transaction commits.
        internal readonly struct PendingProgress(long playerId, List<TaskProgressState> changes)
        {
            internal int Count => changes?.Count ?? 0;
            internal void Publish() => SyncCommittedProgress(playerId, changes);
        }

        private static void SyncCommittedProgress(long playerId, List<TaskProgressState> changes)
        {
            if (changes == null || changes.Count == 0) return;
            var entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity?.uTask is not { } state) return;
            foreach (var row in changes)
            {
                if (state.KnownEmpty || state.Periods == null ||
                    Array.IndexOf(state.Periods, (row.category, row.periodId, row.cycleStartAt)) < 0)
                {
                    entity.uTask = null;
                    return;
                }
                state.Progress[(row.category, row.periodId, row.cycleStartAt, row.taskId)] = row.progress;
            }
        }

        internal void InvalidateTaskComponent(long playerId)
        {
            var entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null) entity.uTask = null;
        }

        internal IReadOnlyDictionary<int, bool> EvaluateTaskRedDots(SqlSugarClient db, long playerId)
        {
            if (configuration == null) return new Dictionary<int, bool>();
            var enabled = new[] { 2011, 2012, 2013, 2014, 2015 }
                .ToDictionary(id => id, _ => false);
            DateTime utc = DateTime.UtcNow;
            var player = ReadPlayer(db, playerId);
            var active = ActiveActivities(player, utc).ToArray();
            var scopes = ScopeTasks(active, utc).ToArray();
            var tasks = ReadTasks(db, player, scopes);
            static int ActivityNode(int type) => type switch { 1 => 2013, 2 => 2011, 3 => 2012, _ => 0 };
            var nodes = active.ToDictionary(value => (long)value.Activity.Id, value => ActivityNode(value.Activity.Type));
            foreach (var task in tasks.Where(task => task.state == Claimable))
            {
                if (task.category == 3) enabled[2011] = true;
                else if (task.category == 4) enabled[2012] = true;
                else if (task.category == 2) enabled[configuration.AchievementGroups.GetValueOrDefault(task.taskId) == 2 ? 2015 : 2014] = true;
                else if (task.category == 5 && nodes.TryGetValue(task.periodId, out int node) && node != 0) enabled[node] = true;
            }
            var mapped = active.Where(value => value.Activity.Rewards.Count > 0 && ActivityNode(value.Activity.Type) != 0).ToArray();
            if (mapped.Length == 0) return enabled;
            var claims = ReadActivityClaims(db, playerId,
                mapped.Select(value => ((long)value.Activity.Id, value.Cycle)).Distinct().ToArray());
            var balances = mapped.SelectMany(value => value.Activity.Rewards).Select(reward => reward.ItemId)
                .Distinct().ToDictionary(id => id, id => GM_ItemMgr.Instance.ReadEffectiveActivityPoints(db, playerId, id, utc));
            foreach (var value in mapped)
                if (value.Activity.Rewards.Any(reward => !claims.Contains((value.Activity.Type, (long)value.Activity.Id,
                    value.Cycle, reward.Id)) && balances[reward.ItemId] >= reward.Threshold)) enabled[ActivityNode(value.Activity.Type)] = true;
            return enabled;
        }

        internal ClaimResult ClaimTask(long playerId, ReqClaimTaskReward request) =>
            Claim(playerId, request.category, request.periodId, request.taskId, request.operationId, request.cycleStartAt, false);

        internal ClaimResult ClaimActivity(long playerId, ReqClaimActivityReward request) =>
            Claim(playerId, request.activityType, request.periodId, request.rewardId, request.operationId, request.cycleStartAt, true);

        private ClaimResult Claim(long playerId, int category, long period, int rewardId, string operationId, long cycle, bool activity)
        {
            using var lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter())
            {
                var result = InTransaction(db =>
                {
                    // Serialize claims before the first snapshot read. Locking a missing
                    // claim instead can block other players inserting into the same gap.
                    string claimTable = activity ? "player_activity_point_reward_claim" : "player_task_reward_claim";
                    string keyColumns = activity ? "activity_type AS Category,activity_period_id AS PeriodId,cycle_start_at AS Cycle,reward_id AS RewardId" :
                        "task_category AS Category,period_id AS PeriodId,cycle_start_at AS Cycle,target_id AS RewardId";
                    string targetFilter = activity ? "activity_type=@category AND activity_period_id=@period AND cycle_start_at=@cycle AND reward_id=@rewardId" :
                        "task_category=@category AND period_id=@period AND cycle_start_at=@cycle AND reward_kind=1 AND target_id=@rewardId";
                    string kindFilter = activity ? "" : " AND reward_kind=1";
                    var locked = db.Ado.SqlQuery<Player, ClaimRow>(
                        "SELECT id,baseLevel,createTime FROM player WHERE id=@playerId FOR UPDATE; " +
                        $"SELECT {keyColumns},reward_snapshot_json AS Snapshot,operation_id AS OperationId FROM {claimTable} " +
                        $"WHERE player_id=@playerId{kindFilter} AND (operation_id=@operationId OR ({targetFilter}))",
                        new { playerId, category, period, cycle, rewardId, operationId });
                    var player = locked.Item1.SingleOrDefault() ?? throw new TaskRequestException("角色不存在。");
                    var prior = locked.Item2;
                    DateTime now = DateTime.UtcNow;
                    var operation = prior.FirstOrDefault(row => row.OperationId == operationId);
                    if (operation != null && (operation.Category != category || operation.PeriodId != period || operation.Cycle != cycle || operation.RewardId != rewardId))
                        throw new IdempotentOperationConflictException(operationId);
                    if (prior.Count > 0) return new ClaimResult
                    {
                        Rewards = JsonSerializer.Deserialize<List<ItemRewardMessage>>((operation ?? prior[0]).Snapshot, SnapshotOptions) ?? new()
                    };

                    var activities = ActiveActivities(player, now).ToArray();
                    IReadOnlyDictionary<int, long> rewards;
                    PointRewardDefinition threshold = null;
                    if (activity)
                    {
                        var active = activities.FirstOrDefault(value => value.Activity.Type == category && value.Activity.Id == period && value.Cycle == cycle);
                        threshold = active?.Activity.Rewards.FirstOrDefault(value => value.Id == rewardId);
                        if (threshold == null) throw new TaskRequestException("活动或奖励档位已失效。");
                        if (GM_ItemMgr.Instance.SettleActivityPointQuantityLocked(db, playerId, threshold.ItemId, now) < threshold.Threshold)
                            throw new TaskRequestException("活动积分未达标。");
                        rewards = threshold.Rewards;
                    }
                    else
                    {
                        var scope = ScopeTasks(activities, now).FirstOrDefault(value =>
                            value.Task.Category == category && value.Period == period && value.Cycle == cycle && value.Task.Id == rewardId);
                        if (scope.Task == null) throw new TaskRequestException("任务或周期已失效。");
                        var state = ReadTasks(db, player, new[] { scope }).Single();
                        if (state.state != Claimable) throw new TaskRequestException("任务暂不可领取。");
                        rewards = scope.Task.Rewards;
                    }
                    var grant = GM_ItemMgr.Instance.GrantRewardsLocked(db, playerId, rewards, now);
                    var actual = MapRewards(grant.Rewards);
                    // Preserve the reward array shape used for idempotent claim replays.
                    string snapshot;
                    if (grant.Gems.Count == 0)
                        snapshot = JsonSerializer.Serialize(actual, SnapshotOptions);
                    else
                    {
                        var gems = grant.Gems.ToLookup(gem => gem.ItemId);
                        snapshot = JsonSerializer.Serialize(actual.Select(item => new
                        {
                            item.itemId, item.quantity,
                            GemInstances = gems.Contains(item.itemId) ? gems[item.itemId] : null
                        }), ItemGrantResult.SnapshotOptions);
                    }
                    if (activity)
                        db.Ado.ExecuteCommand(
                            "INSERT INTO player_activity_point_reward_claim(player_id,activity_type,activity_period_id,cycle_start_at,reward_id,point_item_id,required_points,reward_snapshot_json,operation_id,claimed_at) " +
                            "VALUES(@playerId,@category,@period,@cycle,@rewardId,@itemId,@points,@snapshot,@operationId,@now)",
                            new { playerId, category, period, cycle, rewardId, itemId = threshold.ItemId, points = threshold.Threshold, snapshot, operationId, now });
                    else
                        db.Ado.ExecuteCommand(
                            "INSERT INTO player_task_reward_claim(player_id,task_category,period_id,cycle_start_at,reward_kind,target_id,reward_snapshot_json,operation_id,claimed_at) " +
                            "VALUES(@playerId,@category,@period,@cycle,1,@rewardId,@snapshot,@operationId,@now)",
                            new { playerId, category, period, cycle, rewardId, snapshot, operationId, now });
                    return new ClaimResult
                    {
                        Rewards = actual, Grant = grant, Changes = grant.Quantities.Select(value => new PlayerItemMessage
                        {
                            itemId = value.Key, quantity = value.Value,
                            isOnUse = GM_ItemMgr.Instance.ReadStoredItem(db, playerId, value.Key)?.is_on_use ?? false
                        }).Concat(grant.Gems.Select(gem => new PlayerItemMessage
                        {
                            itemId = gem.ItemId, quantity = 1, instanceUid = gem.InstanceUid, affixId = gem.AffixId
                        })).ToList()
                    };
                });
                if (result.Grant != null)
                {
                    InvalidateTaskComponent(playerId);
                    GM_ItemMgr.Instance.SyncCommittedGrant(playerId, result.Grant, result.Grant.Quantities);
                }
                return result;
            }
        }

        internal sealed class ClaimResult
        {
            internal List<ItemRewardMessage> Rewards { get; init; }
            internal List<PlayerItemMessage> Changes { get; init; } = new();
            internal ItemGrantResult Grant { get; init; }
        }

        private sealed class ClaimRow
        {
            public int Category { get; set; }
            public long PeriodId { get; set; }
            public long Cycle { get; set; }
            public int RewardId { get; set; }
            public string Snapshot { get; set; }
            public string OperationId { get; set; }
        }

        internal sealed record ActiveActivity(TaskActivityDefinition Activity, int OpenDay, long Cycle);
        private readonly record struct TaskScope(TaskDefinition Task, long Period, long Cycle, int Day, int OpenDay);

        private IEnumerable<ActiveActivity> ActiveActivities(Player player, DateTime utc)
        {
            DateTime created = DateTimeOffset.FromUnixTimeSeconds(player.createTime).UtcDateTime;
            int day = (TaskConfiguration.BusinessDate(utc) - TaskConfiguration.BusinessDate(created)).Days + 1;
            return configuration.SelectActivities(utc, created, player.baseLevel)
                .Select(activity =>
                {
                    long cycle = TaskConfiguration.CycleStart(activity.Cycle, utc);
                    int openDay = cycle == 0 ? Math.Clamp(day, 1, activity.MaxDay) :
                        (TaskConfiguration.BusinessDate(utc) -
                            TaskConfiguration.BusinessDate(DateTimeOffset.FromUnixTimeSeconds(cycle).UtcDateTime)).Days + 1;
                    return new ActiveActivity(activity, openDay, cycle);
                });
        }

        private IEnumerable<TaskScope> ScopeTasks(IEnumerable<ActiveActivity> activities, DateTime utc,
            int category = 0, int taskId = 0)
        {
            var config = configuration;
            foreach (var task in config.RegularTasks(category))
                if (taskId == 0 || task.Id == taskId)
                    yield return new TaskScope(task, TaskConfiguration.Period(task.Category, utc), 0, 0, 0);
            if (category != 0 && category != 5) yield break;
            foreach (var active in activities)
                foreach (var (task, day) in config.ActivityTasks(active.Activity.Id))
                    if (taskId == 0 || task.Id == taskId)
                        yield return new TaskScope(task, active.Activity.Id, active.Cycle, day, active.OpenDay);
        }

        private static List<TaskProgressState> ReadTasks(SqlSugarClient db, Player player, TaskScope[] scopes)
        {
            var periods = GetTaskPeriods(scopes);
            var snapshot = ReadTaskSnapshot(db, player.id, periods);
            return ProgressViews(scopes, snapshot.Progress, snapshot.TaskClaims,
                new LevelProgress(player, db)).Select(MapTask).ToList();
        }

        // One level per distinct ID. Transactional reads must see the upgrade before component sync.
        internal sealed class LevelProgress(Player player, SqlSugarClient transaction = null)
        {
            private int[] skills;
            private int[] traps;

            internal long Resolve(TaskDefinition task, long stored)
            {
                if (task.Type == 1) return Math.Min(task.Target, player.baseLevel);
                if (task.Type is not (3 or 7) || task.Arguments.Length != 2) return stored;
                int[] levels = task.Type == 3
                    ? (skills ??= GM_SkillUpgradeMgr.Instance.TaskLevels(player.id, transaction).ToArray())
                    : (traps ??= GM_TrapMgr.Instance.TaskLevels(player.id, transaction).ToArray());
                return Math.Min(task.Target, levels.Count(level => level >= task.Arguments[1]));
            }
        }

        private static IEnumerable<TaskProgressView> ProgressViews(IEnumerable<TaskScope> scopes,
            Dictionary<(int, long, long, int), long> progress, HashSet<(int, long, long, int)> claims, LevelProgress levels) =>
            scopes.Select(scope =>
            {
                var key = (scope.Task.Category, scope.Period, scope.Cycle, scope.Task.Id);
                bool claimed = claims.Contains(key);
                long stored = progress.GetValueOrDefault(key);
                return ProgressView(scope, claimed ? scope.Task.Target : levels.Resolve(scope.Task, stored), claimed);
            });

        private sealed class SnapshotRow
        {
            public int Kind { get; set; }
            public int Category { get; set; }
            public long Period { get; set; }
            public long Cycle { get; set; }
            public int TaskId { get; set; }
            public long Progress { get; set; }
        }

        private static (int Category, long Period, long Cycle)[] GetTaskPeriods(TaskScope[] scopes) =>
            scopes.Select(scope => (scope.Task.Category, scope.Period, scope.Cycle)).Distinct()
                .OrderBy(period => period).ToArray();

        // A single consistent read also works inside an existing gameplay transaction.
        // Do not split a cold load into multiple autocommit reads across a reward claim.
        private static TaskComponent ReadTaskSnapshot(SqlSugarClient db, long playerId,
            (int Category, long Period, long Cycle)[] periods, (long Period, long Cycle)[] activityPeriods = null)
        {
            var state = new TaskComponent
            {
                Periods = periods, ActivityPeriods = activityPeriods,
                Progress = new(), TaskClaims = new(), ActivityClaims = activityPeriods == null ? null : new()
            };
            var parameters = new List<SugarParameter> { new("@playerId", playerId) };
            var selects = new List<string>(3);
            if (periods.Length > 0)
            {
                var conditions = new string[periods.Length];
                for (int i = 0; i < periods.Length; i++)
                {
                    conditions[i] = $"(task_category=@category{i} AND period_id=@period{i} AND cycle_start_at=@cycle{i})";
                    parameters.Add(new($"@category{i}", periods[i].Category));
                    parameters.Add(new($"@period{i}", periods[i].Period));
                    parameters.Add(new($"@cycle{i}", periods[i].Cycle));
                }
                string filter = " WHERE player_id=@playerId AND (" + string.Join(" OR ", conditions) + ")";
                selects.Add("SELECT 0 AS Kind,task_category AS Category,period_id AS Period,cycle_start_at AS Cycle," +
                    "task_id AS TaskId,progress AS Progress FROM player_task_progress" + filter);
                selects.Add("SELECT 1 AS Kind,task_category AS Category,period_id AS Period,cycle_start_at AS Cycle," +
                    "target_id AS TaskId,0 AS Progress FROM player_task_reward_claim" + filter + " AND reward_kind=1");
            }
            if (activityPeriods is { Length: > 0 })
            {
                var conditions = new string[activityPeriods.Length];
                for (int i = 0; i < activityPeriods.Length; i++)
                {
                    conditions[i] = $"(activity_period_id=@activity{i} AND cycle_start_at=@start{i})";
                    parameters.Add(new($"@activity{i}", activityPeriods[i].Period));
                    parameters.Add(new($"@start{i}", activityPeriods[i].Cycle));
                }
                selects.Add("SELECT 2 AS Kind,activity_type AS Category,activity_period_id AS Period,cycle_start_at AS Cycle," +
                    "reward_id AS TaskId,0 AS Progress FROM player_activity_point_reward_claim WHERE player_id=@playerId AND (" +
                    string.Join(" OR ", conditions) + ")");
            }
            if (selects.Count == 0) return state;
            DatabaseTimings.BeginSql(db);
            foreach (var row in db.Ado.SqlQuery<SnapshotRow>(string.Join(" UNION ALL ", selects), parameters.ToArray()))
            {
                var key = (row.Category, row.Period, row.Cycle, row.TaskId);
                switch (row.Kind)
                {
                    case 0: state.Progress.Add(key, row.Progress); break;
                    case 1: state.TaskClaims.Add(key); break;
                    case 2: state.ActivityClaims.Add(key); break;
                }
            }
            return state;
        }

        private static TaskProgressView ProgressView(TaskScope scope, long progress, bool claimed) =>
            new(scope.Task, scope.Period, scope.Cycle, scope.Day, Math.Min(progress, scope.Task.Target),
                claimed ? Claimed : scope.Day > scope.OpenDay ? Locked : progress >= scope.Task.Target ? Claimable : InProgress, scope.OpenDay);

        internal static TaskProgressState MapTask(TaskProgressView view)
        {
            var result = new TaskProgressState
            {
                taskId = view.Task.Id, category = view.Task.Category, periodId = view.Period,
                cycleStartAt = view.Cycle, day = view.Day, progress = view.Progress,
                target = view.Task.Target, state = view.State
            };
            CopyRewards(view.Task.OrderedRewards, result.rewards);
            return result;
        }

        // Only the sorted configuration is shared. Each response owns its mutable messages.
        private static void CopyRewards(ReadOnlySpan<KeyValuePair<int, long>> items, List<ItemRewardMessage> result)
        {
            result.EnsureCapacity(items.Length);
            foreach (var item in items)
                result.Add(new ItemRewardMessage { itemId = item.Key, quantity = item.Value });
        }

        private static List<ItemRewardMessage> MapRewards(IReadOnlyDictionary<int, long> items) =>
            items.OrderBy(item => item.Key).Select(item => new ItemRewardMessage { itemId = item.Key, quantity = item.Value }).ToList();

        private static Player ReadPlayer(SqlSugarClient db, long playerId) =>
            db.Queryable<Player>().Where(player => player.id == playerId)
                .Select(player => new Player { id = player.id, baseLevel = player.baseLevel, createTime = player.createTime }).First()
            ?? throw new TaskRequestException("角色不存在。");

        private T InPlayerTransaction<T>(long playerId, Func<SqlSugarClient, T> action, Func<T, bool> changed) =>
            WithPlayerLock(playerId, () =>
            {
                T result = InTransaction(action);
                if (changed(result)) InvalidateTaskComponent(playerId);
                return result;
            });

        private static T WithPlayerLock<T>(long playerId, Func<T> action)
        {
            using var lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter()) return action();
        }

        private static T InTransaction<T>(Func<SqlSugarClient, T> action)
        {
            for (int attempt = 0; ; attempt++)
            {
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                db.Ado.BeginTran();
                try
                {
                    T result = action(db);
                    db.Ado.CommitTran();
                    return result;
                }
                catch (Exception exception)
                {
                    if (DeadlockRetry.TryRollback(db, exception, attempt)) continue;
                    try { db.Ado.RollbackTran(); }
                    catch (Exception error) { Log.Error(error, "Failed to roll back task transaction."); }
                    throw;
                }
            }
        }
    }

    internal sealed class TaskRequestException : Exception
    {
        internal TaskRequestException(string message) : base(message) { }
    }
}
