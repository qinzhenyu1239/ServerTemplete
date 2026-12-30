using Game.Core.GM_Task;
using Game.Datas.Excels;
using Player = Game.Datas.DBEntities.Player;

namespace GameServerTests.Tasks;

public sealed class OnlineTaskTests
{
    internal static TaskConfiguration Configuration(int openHours = 0)
    {
        var cycles = new[] { "0", "1", "2", "3" };
        var tasks = new[] { "1:1014,1015|7:1074", "2002", "2102", "2302" };
        return TaskConfiguration.Build(cycles.Select((cycle, i) => new Activity
        {
            ID = (i + 1).ToString(), Activity_ID = i == 0 ? "2" : "1", Activity_Group = (i + 1).ToString(),
            Activity_Priority = "1", Activity_DataID = (i + 1).ToString(), Activity_Cycle = cycle,
            Activity_Switch = "1", Activity_OpenSever = openHours.ToString(), Activity_OpenLevel = "1"
        }).ToArray(), tasks.Select((task, i) => new Activity_Data
        {
            Activity_DataID = (i + 1).ToString(), Day_Task_IDS = task
        }).ToArray(), [], new[] { 1014, 1015, 1074, 2002, 2102, 2302 }.Select(id => new Mission
        {
            ID = id.ToString(), Task_Type = id == 1015 ? "11" : "18",
            task_value = id switch { 1015 => "3,3", 2002 => "1", 2102 => "5", _ => "30" },
            reward_item = "10001,10"
        }).ToArray());
    }

    private static readonly DateTime Start = new(2026, 12, 28, 2, 0, 0, DateTimeKind.Utc);
    private static readonly Player Role = new() { id = 54, baseLevel = 1, createTime = new DateTimeOffset(Start).ToUnixTimeSeconds() };

    [Fact]
    public void IntermediateFlushesKeepPartialMinutesButReconnectionsDiscardThem()
    {
        var config = Configuration();
        Assert.False(config.Tasks.Single(t => t.Id == 1014).AllowsClientProgress);
        Assert.True(config.Tasks.Single(t => t.Id == 1015).AllowsClientProgress);
        var before = Start.AddMinutes(1).AddTicks(-1);
        Assert.Empty(GM_TaskMgr.OnlineMinuteDeltas(config, Role, Start, Start, before));
        Assert.Empty(GM_TaskMgr.OnlineMinuteDeltas(config, Role, before, before, before.AddSeconds(45)));
        var minute = GM_TaskMgr.OnlineMinuteDeltas(config, Role, Start, before, Start.AddMinutes(1));
        Assert.Equal(5, minute.Count);
        Assert.All(minute, entry => Assert.Equal(1, entry.Minutes));
        Assert.DoesNotContain(minute, entry => entry.Scope.Task.Id == 1015);
        var locked = minute.Single(entry => entry.Scope.Task.Id == 1074);
        Assert.Equal(7, locked.Scope.Day);
        Assert.Equal(1, locked.Scope.OpenDay);
        Assert.Empty(GM_TaskMgr.OnlineMinuteDeltas(config, Role, Start, Start.AddMinutes(1), Start.AddSeconds(119)));
        var next = GM_TaskMgr.OnlineMinuteDeltas(config, Role, Start, Start.AddSeconds(119), Start.AddSeconds(181));
        Assert.All(next, entry => Assert.Equal(2, entry.Minutes));
    }

    [Fact]
    public void WeekAndFixedActivitiesKeepCountingWhenDayAndMonthReset()
    {
        // January 1, 2027 is Friday in UTC+8.
        var midnight = new DateTime(2026, 12, 31, 16, 0, 0, DateTimeKind.Utc);
        var start = midnight.AddSeconds(-40);
        var rows = GM_TaskMgr.OnlineMinuteDeltas(Configuration(), Role, start, start, midnight.AddSeconds(20));
        Assert.Equal(new[] { 1014, 1074, 2102 }, rows.Select(row => row.Scope.Task.Id).Order());
        Assert.All(rows, row => Assert.Equal(1, row.Minutes));
    }

    [Fact]
    public void MondaySeparatesBothDailyAndWeeklyRowsWithoutSplittingMonthlyAndFixedMinutes()
    {
        var monday = new DateTime(2027, 1, 3, 16, 0, 0, DateTimeKind.Utc);
        var start = monday.AddSeconds(-90);
        var rows = GM_TaskMgr.OnlineMinuteDeltas(Configuration(), Role, start, start, monday.AddSeconds(90));
        foreach (int id in new[] { 2002, 2102 })
        {
            var group = rows.Where(row => row.Scope.Task.Id == id).ToArray();
            Assert.Equal(2, group.Length);
            Assert.All(group, row => Assert.Equal(1, row.Minutes));
            Assert.Contains(group, row => row.Scope.Cycle == new DateTimeOffset(monday).ToUnixTimeSeconds());
            Assert.Contains(group, row => row.Scope.Cycle < new DateTimeOffset(monday).ToUnixTimeSeconds());
        }
        foreach (int id in new[] { 1014, 1074, 2302 })
            Assert.Equal(3, rows.Single(row => row.Scope.Task.Id == id).Minutes);
    }

    [Fact]
    public void OnlyMinutesAfterAnActivityUnlocksAreCredited()
    {
        var config = Configuration(openHours: 1);
        var unlock = Start.AddHours(1);
        var start = unlock.AddSeconds(-30);
        Assert.Empty(GM_TaskMgr.OnlineMinuteDeltas(config, Role, start, start, unlock.AddSeconds(59)));
        var rows = GM_TaskMgr.OnlineMinuteDeltas(config, Role, start, unlock.AddSeconds(59), unlock.AddMinutes(1));
        Assert.Equal(5, rows.Count);
        Assert.All(rows, row => Assert.Equal(1, row.Minutes));
    }
}
