using Framework.Core.Serializer;
using Game.Core.GM_Task;
using Game.Datas.Messages;

namespace GameServerTests.Tasks;

public sealed class TaskConfigurationTests
{
    [Fact]
    public void ReadsCurrentConfigurationAndUsesRuleSpecificTargets()
    {
        var config = TaskConfiguration.Load();
        var kill = Assert.Single(config.Tasks.Where(task => task.Id == 1015));
        Assert.Equal(5, kill.Category);
        Assert.Equal(3, kill.Target);
        Assert.True(kill.Matches(new TaskProgressEvent(11, 2, Variant: 3)));
        Assert.False(kill.Matches(new TaskProgressEvent(11, 2, Variant: 2)));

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
    public void BattleTaskProtocolPreservesProgressDictionaryAndClaimGemInstances()
    {
        var report = new ReqUpdateBattleTaskProgress
        {
            battleId = 9876543210,
            operationId = "0123456789abcdef0123456789abcdef",
            taskProgress = new()
            {
                [1015] = 8,
                [1016] = 9
            }
        };
        var decoded = RoundTrip(report);
        Assert.Equal(report.battleId, decoded.battleId);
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

    private static T RoundTrip<T>(T message) where T : Message
    {
        using var buffer = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(message, buffer, out string error), error);
        buffer.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(T), buffer, out var decoded, out error), error);
        return Assert.IsType<T>(decoded);
    }
}
