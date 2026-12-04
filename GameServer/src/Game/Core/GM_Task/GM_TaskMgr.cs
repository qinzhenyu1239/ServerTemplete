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
    public sealed class GM_TaskMgr
    {
        public static GM_TaskMgr Instance { get; } = new();
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();
        private const short ReportOperation = 3;
        private const int Locked = 1, InProgress = 2, Claimable = 3, Claimed = 4;
        private static readonly JsonSerializerOptions SnapshotOptions = new() { IncludeFields = true };
        private TaskConfiguration configuration;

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
            var progressRows = ReadProgress(db, playerId, scopes);
            var claimRows = ReadTaskClaims(db, playerId, scopes);
            foreach (var scope in scopes)
            {
                var definition = scope.Task;
                var matching = events.Where(definition.Matches).ToArray();
                if (matching.Length == 0) continue;
                var key = (definition.Category, scope.Period, definition.Id);
                long progress = progressRows.GetValueOrDefault(key);
                long original = progress;
                if (progress >= definition.Target || claimRows.Contains(key)) continue;
                foreach (var value in matching)
                {
                    if (definition.Distinct)
                    {
                        if (value.SubjectId <= 0 || db.Ado.ExecuteCommand(
                            "INSERT IGNORE INTO player_task_progress_subject(player_id,task_category,period_id,task_id,subject_id) " +
                            "VALUES(@playerId,@category,@period,@taskId,@subjectId)",
                            new { playerId, category = definition.Category, period = scope.Period, taskId = definition.Id, subjectId = value.SubjectId }) == 0)
                            continue;
                        progress++;
                    }
                    else if (definition.Type is 1 or 9 or 10)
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

        internal ResUpdateBattleTaskProgress ReportBattle(long playerId, ReqUpdateBattleTaskProgress request)
        {
            bool changed = false;
            try
            {
                return InPlayerTransaction(playerId, db =>
                {
                    string hash = OperationRequestHasher.Compute(request.battleId,
                        string.Join(";", request.taskProgress.OrderBy(entry => entry.Key)
                            .Select(entry => FormattableString.Invariant($"{entry.Key}:{entry.Value}"))));
                    var previous = GM_BattleMgr.Instance.TryBegin<BattleReportResult>(db, playerId, request.operationId,
                        ReportOperation, request.battleId, hash);
                    if (previous != null) return previous.ToMessage();
                    var battle = db.Ado.SqlQuery<Player_battle>(
                        "SELECT * FROM player_battle WHERE player_id=@playerId AND battle_id=@battleId FOR UPDATE",
                        new { playerId, request.battleId }).SingleOrDefault();
                    if (battle == null || battle.status != 1 || battle.settled_at == null || battle.battle_type is not (1 or 2))
                        throw new TaskRequestException("战斗尚未完成结算。");
                    var result = new BattleReportResult
                    {
                        Tasks = ApplyBattleProgress(db, playerId, battle, request.taskProgress)
                    };
                    changed = result.Tasks.Count > 0;
                    GM_BattleMgr.Instance.Complete(db, playerId, request.operationId, request.battleId,
                        (int)Respones.OK, result);
                    return result.ToMessage();
                }, _ => changed);
            }
            catch (IdempotentOperationConflictException)
            {
                return new ResUpdateBattleTaskProgress { status = (int)Respones.EconomicOperationConflict, errorMessage = "操作编号已用于其他请求。" };
            }
            catch (TaskRequestException error)
            {
                return new ResUpdateBattleTaskProgress { status = (int)Respones.InvalidParams, errorMessage = error.Message };
            }
        }

        private List<TaskProgressState> ApplyBattleProgress(SqlSugarClient db, long playerId, Player_battle battle,
            IReadOnlyDictionary<int, long> increments)
        {
            DateTime utc = battle.settled_at.Value;
            var scopes = ScopeTasks(ActiveActivities(ReadPlayer(db, playerId), utc), utc)
                .Where(scope => increments.ContainsKey(scope.Task.Id) && AcceptsBattleProgress(scope.Task, battle))
                .ToArray();
            if (scopes.Select(scope => scope.Task.Id).Distinct().Count() != increments.Count)
                throw new TaskRequestException("包含当前战斗不能更新的任务。");

            var progressRows = ReadProgress(db, playerId, scopes);
            var claimRows = ReadTaskClaims(db, playerId, scopes);
            var changed = new List<TaskProgressState>();
            foreach (var scope in scopes)
            {
                var task = scope.Task;
                var key = (task.Category, scope.Period, task.Id);
                long progress = progressRows.GetValueOrDefault(key);
                if (progress >= task.Target || claimRows.Contains(key)) continue;
                long increment = increments[task.Id];
                if (task.Type is 12 or 13 or 14 or 22) increment = 1;
                changed.Add(SaveProgress(db, playerId, scope, progress + Math.Min(increment, task.Target - progress), utc));
            }
            return changed;
        }

        private static bool AcceptsBattleProgress(TaskDefinition task, Player_battle battle)
        {
            if (task.Type is 4 or 11 or 15) return true;
            if (battle.battle_type != 1 || battle.battle_result != 1) return false;
            int difficulty = Game.Core.GM_Chapter.GM_ChapterMgr.Instance.GetTaskDifficulty(battle.stage_id);
            return task.Type switch
            {
                12 or 13 => task.Matches(new TaskProgressEvent(task.Type, 1, difficulty, battle.stage_id)),
                22 => task.Arguments.Length == 2 && task.Arguments[1] is 2 or 3 &&
                    task.Arguments[0] == battle.stage_id,
                _ => false
            };
        }

        private static TaskProgressState SaveProgress(SqlSugarClient db, long playerId, TaskScope scope, long progress, DateTime utc)
        {
            var task = scope.Task;
            DateTime? completed = progress >= task.Target ? utc : null;
            db.Ado.ExecuteCommand(
                "INSERT INTO player_task_progress(player_id,task_category,period_id,task_id,progress,completed_at,updated_at) " +
                "VALUES(@playerId,@category,@period,@taskId,@progress,@completed,@utc) " +
                "ON DUPLICATE KEY UPDATE progress=VALUES(progress),completed_at=COALESCE(completed_at,VALUES(completed_at)),updated_at=VALUES(updated_at)",
                new { playerId, category = task.Category, period = scope.Period, taskId = task.Id, progress, completed, utc });
            return MapTask(scope, progress, false);
        }

        private sealed class BattleReportResult
        {
            [System.Text.Json.Serialization.JsonIgnore]
            public List<TaskProgressState> Tasks { get; set; } = new();

            // The battle operation serializer uses properties. Keep protobuf fields in the nested JSON snapshot.
            public string TaskSnapshot
            {
                get => JsonSerializer.Serialize(Tasks, SnapshotOptions);
                set => Tasks = JsonSerializer.Deserialize<List<TaskProgressState>>(value, SnapshotOptions) ?? new();
            }

            internal ResUpdateBattleTaskProgress ToMessage() =>
                new() { status = (int)Respones.OK, tasks = Tasks };
        }

        internal List<TaskProgressState> GetTasks(long playerId, int category) =>
            WithPlayerLock(playerId, () => GetTasksLocked(playerId, category));

        private List<TaskProgressState> GetTasksLocked(long playerId, int category)
        {
            DateTime now = DateTime.UtcNow;
            var active = GetActiveActivities(playerId, now);
            var scopes = ScopeTasks(active, now).ToArray();
            var state = GetTaskState(playerId, scopes, active);
            return MapTasks(scopes.Where(scope => category == 0 || category == scope.Task.Category),
                state.Progress, state.TaskClaims);
        }

        internal List<TaskActivityState> GetActivities(long playerId, int activityType) =>
            WithPlayerLock(playerId, () => GetActivitiesLocked(playerId, activityType));

        private List<TaskActivityState> GetActivitiesLocked(long playerId, int activityType)
        {
            DateTime now = DateTime.UtcNow;
            var allActivities = GetActiveActivities(playerId, now);
            var active = allActivities.Where(value => activityType == 0 || value.Activity.Type == activityType).ToArray();
            if (active.Length == 0) return new();
            var scopes = ScopeTasks(allActivities, now).ToArray();
            var state = GetTaskState(playerId, scopes, allActivities);
            var tasks = MapTasks(scopes.Where(scope => scope.Task.Category == 5), state.Progress, state.TaskClaims);
            var itemIds = active.SelectMany(value => value.Activity.Rewards).Select(reward => reward.ItemId).Distinct().ToArray();
            var balances = GM_ItemMgr.Instance.GetQuantities(playerId, itemIds);
            return active.Select(value => new TaskActivityState
            {
                activityId = value.Activity.Id, activityType = value.Activity.Type, periodId = value.Activity.Id,
                openDay = value.OpenDay, endsAtUnix = new DateTimeOffset(value.Activity.EndsAt).ToUnixTimeSeconds(),
                tasks = tasks.Where(task => task.periodId == value.Activity.Id).ToList(),
                rewards = value.Activity.Rewards.Select(reward => new ActivityRewardState
                {
                    rewardId = reward.Id, itemId = reward.ItemId, requiredPoints = reward.Threshold,
                    points = balances[reward.ItemId],
                    state = state.ActivityClaims.Contains((value.Activity.Type, value.Activity.Id, reward.Id)) ? Claimed :
                        balances[reward.ItemId] >= reward.Threshold ? Claimable : InProgress,
                    rewards = MapRewards(reward.Rewards)
                }).ToList()
            }).ToList();
        }

        private ActiveActivity[] GetActiveActivities(long playerId, DateTime now)
        {
            var player = GM_AccountEntityMgr.Instance.GetPlayerById(playerId)
                ?? throw new TaskRequestException("角色不存在。");
            return ActiveActivities(player, now).ToArray();
        }

        private static TaskComponent GetTaskState(long playerId, TaskScope[] scopes, ActiveActivity[] active)
        {
            var periods = scopes.Select(scope => scope.Period).Distinct().OrderBy(period => period).ToArray();
            var activityPeriods = active.Select(value => (long)value.Activity.Id).OrderBy(id => id).ToArray();
            var entity = GM_EntityMgr.Instance.Get(playerId);
            var cached = entity?.uTask;
            if (cached != null && cached.Periods.SequenceEqual(periods) && cached.ActivityPeriods.SequenceEqual(activityPeriods))
                return cached;

            var state = InTransaction(db => new TaskComponent
            {
                Periods = periods,
                ActivityPeriods = activityPeriods,
                Progress = ReadProgress(db, playerId, scopes),
                TaskClaims = ReadTaskClaims(db, playerId, scopes),
                ActivityClaims = ReadActivityClaims(db, playerId, activityPeriods)
            });
            if (entity != null) entity.uTask = state;
            return state;
        }

        private static HashSet<(int, long, int)> ReadActivityClaims(SqlSugarClient db, long playerId, long[] activityPeriods)
        {
            if (activityPeriods.Length == 0) return new();
            var periods = activityPeriods.Select(id => (ulong)id).ToArray();
            return db.Queryable<Player_activity_point_reward_claim>()
                .Where(row => row.player_id == playerId && periods.Contains(row.activity_period_id))
                .Select(row => new { row.activity_type, row.activity_period_id, row.reward_id }).ToList()
                .Select(row => ((int)row.activity_type, (long)row.activity_period_id, row.reward_id)).ToHashSet();
        }

        internal void InvalidateTaskComponent(long playerId)
        {
            var entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null) entity.uTask = null;
        }

        internal ClaimResult ClaimTask(long playerId, ReqClaimTaskReward request) =>
            Claim(playerId, request.category, request.periodId, request.taskId, request.operationId, false);

        internal ClaimResult ClaimActivity(long playerId, ReqClaimActivityReward request) =>
            Claim(playerId, request.activityType, request.periodId, request.rewardId, request.operationId, true);

        private ClaimResult Claim(long playerId, int category, long period, int rewardId, string operationId, bool activity)
        {
            using var lease = PlayerOperationLock.Acquire(playerId);
            lock (lease.SyncRoot)
            {
                var result = InTransaction(db =>
                {
                    DateTime now = DateTime.UtcNow;
                    string claimTable = activity ? "player_activity_point_reward_claim" : "player_task_reward_claim";
                    string keyColumns = activity ? "activity_type AS Category,activity_period_id AS PeriodId,reward_id AS RewardId" :
                        "task_category AS Category,period_id AS PeriodId,target_id AS RewardId";
                    string targetFilter = activity ? "activity_type=@category AND activity_period_id=@period AND reward_id=@rewardId" :
                        "task_category=@category AND period_id=@period AND reward_kind=1 AND target_id=@rewardId";
                    string kindFilter = activity ? "" : " AND reward_kind=1";
                    var prior = db.Ado.SqlQuery<ClaimRow>(
                        $"SELECT {keyColumns},reward_snapshot_json AS Snapshot,operation_id AS OperationId FROM {claimTable} " +
                        $"WHERE player_id=@playerId{kindFilter} AND (operation_id=@operationId OR ({targetFilter})) FOR UPDATE",
                        new { playerId, category, period, rewardId, operationId });
                    var operation = prior.FirstOrDefault(row => row.OperationId == operationId);
                    if (operation != null && (operation.Category != category || operation.PeriodId != period || operation.RewardId != rewardId))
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
                        var active = activities.FirstOrDefault(value => value.Activity.Type == category && value.Activity.Id == period);
                        threshold = active?.Activity.Rewards.FirstOrDefault(value => value.Id == rewardId);
                        if (threshold == null) throw new TaskRequestException("活动或奖励档位已失效。");
                        if ((GM_ItemMgr.Instance.ReadStoredItem(db, playerId, threshold.ItemId)?.quantity ?? 0) <
                            (ulong)threshold.Threshold)
                            throw new TaskRequestException("活动积分未达标。");
                        rewards = threshold.Rewards;
                    }
                    else
                    {
                        var scope = ScopeTasks(activities, now).FirstOrDefault(value =>
                            value.Task.Category == category && value.Period == period && value.Task.Id == rewardId);
                        if (scope == null) throw new TaskRequestException("任务或周期已失效。");
                        var state = ReadTasks(db, playerId, new[] { scope }).Single();
                        if (state.state != Claimable) throw new TaskRequestException("任务暂不可领取。");
                        rewards = scope.Task.Rewards;
                    }
                    var grant = GM_ItemMgr.Instance.GrantRewardsLocked(db, playerId, rewards);
                    var actual = MapRewards(grant.Rewards);
                    string snapshot = JsonSerializer.Serialize(actual, SnapshotOptions);
                    if (activity)
                        db.Ado.ExecuteCommand(
                            "INSERT INTO player_activity_point_reward_claim(player_id,activity_type,activity_period_id,reward_id,point_item_id,required_points,reward_snapshot_json,operation_id,claimed_at) " +
                            "VALUES(@playerId,@category,@period,@rewardId,@itemId,@points,@snapshot,@operationId,@now)",
                            new { playerId, category, period, rewardId, itemId = threshold.ItemId, points = threshold.Threshold, snapshot, operationId, now });
                    else
                        db.Ado.ExecuteCommand(
                            "INSERT INTO player_task_reward_claim(player_id,task_category,period_id,reward_kind,target_id,reward_snapshot_json,operation_id,claimed_at) " +
                            "VALUES(@playerId,@category,@period,1,@rewardId,@snapshot,@operationId,@now)",
                            new { playerId, category, period, rewardId, snapshot, operationId, now });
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
                    GM_ItemMgr.Instance.SyncCommittedQuantities(playerId, result.Grant.Quantities);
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
            public int RewardId { get; set; }
            public string Snapshot { get; set; }
            public string OperationId { get; set; }
        }

        private sealed record ActiveActivity(TaskActivityDefinition Activity, int OpenDay);
        private sealed record TaskScope(TaskDefinition Task, long Period, int Day, int OpenDay);

        private IEnumerable<ActiveActivity> ActiveActivities(Player player, DateTime utc)
        {
            DateTime created = DateTimeOffset.FromUnixTimeSeconds(player.createTime).UtcDateTime;
            int day = (TaskConfiguration.BusinessDate(utc) - TaskConfiguration.BusinessDate(created)).Days + 1;
            return configuration.Activities.Where(activity => activity.Enabled && utc >= activity.StartsAt &&
                    utc < activity.EndsAt && utc >= created.AddHours(activity.OpenHours) && player.baseLevel >= activity.OpenLevel)
                .GroupBy(activity => activity.Series)
                .Select(group => new ActiveActivity(group.OrderByDescending(activity => activity.Id).First(), Math.Clamp(day, 1, 7)));
        }

        private IEnumerable<TaskScope> ScopeTasks(IEnumerable<ActiveActivity> activities, DateTime utc)
        {
            foreach (var task in configuration.Tasks.Where(task => task.Category != 5))
                yield return new TaskScope(task, TaskConfiguration.Period(task.Category, utc), 0, 0);
            foreach (var active in activities)
                foreach (var task in configuration.Tasks.Where(task => active.Activity.Days.ContainsKey(task.Id)))
                    yield return new TaskScope(task, active.Activity.Id, active.Activity.Days[task.Id], active.OpenDay);
        }

        private static List<TaskProgressState> ReadTasks(SqlSugarClient db, long playerId, TaskScope[] scopes) =>
            MapTasks(scopes, ReadProgress(db, playerId, scopes), ReadTaskClaims(db, playerId, scopes));

        private static List<TaskProgressState> MapTasks(IEnumerable<TaskScope> scopes,
            Dictionary<(int, long, int), long> progress, HashSet<(int, long, int)> claims) =>
            scopes.Select(scope =>
            {
                var key = (scope.Task.Category, scope.Period, scope.Task.Id);
                return MapTask(scope, progress.GetValueOrDefault(key), claims.Contains(key));
            }).ToList();

        private static Dictionary<(int, long, int), long> ReadProgress(SqlSugarClient db, long playerId, TaskScope[] scopes)
        {
            var periods = scopes.Select(scope => (ulong)scope.Period).Distinct().ToArray();
            return periods.Length == 0 ? new() : db.Queryable<Player_task_progress>()
                .Where(row => row.player_id == playerId && periods.Contains(row.period_id)).ToList()
                .ToDictionary(row => ((int)row.task_category, (long)row.period_id, row.task_id), row => checked((long)row.progress));
        }

        private static HashSet<(int, long, int)> ReadTaskClaims(SqlSugarClient db, long playerId, TaskScope[] scopes)
        {
            var periods = scopes.Select(scope => (ulong)scope.Period).Distinct().ToArray();
            return periods.Length == 0 ? new() : db.Queryable<Player_task_reward_claim>()
                .Where(row => row.player_id == playerId && row.reward_kind == 1 && periods.Contains(row.period_id)).ToList()
                .Select(row => ((int)row.task_category, (long)row.period_id, row.target_id)).ToHashSet();
        }

        private static TaskProgressState MapTask(TaskScope scope, long progress, bool claimed) => new()
        {
            taskId = scope.Task.Id, category = scope.Task.Category, periodId = scope.Period, day = scope.Day,
            progress = Math.Min(progress, scope.Task.Target), target = scope.Task.Target,
            state = claimed ? Claimed : scope.Day > scope.OpenDay ? Locked : progress >= scope.Task.Target ? Claimable : InProgress,
            rewards = MapRewards(scope.Task.Rewards)
        };

        private static List<ItemRewardMessage> MapRewards(IReadOnlyDictionary<int, long> items) =>
            items.OrderBy(item => item.Key).Select(item => new ItemRewardMessage { itemId = item.Key, quantity = item.Value }).ToList();

        private static Player ReadPlayer(SqlSugarClient db, long playerId) =>
            db.Queryable<Player>().Where(player => player.id == playerId).First()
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
