using Framework.Core.Utils;
using Game.Datas.Excels;
using Game.Entries.Modules;
using Framework.Core.Serializer;
using Game.Core.GM_Task;
using Game.Datas.Messages;

namespace GameServerTests.Tasks;

public sealed class TaskConfigurationTests
{
    [Fact]
    public void MainQuestCountsSlotUpgradesAndGemSynthesis()
    {
        var activity = new Activity
        {
            ID = "5", Activity_ID = "2", Activity_Group = "5", Activity_Priority = "1",
            ResourcesName = "MainQuestUI", Activity_DataID = "5", Activity_Switch = "1",
            Activity_OpenSever = "0", Activity_OpenLevel = "1"
        };
        var data = new Activity_Data { Activity_DataID = "5", Day_Task_IDS = "2207,2215,2216" };
        var missions = new[] { "2207", "2215", "2216" }.Select(id => new Mission
        {
            ID = id, Task_Type = id == "2216" ? "29" : "30",
            task_value = id == "2215" ? "3" : "1", reward_item = "10026,10"
        }).ToArray();
        TaskConfiguration Build() => TaskConfiguration.Build(new[] { activity }, new[] { data },
            Array.Empty<SevenIntegral>(), missions);
        var config = Build();
        Assert.Equal(new[] { (2207, 30, 1L), (2215, 30, 3L), (2216, 29, 1L) },
            config.ActivityTasks(5).Select(t => (t.Task.Id, t.Task.Type, t.Task.Target)));
        missions[0].Task_Type = "999";
        Assert.Throws<InvalidOperationException>(() => Build());
    }

    [Fact]
    public void IndexesPreserveTaskOrderActivityDaysAndCompleteCachePeriodsAcrossReloads()
    {
        var activities = new[] { "1", "2", "3" }.Select(id => new Activity
        {
            ID = id, Activity_ID = "2", Activity_Group = id, Activity_Priority = "1",
            Activity_DataID = id, Activity_Switch = "1", Activity_OpenSever = "0", Activity_OpenLevel = "1"
        }).ToArray();
        var data = new[]
        {
            new Activity_Data { Activity_DataID = "1", Day_Task_IDS = "1:30|2:10" },
            new Activity_Data { Activity_DataID = "2", Day_Task_IDS = "3:10" },
            new Activity_Data { Activity_DataID = "3", Day_Task_IDS = "" }
        };
        var missions = new[] { "40", "30", "20", "10" }.Select(id => new Mission
        {
            ID = id, Type = "1", Task_Type = "15", task_value = "1", reward_item = "10026,10"
        }).ToArray();
        TaskConfiguration Build() => TaskConfiguration.Build(activities, data, Array.Empty<SevenIntegral>(), missions);
        var config = Build();
        Assert.Equal(new[] { 20, 40 }, config.RegularTasks(0).Select(task => task.Id));
        Assert.Equal(config.RegularTasks(0), config.RegularTasks(2));
        Assert.Empty(config.RegularTasks(5));
        Assert.Equal(new[] { (10, 2), (30, 1) }, config.ActivityTasks(1).Select(t => (t.Task.Id, t.Day)));
        Assert.Equal(3, Assert.Single(config.ActivityTasks(2)).Day);
        var active = config.Activities.Reverse().Select(a => new GM_TaskMgr.ActiveActivity(a, 1, a.Id * 100L)).ToArray();
        Assert.Equal(new[] { (2, 0L, 0L), (5, 1L, 100L), (5, 2L, 200L) },
            GM_TaskMgr.GetCurrentPeriods(config, active, DateTime.UtcNow));

        data[0].Day_Task_IDS = "4:10";
        var reloaded = Build();
        Assert.Equal(4, Assert.Single(reloaded.ActivityTasks(1)).Day);
        Assert.Equal(new[] { 20, 30, 40 }, reloaded.RegularTasks(2).Select(task => task.Id));
        Assert.Equal(2, config.ActivityTasks(1)[0].Day);
    }

