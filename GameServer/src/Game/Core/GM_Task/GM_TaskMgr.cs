using Game.Core.GM_Config;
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

        // Callers owning a transaction invalidate the component after committing changes.
        public List<TaskProgressState> ApplyTaskProgressLocked(SqlSugarClient db, long playerId, DateTime utc,
            params TaskProgressEvent[] events)
        {
            if (configuration == null || events.Length == 0) return new();
            var player = ReadPlayer(db, playerId);
            var active = ActiveActivities(player, utc).ToArray();
            var changed = new List<TaskProgressState>();
            var scopes = ScopeTasks(active, utc).ToArray();
            var periods = GetTaskPeriods(scopes);
            var progressRows = ReadProgress(db, playerId, periods);
            var claimRows = ReadTaskClaims(db, playerId, periods);
            foreach (var scope in scopes)
            {
                var definition = scope.Task;
                var matching = events.Where(definition.Matches).ToArray();
                if (matching.Length == 0) continue;
                var key = (definition.Category, scope.Period, scope.Cycle, definition.Id);
                long progress = progressRows.GetValueOrDefault(key);
                long original = progress;
                if (progress >= definition.Target || claimRows.Contains(key)) continue;
                foreach (var value in matching)
                {
                    if (definition.Type is 1 or 9 or 10)
                        progress = Math.Min(definition.Target, value.Amount);
                    else
                        progress += Math.Min(definition.Target - progress, value.Amount);
                    if (progress >= definition.Target) break;
                }
                if (progress == original) continue;
                changed.Add(SaveProgress(db, playerId, scope, progress, utc));
            }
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
                .Where(scope => increments.ContainsKey(scope.Task.Id) && scope.Task.Type is not (20 or 35 or 36))
                .ToArray();
            if (scopes.Select(scope => scope.Task.Id).Distinct().Count() != increments.Count)
                throw new TaskRequestException("包含无效任务或仅由服务端更新的任务。");

            var periods = GetTaskPeriods(scopes);
            var progressRows = ReadProgress(db, playerId, periods);
            var claimRows = ReadTaskClaims(db, playerId, periods);
            var changed = new List<TaskProgressState>();
            foreach (var scope in scopes)
            {
                var task = scope.Task;
                var key = (task.Category, scope.Period, scope.Cycle, task.Id);
                long progress = progressRows.GetValueOrDefault(key);
                if (progress >= task.Target || claimRows.Contains(key)) continue;
                long increment = increments[task.Id];
                changed.Add(SaveProgress(db, playerId, scope, progress + Math.Min(increment, task.Target - progress), utc));
            }
            return changed;
        }

        private static TaskProgressState SaveProgress(SqlSugarClient db, long playerId, TaskScope scope, long progress, DateTime utc)
        {
            var task = scope.Task;
            DateTime? completed = progress >= task.Target ? utc : null;
            db.Ado.ExecuteCommand(
                "INSERT INTO player_task_progress(player_id,task_category,period_id,cycle_start_at,task_id,progress,completed_at,updated_at) " +
                "VALUES(@playerId,@category,@period,@cycle,@taskId,@progress,@completed,@utc) " +
                "ON DUPLICATE KEY UPDATE progress=VALUES(progress),completed_at=COALESCE(completed_at,VALUES(completed_at)),updated_at=VALUES(updated_at)",
                new { playerId, category = task.Category, period = scope.Period, cycle = scope.Cycle, taskId = task.Id, progress, completed, utc });
            return MapTask(ProgressView(scope, progress, false));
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
            var active = GetActiveActivities(playerId, now);
            var requested = ScopeTasks(active, now, category, taskId).ToArray();
            if (requested.Length == 0) return new();
            var state = GetTaskState(playerId, GetCurrentPeriods(configuration, active, now));
            return ProgressViews(requested, state.Progress, state.TaskClaims).ToList();
        }

        internal List<TaskActivityState> GetActivities(long playerId, int activityType, int activityId = 0,
            bool compact = false, long taskStamp = 0) =>
            WithPlayerLock(playerId, () => GetActivitiesLocked(playerId, activityType, activityId, compact, taskStamp));

        private List<TaskActivityState> GetActivitiesLocked(long playerId, int activityType, int activityId, bool compact, long taskStamp)
        {
            DateTime now = DateTime.UtcNow;
            var allActivities = GetActiveActivities(playerId, now);
            var active = activityType == 0 && activityId == 0 ? allActivities :
                allActivities.Where(value => (activityType == 0 || value.Activity.Type == activityType) &&
                    (activityId == 0 || value.Activity.Id == activityId)).ToArray();
            if (active.Length == 0) return new();
            // The client stamp covers all active tasks, even for a single-activity response.
            var scopes = ScopeTasks(compact && taskStamp != 0 ? allActivities : active, now, category: 5);
            var activityPeriods = allActivities.Select(value => ((long)value.Activity.Id, value.Cycle))
                .OrderBy(id => id).ToArray();
            var state = GetTaskState(playerId, GetCurrentPeriods(configuration, allActivities, now), activityPeriods);
            var tasks = ProgressViews(scopes, state.Progress, state.TaskClaims).ToArray();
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
            return active.Select(value => new TaskActivityState
            {
                activityId = value.Activity.Id, activityType = value.Activity.Type, periodId = value.Activity.Id, cycleStartAt = value.Cycle,
                openDay = value.OpenDay, endsAtUnix = Math.Min(new DateTimeOffset(value.Activity.EndsAt).ToUnixTimeSeconds(),
                    TaskConfiguration.CycleEnd(value.Activity.Cycle, value.Cycle)),
                reuseTasks = reuse, localRewards = compact,
                tasks = compact ? new() : byCycle[(value.Activity.Id, value.Cycle)].Select(MapTask).ToList(),
                groups = compact && !reuse ? GroupProgress(byCycle[(value.Activity.Id, value.Cycle)]) : new(),
                rewards = value.Activity.Rewards.Select(reward => new ActivityRewardState
                {
                    rewardId = reward.Id, itemId = reward.ItemId, requiredPoints = reward.Threshold,
                    points = balances[reward.ItemId],
                    state = claims.Contains((value.Activity.Type, (long)value.Activity.Id, value.Cycle, reward.Id)) ? Claimed :
                        balances[reward.ItemId] >= reward.Threshold ? Claimable : InProgress,
                    rewards = compact ? new() : MapRewards(reward.Rewards)
                }).ToList()
            }).ToList();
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

        private ActiveActivity[] GetActiveActivities(long playerId, DateTime now)
        {
            var player = GM_EntityMgr.Instance.Get(playerId)?.uPlayer.playerInfo;
            if (player?.id != playerId) player = GM_AccountEntityMgr.Instance.GetPlayerById(playerId);
            if (player == null) throw new TaskRequestException("角色不存在。");
            return ActiveActivities(player, now).ToArray();
        }

        // A filtered response still shares the player's complete task cache.
        internal static (int Category, long Period, long Cycle)[] GetCurrentPeriods(
            TaskConfiguration config, ActiveActivity[] active, DateTime now) =>
            config.RegularCategories.Select(category => (category, TaskConfiguration.Period(category, now), 0L))
                .Concat(active.Where(value => config.ActivityTasks(value.Activity.Id).Count != 0)
                    .Select(value => (5, (long)value.Activity.Id, value.Cycle)))
                .Distinct().OrderBy(period => period).ToArray();

        private static TaskComponent GetTaskState(long playerId, (int Category, long Period, long Cycle)[] periods,
            (long Period, long Cycle)[] activityPeriods = null)
        {
            var entity = GM_EntityMgr.Instance.Get(playerId);
            var cached = entity?.uTask;
            // All task writes invalidate uTask after commit. Bind periods only when requested.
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
                    using var db = DBService.Instance.GetGameInstance();
                    var claims = ReadActivityClaims(db, playerId, activityPeriods);
                    cached.ActivityClaims = claims;
                    cached.ActivityPeriods = activityPeriods;
                }
                return cached;
            }

            var state = InTransaction(db => new TaskComponent
            {
                Periods = periods,
                ActivityPeriods = activityPeriods,
                Progress = ReadProgress(db, playerId, periods),
                TaskClaims = ReadTaskClaims(db, playerId, periods),
                ActivityClaims = activityPeriods == null ? null : ReadActivityClaims(db, playerId, activityPeriods)
            });
            if (entity != null) entity.uTask = state;
            return state;
        }

        private static HashSet<(int, long, long, int)> ReadActivityClaims(
            SqlSugarClient db, long playerId, (long Period, long Cycle)[] activityPeriods)
        {
            if (activityPeriods.Length == 0) return new();
            var parameters = new List<SugarParameter> { new("@playerId", playerId) };
            var conditions = new string[activityPeriods.Length];
            for (int i = 0; i < activityPeriods.Length; i++)
            {
                conditions[i] = $"(activity_period_id=@period{i} AND cycle_start_at=@cycle{i})";
                parameters.Add(new SugarParameter($"@period{i}", activityPeriods[i].Period));
                parameters.Add(new SugarParameter($"@cycle{i}", activityPeriods[i].Cycle));
            }
            return db.Ado.SqlQuery<ClaimRow>(
                "SELECT activity_type AS Category,activity_period_id AS PeriodId,cycle_start_at AS Cycle,reward_id AS RewardId " +
                "FROM player_activity_point_reward_claim WHERE player_id=@playerId AND (" +
                string.Join(" OR ", conditions) + ")", parameters.ToArray())
                .Select(row => (row.Category, row.PeriodId, row.Cycle, row.RewardId)).ToHashSet();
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
            var active = ActiveActivities(ReadPlayer(db, playerId), utc).ToArray();
            var scopes = ScopeTasks(active, utc).ToArray();
            var tasks = ReadTasks(db, playerId, scopes);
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
            lock (lease.SyncRoot)
            {
                var result = InTransaction(db =>
                {
                    DateTime now = DateTime.UtcNow;
                    string claimTable = activity ? "player_activity_point_reward_claim" : "player_task_reward_claim";
                    string keyColumns = activity ? "activity_type AS Category,activity_period_id AS PeriodId,cycle_start_at AS Cycle,reward_id AS RewardId" :
                        "task_category AS Category,period_id AS PeriodId,cycle_start_at AS Cycle,target_id AS RewardId";
                    string targetFilter = activity ? "activity_type=@category AND activity_period_id=@period AND cycle_start_at=@cycle AND reward_id=@rewardId" :
                        "task_category=@category AND period_id=@period AND cycle_start_at=@cycle AND reward_kind=1 AND target_id=@rewardId";
                    string kindFilter = activity ? "" : " AND reward_kind=1";
                    var prior = db.Ado.SqlQuery<ClaimRow>(
                        $"SELECT {keyColumns},reward_snapshot_json AS Snapshot,operation_id AS OperationId FROM {claimTable} " +
                        $"WHERE player_id=@playerId{kindFilter} AND (operation_id=@operationId OR ({targetFilter})) FOR UPDATE",
                        new { playerId, category, period, cycle, rewardId, operationId });
                    var operation = prior.FirstOrDefault(row => row.OperationId == operationId);
                    if (operation != null && (operation.Category != category || operation.PeriodId != period || operation.Cycle != cycle || operation.RewardId != rewardId))
                        throw new IdempotentOperationConflictException(operationId);
                    if (prior.Count > 0) return new ClaimResult
                    {
                        Rewards = JsonSerializer.Deserialize<List<ItemRewardMessage>>((operation ?? prior[0]).Snapshot, SnapshotOptions) ?? new()
                    };

                    var player = ReadPlayer(db, playerId);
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
                        if (scope == null) throw new TaskRequestException("任务或周期已失效。");
                        var state = ReadTasks(db, playerId, new[] { scope }).Single();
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
        private sealed record TaskScope(TaskDefinition Task, long Period, long Cycle, int Day, int OpenDay);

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

        private static List<TaskProgressState> ReadTasks(SqlSugarClient db, long playerId, TaskScope[] scopes)
        {
            var periods = GetTaskPeriods(scopes);
            return MapTasks(scopes, ReadProgress(db, playerId, periods), ReadTaskClaims(db, playerId, periods));
        }

        private static List<TaskProgressState> MapTasks(IEnumerable<TaskScope> scopes,
            Dictionary<(int, long, long, int), long> progress, HashSet<(int, long, long, int)> claims) =>
            ProgressViews(scopes, progress, claims).Select(MapTask).ToList();

        private static IEnumerable<TaskProgressView> ProgressViews(IEnumerable<TaskScope> scopes,
            Dictionary<(int, long, long, int), long> progress, HashSet<(int, long, long, int)> claims) =>
            scopes.Select(scope =>
            {
                var key = (scope.Task.Category, scope.Period, scope.Cycle, scope.Task.Id);
                return ProgressView(scope, progress.GetValueOrDefault(key), claims.Contains(key));
            });

        private sealed class ProgressRow
        {
            public int Category { get; set; }
            public long Period { get; set; }
            public long Cycle { get; set; }
            public int TaskId { get; set; }
            public long Progress { get; set; }
        }

        private static (int Category, long Period, long Cycle)[] GetTaskPeriods(TaskScope[] scopes) =>
            scopes.Select(scope => (scope.Task.Category, scope.Period, scope.Cycle)).Distinct()
                .OrderBy(period => period).ToArray();

        private static Dictionary<(int, long, long, int), long> ReadProgress(
            SqlSugarClient db, long playerId, (int Category, long Period, long Cycle)[] periods)
        {
            return ReadTaskRows<ProgressRow>(db, playerId, periods,
                "SELECT task_category AS Category,period_id AS Period,cycle_start_at AS Cycle,task_id AS TaskId,progress AS Progress " +
                "FROM player_task_progress WHERE player_id=@playerId")
                .ToDictionary(row => (row.Category, row.Period, row.Cycle, row.TaskId), row => row.Progress);
        }

        private static HashSet<(int, long, long, int)> ReadTaskClaims(
            SqlSugarClient db, long playerId, (int Category, long Period, long Cycle)[] periods)
        {
            return ReadTaskRows<ClaimRow>(db, playerId, periods,
                "SELECT task_category AS Category,period_id AS PeriodId,cycle_start_at AS Cycle,target_id AS RewardId " +
                "FROM player_task_reward_claim WHERE player_id=@playerId AND reward_kind=1")
                .Select(row => (row.Category, row.PeriodId, row.Cycle, row.RewardId)).ToHashSet();
        }

        private static IEnumerable<T> ReadTaskRows<T>(SqlSugarClient db, long playerId,
            (int Category, long Period, long Cycle)[] periods, string select)
        {
            if (periods.Length == 0) return Array.Empty<T>();

            var parameters = new List<SugarParameter> { new("@playerId", playerId) };
            var conditions = new string[periods.Length];
            for (int index = 0; index < periods.Length; index++)
            {
                var period = periods[index];
                conditions[index] = $"(task_category=@category{index} AND period_id=@period{index} AND cycle_start_at=@cycle{index})";
                parameters.Add(new SugarParameter($"@category{index}", period.Category));
                parameters.Add(new SugarParameter($"@period{index}", period.Period));
                parameters.Add(new SugarParameter($"@cycle{index}", period.Cycle));
            }
            return db.Ado.SqlQuery<T>(select + " AND (" + string.Join(" OR ", conditions) + ")", parameters.ToArray());
        }

        private static TaskProgressView ProgressView(TaskScope scope, long progress, bool claimed) =>
            new(scope.Task, scope.Period, scope.Cycle, scope.Day, Math.Min(progress, scope.Task.Target),
                claimed ? Claimed : scope.Day > scope.OpenDay ? Locked : progress >= scope.Task.Target ? Claimable : InProgress, scope.OpenDay);

        internal static TaskProgressState MapTask(TaskProgressView view) => new()
        {
            taskId = view.Task.Id, category = view.Task.Category, periodId = view.Period,
            cycleStartAt = view.Cycle, day = view.Day, progress = view.Progress,
            target = view.Task.Target, state = view.State, rewards = MapRewards(view.Task.Rewards)
        };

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
            lock (lease.SyncRoot) return action();
        }

        private static T InTransaction<T>(Func<SqlSugarClient, T> action)
        {
            using var db = DBService.Instance.GetGameInstance();
            db.Ado.BeginTran();
            try
            {
                T result = action(db);
                db.Ado.CommitTran();
                return result;
            }
            catch
            {
                try { db.Ado.RollbackTran(); }
                catch (Exception error) { Log.Error(error, "Failed to roll back task transaction."); }
                throw;
            }
        }
    }

    internal sealed class TaskRequestException : Exception
    {
        internal TaskRequestException(string message) : base(message) { }
    }
}
