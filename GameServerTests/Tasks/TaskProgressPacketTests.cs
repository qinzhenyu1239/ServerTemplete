using Framework.Core.Serializer;
using Game.Core.GM_Config;
using Game.Core.GM_Task;
using Game.Datas.Messages;
using Game.Entries.Modules;
using Xunit.Abstractions;

namespace GameServerTests.Tasks;

public sealed class TaskProgressPacketTests(ITestOutputHelper output)
{
    private static byte[] Encode(Message message)
    {
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(message, stream, out var error), error);
        return stream.ToArray();
    }

    private static T Decode<T>(byte[] bytes) where T : Message
    {
        using var stream = new MemoryStream(bytes);
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(T), stream, out var decoded, out var error), error);
        return Assert.IsType<T>(decoded);
    }

    [Fact]
    public void FullRewardsAreSortedAndNeverSharedAcrossResponses()
    {
        var task = new TaskDefinition(11, 1, 1, [1], 10, new Dictionary<int, long> { [9] = 25, [2] = 8 });
        var view = new TaskProgressView(task, 3, 0, 0, 4, 2);
        var first = GM_TaskMgr.MapTask(view);
        first.rewards[0].quantity = 0;
        first.rewards.Clear();
        var second = GM_TaskMgr.MapTask(view);
        Assert.Equal(new[] { (2, 8L), (9, 25L) }, second.rewards.Select(r => (r.itemId, r.quantity)));
    }

    [Fact]
    public void OptInAndFiltersSurviveRoundTrip()
    {
        Assert.False(Decode<ReqGetTaskProgress>([]).compact);
        var request = Decode<ReqGetTaskProgress>(Encode(new ReqGetTaskProgress { category = 5, taskId = 1013, compact = true }));
        Assert.True(request.compact);
        Assert.Equal(5, request.category);
        Assert.Equal(1013, request.taskId);
        var empty = Decode<ResGetTaskProgress>(Encode(TaskModule.MapTaskProgress([], true)));
        Assert.Empty(empty.groups);
        Assert.Empty(empty.tasks);
    }

    [Fact]
    public void SameTaskAcrossActivitiesPreservesOrderDayAndLongProgress()
    {
        var definition = new TaskDefinition(1013, 5, 1, [1], 9000000000L, new Dictionary<int, long> { [10001] = 10 });
        TaskProgressView[] rows =
        [
            new(definition, 2, 1800000000, 1, 0, 1),
            new(definition, 3, 1800000100, 2, 5000000000, 2),
            new(definition, 2, 1800000200, 1, 9000000000, 3),
            new(definition, 2, 1800000200, 2, 9000000000, 4)
        ];
        Verify(rows);
        var legacy = Decode<ResGetTaskProgress>(Encode(TaskModule.MapTaskProgress(rows, false)));
        Assert.All(legacy.tasks, row => Assert.Equal(10, Assert.Single(row.rewards).quantity));
    }

    [Fact]
    public void SharedMissionSampleShrinksAndKeepsAllDynamicFields()
    {
        var config = GM_ConfigMgr.Instance.Build(TaskModule.Instance.Init, null, false, null).Tasks;
        var utc = new DateTime(2026, 12, 21, 3, 0, 0, DateTimeKind.Utc);
        var views = config.Tasks.Where(x => x.Category != 5)
            .Select(x => new TaskProgressView(x, TaskConfiguration.Period(x.Category, utc), 0, 0, 0, 2)).ToList();
        foreach (var activity in config.SelectActivities(utc, utc.AddDays(-3), 100))
            foreach (var task in config.Tasks.Where(x => activity.Days.ContainsKey(x.Id)))
                views.Add(new(task, activity.Id, TaskConfiguration.CycleStart(activity.Cycle, utc),
                    activity.Days[task.Id], 0, activity.Days[task.Id] > 4 ? 1 : 2, 4));
        Assert.NotEmpty(views);
        var (oldSize, newSize) = Verify(views);
        output.WriteLine($"169 sample: {views.Count} tasks, {oldSize} -> {newSize} bytes");
        Assert.True(newSize * 2 < oldSize);
        var bytes = Encode(TaskModule.MapTaskProgress(views, true, true));
        var sparse = Decode<ResGetTaskProgress>(bytes);
        Assert.NotEmpty(sparse.scopes);
        Assert.Empty(sparse.groups);
        Assert.Empty(sparse.tasks);
        Assert.All(sparse.scopes, scope => Assert.Empty(scope.entries));
        Assert.NotNull(sparse.snapshotStamp);
        Assert.True(bytes.Length * 2 < newSize);
        for (int i = 0; i < Math.Min(20, views.Count); i++)
            views[i] = views[i] with { Progress = 1 };
        var changed = Encode(TaskModule.MapTaskProgress(views, true, true));
        Assert.NotEqual(sparse.snapshotStamp, Decode<ResGetTaskProgress>(changed).snapshotStamp);
        output.WriteLine($"169 sparse: {bytes.Length} bytes, 20 changes: {changed.Length} bytes");
    }

    [Fact]
    public void SparseScopesPreserveLockedProgressClaimsAndRepeatIds()
    {
        Assert.False(Decode<ReqGetTaskProgress>([24, 1]).sparse);
        var request = Decode<ReqGetTaskProgress>([32, 1, 24, 1]);
        Assert.True(request.compact && request.sparse);
        var task = new TaskDefinition(1013, 5, 1, [1], 9000000000L, new Dictionary<int, long>());
        TaskProgressView[] rows =
        [
            new(task, 2, 100, 3, 0, 1, 2),
            new(task, 2, 200, 3, 5000000000, 1, 2),
            new(task, 3, 200, 1, 9000000000, 3, 2),
            new(task, 4, 200, 1, 0, 4, 2),
            new(task, 5, 200, 1, 40, 2, 2)
        ];
        var result = Decode<ResGetTaskProgress>(Encode(TaskModule.MapTaskProgress(rows, true, true)));
        Assert.Equal(rows.Length, result.scopes.Count);
        Assert.Empty(result.scopes[0].entries);
        foreach (var pair in rows.Zip(result.scopes))
        {
            var (row, scope) = pair;
            Assert.Equal((row.Period, row.Cycle, row.OpenDay), (scope.periodId, scope.cycleStartAt, scope.openDay));
            var entry = scope.entries.SingleOrDefault();
            Assert.Equal(row.Progress, entry?.progress ?? 0);
            Assert.Equal(row.State, entry == null ? (row.Day > scope.openDay ? 1 : 2) : entry.state ?? 2);
        }
        Assert.Equal(rows.Length, TaskModule.MapTaskProgress(rows, false, true).tasks.Count);
        Assert.Null(TaskModule.MapTaskProgress(rows, true).snapshotStamp);
        Assert.NotNull(Decode<ResGetTaskProgress>(Encode(TaskModule.MapTaskProgress([], true, true))).snapshotStamp);
    }

    private static (int, int) Verify(IReadOnlyList<TaskProgressView> rows)
    {
        byte[] oldBytes = Encode(TaskModule.MapTaskProgress(rows, false));
        byte[] newBytes = Encode(TaskModule.MapTaskProgress(rows, true));
        var old = Decode<ResGetTaskProgress>(oldBytes);
        var current = Decode<ResGetTaskProgress>(newBytes);
        Assert.Equal(old.status, current.status);
        Assert.Empty(old.groups);
        Assert.Empty(current.tasks);
        Assert.Equal(rows.Count, old.tasks.Count);
        Assert.Equal(old.tasks.Select(x => (x.taskId, x.category, x.periodId, x.cycleStartAt, x.day, x.progress, x.state)),
            current.groups.SelectMany(g => g.entries.Select(x =>
                (x.taskId, g.category, g.periodId, g.cycleStartAt, g.day, x.progress ?? 0, x.state ?? TaskProgressEntry.DefaultState))));
        return (oldBytes.Length, newBytes.Length);
    }
}