    [Fact]
    public void ReadsCurrentConfigurationAndUsesRuleSpecificTargets()
    {
        var config = TaskTestConfiguration.Fixed();
        var kill = Assert.Single(config.Tasks.Where(task => task.Id == 1015));
        Assert.Equal(5, kill.Category);
        Assert.Equal(3, kill.Target);
        Assert.True(kill.Matches(new TaskProgressEvent(11, 2, Variant: 3)));
        Assert.False(kill.Matches(new TaskProgressEvent(11, 2, Variant: 2)));
        var sixBosses = Assert.Single(config.Tasks.Where(task => task.Id == 1025));
        Assert.Equal(6, sixBosses.Target);
        Assert.True(sixBosses.Matches(new TaskProgressEvent(11, 1, Variant: 3)));
        Assert.False(sixBosses.Matches(new TaskProgressEvent(11, 1, Variant: 6)));
        var reaction = Assert.Single(config.Tasks.Where(task => task.Id == 1016));
        Assert.Equal(20, reaction.Target);
        Assert.True(reaction.Matches(new TaskProgressEvent(15, 1)));

        var stage = Assert.Single(config.Tasks.Where(task => task.Id == 1011));
        Assert.Equal(1, stage.Target);
        Assert.True(stage.Matches(new TaskProgressEvent(14, 1, SubjectId: 5)));
        Assert.False(stage.Matches(new TaskProgressEvent(14, 1, SubjectId: 6)));

        var achievement = Assert.Single(config.Tasks.Where(task => task.Id == 10001));
        Assert.Equal(2, achievement.Category);
        Assert.Equal(1, achievement.Target);
        var activity = Assert.Single(config.Activities.Where(activity => activity.Id == 2));
        Assert.Equal(10026, Assert.Single(activity.Rewards.Where(reward => reward.Id == 1)).ItemId);
        Assert.Equal(1, activity.Days[1011]);
    }

