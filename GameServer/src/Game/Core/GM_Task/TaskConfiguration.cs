using Game.Core.GM_Config;
using Framework.Core.Utils;
using Game.Datas.Excels;
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Game.Core.GM_Task
{
    internal sealed record TaskDefinition(int Id, int Category, int Type, int[] Arguments, long Target,
        IReadOnlyDictionary<int, long> Rewards)
    {
        private readonly KeyValuePair<int, long>[] orderedRewards = Rewards.OrderBy(x => x.Key).ToArray();
        internal ReadOnlySpan<KeyValuePair<int, long>> OrderedRewards => orderedRewards;
        // New task types are server-owned unless explicitly allowed here.
        internal bool AllowsClientProgress => Type is 4 or 11 or 15 or 19 or 26;
        internal bool IsTrapLayoutTask => Type is 9 or 10;

        public bool Matches(TaskProgressEvent value)
        {
            if (value.Type != Type || value.Amount < 0 || value.Amount == 0 && Type != 1)
                return false;
            return Type switch
            {
                // These goals use snapshots or dedicated settlement, never additive events.
                9 or 10 or 16 or 17 or 23 or 33 => false,
                // Any successful level change triggers a recount, including upgrades below the threshold.
                3 or 7 => Arguments.Length == 2 && value.SubjectId > 0,
                4 or 11 or 32 => Arguments.Length == 2 && value.Variant == Arguments[1],
                6 => Arguments.Length == 2 && MatchesQuality(Arguments[1], value.Variant),
                8 => value.SubjectId > 0 && MatchesTrapQualityAndLevel(value.Variant, value.Level),
                12 => Arguments.Length == 2 && value.Variant == Arguments[1],
                13 => Arguments.Length == 2 && value.Variant == Arguments[1] && value.SubjectId == Arguments[0],
                14 => value.SubjectId == Arguments[0],
                22 => Arguments.Length == 2 && value.SubjectId == Arguments[0] && value.Variant == Arguments[1],
                _ => true
            };
        }

        internal bool MatchesTrapQualityAndLevel(int quality, int level) =>
            Arguments.Length == 3 && MatchesQuality(Arguments[0], quality) && level >= Arguments[2];

        internal long DeploymentProgress((int Type, int Quality)[] deployed) =>
            Math.Min(Target, deployed.Count(trap =>
                (trap.Type == Arguments[0] || Arguments[0] == 4 && trap.Type is 5 or 6) &&
                (Type == 9 || MatchesQuality(Arguments[1], trap.Quality))));

        private static bool MatchesQuality(int required, int actual) => required == actual || required == 3 && actual == 4;
    }

    public readonly record struct TaskProgressEvent(int Type, long Amount, int Variant = 0, int SubjectId = 0, int Level = 0);
    internal sealed record PointRewardDefinition(int Id, int ItemId, long Threshold, IReadOnlyDictionary<int, long> Rewards)
    {
        private readonly KeyValuePair<int, long>[] orderedRewards = Rewards.OrderBy(x => x.Key).ToArray();
        internal ReadOnlySpan<KeyValuePair<int, long>> OrderedRewards => orderedRewards;
    }
    internal sealed record TaskActivityDefinition(int Id, int Group, int Type, int Priority, int MaxDay, DateTime StartsAt, DateTime EndsAt,
        int Cycle, bool Enabled, int OpenHours, int OpenLevel, IReadOnlyDictionary<int, int> Days, IReadOnlyList<PointRewardDefinition> Rewards)
    {
        internal int[] RewardItemIds { get; } = Rewards.Select(reward => reward.ItemId).Distinct().ToArray();
    }

    internal sealed class TaskConfiguration
    {
        internal static readonly TimeSpan BusinessOffset = TimeSpan.FromHours(8);
        internal IReadOnlyList<TaskDefinition> Tasks { get; }
        internal FrozenSet<int> TaskTypes { get; }
        internal FrozenSet<int> GemTaskRarities { get; }
        internal bool HasTrapLayoutTasks { get; }
        internal bool HasMonsterAtlasTasks { get; }
        internal IReadOnlyList<TaskActivityDefinition> Activities { get; }
        private readonly (TaskActivityDefinition Activity, int GroupIndex)[] enabledActivities;
        private readonly int groupCount;
        private readonly IReadOnlyList<TaskDefinition> regularTasks;
        private readonly FrozenDictionary<int, IReadOnlyList<TaskDefinition>> regularByCategory;
        private readonly FrozenDictionary<int, IReadOnlyList<(TaskDefinition Task, int Day)>> tasksByActivity;

        private TaskConfiguration(Dictionary<int, TaskDefinition> tasks, TaskActivityDefinition[] activities)
        {
            Tasks = Array.AsReadOnly(tasks.Values.OrderBy(task => task.Id).ToArray());
            TaskTypes = Tasks.Select(task => task.Type).ToFrozenSet();
            GemTaskRarities = Tasks.Where(task => task.Type == 32).Select(task => task.Arguments[1]).ToFrozenSet();
            HasTrapLayoutTasks = Tasks.Any(task => task.IsTrapLayoutTask);
            HasMonsterAtlasTasks = Tasks.Any(task => task.Type == 17);
            Activities = Array.AsReadOnly(activities);
            var groups = new Dictionary<int, int>();
            enabledActivities = activities.Where(a => a.Enabled).Select(a =>
            {
                groups.TryAdd(a.Group, groups.Count);
                return (a, groups[a.Group]);
            }).ToArray();
            groupCount = groups.Count;
            regularTasks = Array.AsReadOnly(Tasks.Where(task => task.Category != 5).ToArray());
            regularByCategory = regularTasks.GroupBy(task => task.Category).ToFrozenDictionary(
                group => group.Key, group => (IReadOnlyList<TaskDefinition>)Array.AsReadOnly(group.ToArray()));
            tasksByActivity = activities.ToFrozenDictionary(activity => activity.Id,
                activity => (IReadOnlyList<(TaskDefinition, int)>)Array.AsReadOnly(activity.Days
                    .OrderBy(pair => pair.Key).Select(pair => (tasks[pair.Key], pair.Value)).ToArray()));
        }

        internal IEnumerable<int> RegularCategories => regularByCategory.Keys;
        internal IReadOnlyList<TaskDefinition> RegularTasks(int category) =>
            category == 0 ? regularTasks : regularByCategory.GetValueOrDefault(category) ?? Array.Empty<TaskDefinition>();

        internal IReadOnlyList<(TaskDefinition Task, int Day)> ActivityTasks(int activityId) =>
            tasksByActivity[activityId];

        internal IReadOnlyDictionary<int, int> AchievementGroups { get; private set; } = new Dictionary<int, int>();

        internal static TaskConfiguration Load()
        {
            var config = Build(
                GM_ConfigMgr.Instance.GetAll<Activity>(),
                GM_ConfigMgr.Instance.GetAll<Activity_Data>(),
                GM_ConfigMgr.Instance.GetAll<SevenIntegral>(),
                GM_ConfigMgr.Instance.GetAll<Mission>());
            config.AchievementGroups = GM_ConfigMgr.Instance.GetAll<AchievementConfig>()
                .Where(row => row.Achievement_Type?.Trim() is "1" or "2")
                .SelectMany(row => Split(row.Task, ',').Select(id => (Id: Number(id), Group: Number(row.Achievement_Type))))
                .Distinct().ToDictionary(row => row.Id, row => row.Group);
            return config;
        }

        internal static TaskConfiguration Build(IReadOnlyCollection<Activity> activityRows,
            IReadOnlyCollection<Activity_Data> dataRows, IReadOnlyCollection<SevenIntegral> rewardRows,
            IReadOnlyCollection<Mission> taskRows)
        {
            var activityData = dataRows
                .ToDictionary(row => Number(row.Activity_DataID));
            var rewards = rewardRows
                .ToDictionary(row => Number(row.ID), row => new PointRewardDefinition(Number(row.ID),
                    Number(row.ItemID), Positive(row.Integral), ParseRewards(row.Activity_Reward)));
            var activities = activityRows.Select(row =>
            {
                var data = activityData[Number(row.Activity_DataID)];
                var days = new Dictionary<int, int>();
                foreach (string entry in Split(data.Day_Task_IDS, '|'))
                {
                    string[] pair = entry.Split(':');
                    int day = pair.Length == 2 ? Number(pair[0]) : 1;
                    foreach (string task in Split(pair.Length == 2 ? pair[1] : pair[0], ','))
                        days.Add(Number(task), day);
                }
                if (!int.TryParse(row.Activity_Group, out int groupId) || groupId <= 0)
                    throw new InvalidOperationException($"Activity {row.ID}: invalid Activity_Group.");
                int cycle = string.IsNullOrWhiteSpace(row.Activity_Cycle) ? 0 : Number(row.Activity_Cycle);
                if (row.Activity_ID?.Trim() switch { "1" => cycle is < 1 or > 3, "2" => cycle != 0, _ => true })
                    throw new InvalidOperationException($"Activity {row.ID}: periodic tasks require Activity_Cycle 1-3, timed tasks require 0 or blank.");
                if (!int.TryParse(row.Activity_Priority, out int priority) || priority < 1 || days.Values.Any(day => day < 1))
                    throw new InvalidOperationException($"Activity {row.ID}: invalid Activity_Priority or task day.");
                // Preserve the existing wire and reward-receipt codes. Only Cycle controls resets.
                int protocolType = cycle switch
                {
                    0 when row.ResourcesName == "MainQuestUI" => 4,
                    1 => 2,
                    2 => 3,
                    _ => 1
                };
                return new TaskActivityDefinition(Number(row.ID), groupId, protocolType, priority, days.Values.DefaultIfEmpty(1).Max(),
                    ActivityDate(row.Start_Time, false), ActivityDate(row.End_Time, true),
                    cycle, Number(row.Activity_Switch) == 1, Number(row.Activity_OpenSever), Number(row.Activity_OpenLevel),
                    days, Split(data.Reward_Grades, ',').Select(id => rewards[Number(id)]).ToArray());
            }).ToArray();

            foreach (var group in activities.GroupBy(activity => activity.Group))
                if (group.Select(activity => activity.Priority).Distinct().Count() != group.Count())
                    throw new InvalidOperationException($"Activity_Group {group.Key}: duplicate Activity_Priority.");

            var activityTasks = activities.SelectMany(activity => activity.Days.Keys).ToHashSet();
            var tasks = new Dictionary<int, TaskDefinition>();
            foreach (Mission row in taskRows)
            {
                int id = Number(row.ID);
                int type = Number(row.Task_Type);
                int category = activityTasks.Contains(id) ? 5 : row.Type?.Trim() == "1" ? 2 : 0;
                if (category == 0) continue;
                if (category is < 1 or > 5 || (category == 5) != activityTasks.Contains(id) ||
                    type is not (>= 1 and <= 26 or 28 or 29 or 30 or >= 32 and <= 36))
                    throw new InvalidOperationException($"Invalid Mission category or type for {id}.");
                int[] args = type switch
                {
                    9 or 10 or 21 or 24 or 25 or 26 or 28 or 32 or 33 or 34 => ParseRequiredArguments(id, type, row.task_value),
                    _ => Split(row.task_value, ',').Select(Number).ToArray()
                };
                if (args.Length == 0 || args.Any(value => value < 0))
                    throw new InvalidOperationException($"Invalid Task arguments for {id}.");
                long target = type switch
                {
                    32 => args[0], // count,rarity
                    13 or 14 or 22 => 1,
                    9 or 10 => args[^1],
                    8 when args.Length > 1 => Positive(args[1].ToString(CultureInfo.InvariantCulture)),
                    _ => Positive(args[0].ToString(CultureInfo.InvariantCulture))
                };
                tasks.Add(id, new TaskDefinition(id, category, type, args, target, ParseRewards(row.reward_item)));
            }
            var missing = activityTasks.Where(id => !tasks.ContainsKey(id)).ToList();
            if (missing.Count > 0)
            {
                string detail = string.Join(", ", missing.Select(id =>
                {
                    var row = taskRows.FirstOrDefault(r => Number(r.ID) == id);
                    return row == null
                        ? $"Mission {id}: Mission 表中不存在此 ID"
                        : $"Mission {id}: 存在但被 category==0 跳过 (Type=\"{row.Type}\")";
                }));
                throw new InvalidOperationException($"Activity_Data 引用了 Mission 表中缺失或被跳过的任务: {detail}");
            }
            return new TaskConfiguration(tasks, activities);
        }

        internal IEnumerable<TaskActivityDefinition> SelectActivities(DateTime utc, DateTime created, int level)
        {
            // Response and stamp order follow the first eligible row of each group.
            var selected = new List<TaskActivityDefinition>(groupCount);
            var positions = new int[groupCount];
            foreach (var (activity, group) in enabledActivities)
            {
                if (utc < activity.StartsAt || utc >= activity.EndsAt ||
                    utc < created.AddHours(activity.OpenHours) || level < activity.OpenLevel) continue;
                int index = positions[group] - 1;
                if (index < 0)
                {
                    selected.Add(activity);
                    positions[group] = selected.Count;
                }
                else if (activity.Priority > selected[index].Priority)
                    selected[index] = activity;
            }
            return selected;
        }

        internal static long Period(int category, DateTime utc)
        {
            if (category <= 2) return 0;
            DateTime day = BusinessDate(utc);
            if (category == 4) day = day.AddDays(-((int)day.DayOfWeek + 6) % 7);
            return new DateTimeOffset(day, BusinessOffset).ToUnixTimeSeconds();
        }

        internal static long CycleStart(int cycle, DateTime utc)
        {
            if (cycle == 0) return 0;
            DateTime day = BusinessDate(utc);
            day = cycle switch
            {
                1 => day,
                2 => day.AddDays(-((int)day.DayOfWeek + 6) % 7),
                3 => new DateTime(day.Year, day.Month, 1),
                _ => throw new InvalidOperationException("活动周期必须为0、1、2或3。")
            };
            return new DateTimeOffset(day, BusinessOffset).ToUnixTimeSeconds();
        }

        internal static long CycleEnd(int cycle, long start)
        {
            if (cycle == 0) return long.MaxValue;
            var boundary = DateTimeOffset.FromUnixTimeSeconds(start);
            return (cycle switch
            {
                1 => boundary.AddDays(1),
                2 => boundary.AddDays(7),
                3 => boundary.AddMonths(1),
                _ => throw new InvalidOperationException("Invalid activity cycle.")
            }).ToUnixTimeSeconds();
        }

        internal static DateTime BusinessDate(DateTime utc) => DateTime.SpecifyKind(utc.Add(BusinessOffset).Date, DateTimeKind.Unspecified);

        private static DateTime ActivityDate(string value, bool end)
        {
            if (string.IsNullOrWhiteSpace(value)) return end ? DateTime.MaxValue : DateTime.MinValue;
            DateTime date = DateTime.ParseExact(value.Trim(), new[] { "yyyy.M.d", "yyyy-M-d", "yyyy/M/d" },
                CultureInfo.InvariantCulture, DateTimeStyles.None);
            return new DateTimeOffset(end ? date.AddDays(1) : date, BusinessOffset).UtcDateTime;
        }

        private static int[] ParseRequiredArguments(int id, int type, string value)
        {
            string[] parts = (value ?? "").Split(',');
            int expected = type switch { 10 => 3, 9 or 32 or 33 => 2, _ => 1 };
            if (parts.Length != expected)
                throw new InvalidOperationException($"Mission {id}: type {type} requires {expected} arguments.");
            int[] args = new int[expected];
            for (int i = 0; i < args.Length; i++)
            {
                if (!int.TryParse(parts[i], CultureInfo.InvariantCulture, out args[i]) || args[i] <= 0)
                    throw new InvalidOperationException($"Mission {id}: argument {i + 1} must be a positive integer.");
            }
            return args;
        }

        private static int Number(string value) => int.Parse(value?.Trim() ?? "", CultureInfo.InvariantCulture);

        private static long Positive(string value)
        {
            long result = long.Parse(value.Trim(), CultureInfo.InvariantCulture);
            return result > 0 ? result : throw new InvalidOperationException($"Expected positive task value: {value}");
        }

        private static string[] Split(string value, char delimiter) =>
            (value ?? "").Split(delimiter, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        private static IReadOnlyDictionary<int, long> ParseRewards(string value)
        {
            var result = new Dictionary<int, long>();
            foreach (string entry in Split(value, '|'))
            {
                var pair = Split(entry, ',');
                if (pair.Length != 2) throw new InvalidOperationException($"Invalid task reward: {entry}");
                int itemId = Number(pair[0]);
                if (GM_ConfigMgr.Instance.Get<Item>(itemId.ToString(CultureInfo.InvariantCulture)) == null)
                    throw new InvalidOperationException($"Unknown task reward item {itemId}.");
                result[itemId] = checked(result.GetValueOrDefault(itemId) + Positive(pair[1]));
            }
            return result;
        }
    }
}