    [Fact]
    public void ActivityGroupOrderFollowsFirstEligibleRowEvenWhenWinnerChanges()
    {
        Activity Row(string id, string group, string priority, string level) => new()
        {
            ID = id, Activity_ID = "2", Activity_Group = group, Activity_Priority = priority,
            Activity_DataID = "1", Activity_Switch = "1", Activity_OpenSever = "0", Activity_OpenLevel = level
        };
        var config = TaskConfiguration.Build(new[]
        {
            Row("1", "1", "1", "2"), Row("2", "2", "1", "1"),
            Row("3", "1", "2", "1"), Row("4", "2", "2", "3")
        }, new[] { new Activity_Data { Activity_DataID = "1", Day_Task_IDS = "" } },
            Array.Empty<SevenIntegral>(), Array.Empty<Mission>());
        var utc = new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc);
        IEnumerable<int> Selected(int level) => config.SelectActivities(utc, utc, level).Select(a => a.Id);
        Assert.Equal(new[] { 2, 3 }, Selected(1));
        Assert.Equal(new[] { 3, 2 }, Selected(2));
        Assert.Equal(new[] { 3, 4 }, Selected(3));
    }

    [Fact]
    public void ActivityRulesAreIndependentOfIds()
    {
        var rows = new[] { "7897", "8" }.Select((id, i) => new Activity
        {
            ID = id, Activity_ID = "2", Activity_Group = "9", Activity_Priority = (i + 1).ToString(),
            Activity_DataID = "701", Activity_Switch = "1", Activity_OpenSever = "0", Activity_OpenLevel = "1"
        }).ToArray();
        TaskConfiguration Build() => TaskConfiguration.Build(rows,
            new[] { new Activity_Data { Activity_DataID = "701", Day_Task_IDS = "14:1008", Reward_Grades = "1" } },
            ExcelUtils.GetConfigDatas<SevenIntegral>("SevenIntegral"),
            new[] { new Mission { ID = "1008", Task_Type = "15", task_value = "1", reward_item = "10026,10" } });
        var utc = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc);
        var selected = Assert.Single(Build().SelectActivities(utc, utc.AddDays(-14), 1));
        Assert.Equal(8, selected.Id);
        Assert.Equal(1, selected.Type);
        Assert.Equal(14, selected.MaxDay);
        rows[1].Activity_Switch = "0";
        Assert.Equal(7897, Assert.Single(Build().SelectActivities(utc, utc, 1)).Id);
        rows[1].Activity_Priority = "1";
        Assert.Throws<InvalidOperationException>(() => Build());
        rows[1].Activity_Priority = "2";
        rows[1].Activity_Cycle = "3";
        Assert.Throws<InvalidOperationException>(() => Build());
        rows[1].Activity_ID = "1";
        Assert.Equal(3, Build().Activities.Single(row => row.Id == 8).Cycle);
        rows[1].Activity_Cycle = "4";
        Assert.Throws<InvalidOperationException>(() => Build());
    }

    [Fact]
    public void DailyAndWeeklyPeriodsUseBeijingMidnight()
    {
        var sunday = new DateTime(2026, 12, 6, 15, 59, 59, DateTimeKind.Utc);
        var monday = sunday.AddSeconds(1);
        Assert.Equal(0, TaskConfiguration.Period(1, monday));
        Assert.Equal(0, TaskConfiguration.Period(2, monday));
        Assert.Equal(86400, TaskConfiguration.Period(3, monday) - TaskConfiguration.Period(3, sunday));
        Assert.Equal(604800, TaskConfiguration.Period(4, monday) - TaskConfiguration.Period(4, sunday));
    }

    [Fact]
    public void TaskProtocolPreservesProgressDictionaryAndClaimGemInstances()
    {
        var report = new ReqUpdateTaskProgress
        {
            operationId = "0123456789abcdef0123456789abcdef",
            taskProgress = new()
            {
                [1015] = 8,
                [1016] = 9
            }
        };
        var decoded = RoundTrip(report);
        Assert.Equal(report.operationId, decoded.operationId);
        Assert.Equal(2, decoded.taskProgress.Count);
        Assert.Equal(8, decoded.taskProgress[1015]);
        Assert.Equal(9, decoded.taskProgress[1016]);

        var reward = RoundTrip(new ResClaimActivityReward
        {
            status = 1,
            inventoryChanges = new()
            {
                new PlayerItemMessage { itemId = 3001, quantity = 1, instanceUid = 12345678901, affixId = 10 }
            }
        });
        Assert.Equal(12345678901, Assert.Single(reward.inventoryChanges).instanceUid);
        Assert.Equal(10, reward.inventoryChanges[0].affixId);
    }

    [Fact]
    public void ActivityCyclesUseBeijingCalendarBoundaries()
    {
        var before = new DateTime(2026, 12, 6, 15, 59, 59, DateTimeKind.Utc);
        var after = before.AddSeconds(1);
        Assert.Equal(0, TaskConfiguration.CycleStart(0, after));
        Assert.Equal(86400, TaskConfiguration.CycleStart(1, after) - TaskConfiguration.CycleStart(1, before));
        Assert.Equal(604800, TaskConfiguration.CycleStart(2, after) - TaskConfiguration.CycleStart(2, before));
        Assert.Equal(TaskConfiguration.CycleStart(3, before), TaskConfiguration.CycleStart(3, after));
        var january = new DateTime(2026, 12, 31, 16, 0, 0, DateTimeKind.Utc);
        Assert.NotEqual(TaskConfiguration.CycleStart(3, january.AddSeconds(-1)), TaskConfiguration.CycleStart(3, january));
        var daily = TaskTestConfiguration.Daily();
        Assert.Equal(1, Assert.Single(daily.Activities).Cycle);
        Assert.Equal(1, Assert.Single(daily.Activities).Days[1008]);
        Assert.Equal(DateTime.MinValue, Assert.Single(daily.Activities).StartsAt);
        var request = RoundTrip(new ReqClaimTaskReward { cycleStartAt = TaskConfiguration.CycleStart(1, after) });
        Assert.Equal(TaskConfiguration.CycleStart(1, after), request.cycleStartAt);
    }

    [Fact]
    public void ActivityPointItemsAreResolvedThroughRewardGrades()
    {
        var items = ItemModule.BuildActivityPointCycles(
            ExcelUtils.GetConfigDatas<Activity>("Activity"),
            ExcelUtils.GetConfigDatas<Activity_Data>("Activity_Data"),
            ExcelUtils.GetConfigDatas<SevenIntegral>("SevenIntegral"));
        Assert.Equal(1, items[10099]);
        Assert.Equal(2, items[10100]);
        Assert.False(items.ContainsKey(10026));
    }

    [Fact]
    public void MissionLoadsDailyAndWeeklyTaskReferences()
    {
        var configuration = TaskConfiguration.Load();
        var daily = Assert.Single(configuration.Activities.Where(activity => activity.Id == 3));
        var weekly = Assert.Single(configuration.Activities.Where(activity => activity.Id == 4));
        var now = new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc);
        var active = configuration.SelectActivities(now, now.AddDays(-2), 10).ToArray();
        Assert.Contains(daily, active);
        Assert.Contains(weekly, active);
        Assert.Contains(active, a => a.Type == 1);
        Assert.Contains(active, a => a.Type == 4);
        Assert.Equal(2, daily.Type);
        Assert.Equal(3, weekly.Type);
        Assert.Equal(4, Assert.Single(configuration.Activities.Where(activity => activity.Id == 5)).Type);
        Assert.All(daily.Days.Keys.Concat(weekly.Days.Keys),
            id => Assert.Contains(configuration.Tasks, task => task.Id == id && task.Category == 5));
        Assert.Contains(configuration.Tasks, task => task.Id == 2001 && task.Type == 23);
        Assert.Contains(2004, daily.Days.Keys);
        Assert.Contains(2005, daily.Days.Keys);
        Assert.Contains(configuration.Tasks, task => task.Id == 2004 && task.Type == 35 && task.Target == 2);
        Assert.Contains(configuration.Tasks, task => task.Id == 2005 && task.Type == 36 && task.Target == 3);
        Assert.Equal(1, configuration.AchievementGroups[10001]);
        Assert.Contains(configuration.AchievementGroups, pair => pair.Value == 2);
    }

    private static T RoundTrip<T>(T message) where T : Message
    {
        using var buffer = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(message, buffer, out string error), error);
        buffer.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(T), buffer, out var decoded, out error), error);
        return Assert.IsType<T>(decoded);
    }
}
