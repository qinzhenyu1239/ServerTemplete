using Game.Core.GM_AFK;
using Game.Datas.Excels;

public sealed class AFKSettlementTests
{
    private static readonly DateTime Start = new(2026, 12, 28, 8, 0, 0, 123, DateTimeKind.Utc);
    private const string Sample = "10001,10,100|10092,1,100|30001,1,20|30001,1,40";

    [Fact]
    public void Build_UsesUnlockLevelAndActiveNormalStagesOnly()
    {
        var config = AFKConfiguration.Build(
            [new() { FeatureKey = "Sweep", BaseLevel = "2" }, new() { FeatureKey = "AFK", BaseLevel = "7" }],
            [Chapter(3, "10001,10,100|10001,2,100|30001,1,40", "240"),
                Chapter(4, null), new() { Type = "2", StageID = "3" }],
            [3], HasItem);

        Assert.Equal(7, config.RequiredBaseLevel);
        var stage = Assert.Single(config.Stages).Value;
        Assert.Equal(240, stage.IntervalSeconds);
        Assert.Equal(180, Assert.Single(stage.HourlyRewards).Value);
        Assert.Equal(180, stage.HourlyRewards[10001]);
    }

    [Theory]
    [InlineData("0", Sample)]
    [InlineData("28801", Sample)]
    [InlineData("", Sample)]
    [InlineData("300", null)]
    [InlineData("300", "10001,0,100")]
    [InlineData("300", "10001,1,100|9999,1,50")]
    [InlineData("300", "10001,1,100|30001,1,-1")]
    [InlineData("300", "10001,1,100|30001,1,101")]
    [InlineData("300", "10001,1,100|30001,1")]
    [InlineData("300", "10001,1,100|")]
    [InlineData("300", "30001,1,20")]
    public void Build_RejectsInvalidRewardOrInterval(string seconds, string reward) =>
        Assert.Throws<InvalidOperationException>(() => Config(Chapter(1, reward, seconds)));

    [Fact]
    public void Build_RejectsMissingOrAmbiguousKeys()
    {
        FeatureUnlock afk = new() { FeatureKey = "AFK", BaseLevel = "2" };
        var row = Chapter(1);
        Assert.Throws<InvalidOperationException>(() => AFKConfiguration.Build([], [row], [1], HasItem));
        Assert.Throws<InvalidOperationException>(() => AFKConfiguration.Build([afk, afk], [row], [1], HasItem));
        Assert.Throws<InvalidOperationException>(() => AFKConfiguration.Build([afk], [row], [1, 2], HasItem));
        Assert.Throws<InvalidOperationException>(() => Config(row, row));
        afk.BaseLevel = "0";
        Assert.Throws<InvalidOperationException>(() => AFKConfiguration.Build([afk], [row], [1], HasItem));
    }

    [Fact]
    public void Settle_OnlyRollsNewCompletePeriods_AndKeepsDuplicateRollsIndependent()
    {
        var config = Config(Chapter(1));
        var initial = Fresh();
        var rolls = new Queue<int>([19, 39, 20, 40, 20, 39]);
        var before = Start.AddSeconds(300).AddTicks(-1);
        Assert.Same(initial, AFKSettlement.Settle(config, initial, before, rollPercent: rolls.Dequeue));
        Assert.Equal(1, AFKSettlement.NextRewardSeconds(config, initial, before));

        var first = AFKSettlement.Settle(config, initial, Start.AddMinutes(5), rollPercent: rolls.Dequeue);
        Assert.Equal(2, first.Rewards[30001]);
        Assert.Empty(initial.Rewards);
        Assert.Same(first, AFKSettlement.Settle(config, first, Start.AddMinutes(9), rollPercent: rolls.Dequeue));

        var third = AFKSettlement.Settle(config, first, Start.AddMinutes(15), rollPercent: rolls.Dequeue);
        Assert.Empty(rolls);
        Assert.Equal(30, third.Rewards[10001]);
        Assert.Equal(3, third.Rewards[10092]);
        Assert.Equal(3, third.Rewards[30001]);
        Assert.Equal(2, first.Rewards[30001]);
        Assert.Equal(300, AFKSettlement.NextRewardSeconds(config, third, third.SettledAt));
    }

    [Fact]
    public void Settle_PreservesOldRewardsAndCarriesUnusedSecondsAcrossChapters()
    {
        var config = Config(Chapter(3, "10001,10,100"), Chapter(4, "10001,20,100"), Chapter(5, "10001,30,100"));
        var switched = AFKSettlement.Settle(config, Fresh(3), Start.AddMinutes(17), 4);
        Assert.Equal(Start.AddMinutes(15), switched.SettledAt);
        Assert.Equal(30, switched.Rewards[10001]);
        Assert.Equal(180, AFKSettlement.NextRewardSeconds(config, switched, Start.AddMinutes(17)));
        Assert.Same(switched, AFKSettlement.Settle(config, switched, Start.AddMinutes(18), 3));
        Assert.Same(switched, AFKSettlement.Settle(config, switched, Start.AddMinutes(19), 10004));

        var advanced = AFKSettlement.Settle(config, switched, Start.AddMinutes(30), 5);
        Assert.Equal(90, advanced.Rewards[10001]);
        var final = AFKSettlement.Settle(config, advanced, Start.AddHours(1));
        Assert.Equal(270, final.Rewards[10001]);
        Assert.Equal(Start, final.StartTime);
        Assert.Equal(5, final.StageId);
        Assert.Equal(17, final.CycleId);
        Assert.Equal(3600, AFKSettlement.Elapsed(final, Start.AddHours(1)));
    }

    [Theory]
    [InlineData("60", 10, 1020, 60)]
    [InlineData("90", 5, 990, 60)]
    [InlineData("600", 0, 900, 480)]
    public void Settle_CarriesRemainderIntoDifferentIntervals(string interval, int bonus, int cursor, int remaining)
    {
        var config = Config(Chapter(1, "10001,1,100"), Chapter(2, "10092,5,100", interval));
        var now = Start.AddMinutes(17);
        var state = AFKSettlement.Settle(config, Fresh(), now, 2);
        Assert.Equal(3, state.Rewards[10001]);
        Assert.Equal(bonus, state.Rewards.GetValueOrDefault(10092));
        Assert.Equal(Start.AddSeconds(cursor), state.SettledAt);
        Assert.Equal(remaining, AFKSettlement.NextRewardSeconds(config, state, now));
        Assert.Same(state, AFKSettlement.Settle(config, state, now));
    }

    [Fact]
    public void Settle_EightHoursLimitsOfflineRewardsAndRandomRollCount()
    {
        var config = Config(Chapter(1));
        var now = Start.AddDays(30);
        int rolls = 0;
        var state = AFKSettlement.Settle(config, Fresh(), now, rollPercent: () => { rolls++; return 99; });
        Assert.Equal(192, rolls);
        Assert.Equal(960, state.Rewards[10001]);
        Assert.Equal(96, state.Rewards[10092]);
        Assert.False(state.Rewards.ContainsKey(30001));
        Assert.Equal(28800, AFKSettlement.Elapsed(state, now));
        Assert.Equal(Start.AddHours(8), state.SettledAt);
        Assert.Equal(0, AFKSettlement.NextRewardSeconds(config, state, now));
        Assert.Same(state, AFKSettlement.Settle(config, state, now.AddHours(2)));
    }

    [Fact]
    public void Settle_ChangingToShorterIntervalAfterCapDoesNotRevaluePartialPeriod()
    {
        var config = Config(Chapter(1, "10001,1,100", "1000"), Chapter(2, "10092,1,100", "60"));
        var last = AFKSettlement.Settle(config, Fresh(), Start.AddSeconds(28000));
        Assert.Equal(0, AFKSettlement.NextRewardSeconds(config, last, last.SettledAt));
        var state = AFKSettlement.Settle(config, last, Start.AddHours(8), 2);
        Assert.Equal(2, state.StageId);
        Assert.Equal(28, state.Rewards[10001]);
        Assert.Single(state.Rewards);
        Assert.Same(state, AFKSettlement.Settle(config, state, Start.AddDays(1)));
    }

    [Fact]
    public void Settle_ClockRollbackNeverReopensSettledTime()
    {
        var config = Config(Chapter(1, "10001,1,100"));
        var state = Fresh();
        Assert.Equal(0, AFKSettlement.Elapsed(state, Start.AddMinutes(-1)));
        var settled = AFKSettlement.Settle(config, state, Start.AddMinutes(10));
        Assert.Equal(600, AFKSettlement.Elapsed(settled, Start.AddMinutes(3)));
        Assert.Same(settled, AFKSettlement.Settle(config, settled, Start.AddMinutes(3)));
        Assert.Same(settled, AFKSettlement.Settle(config, settled, Start.AddMinutes(10)));
        Assert.Equal(3, AFKSettlement.Settle(config, settled, Start.AddMinutes(15)).Rewards[10001]);
    }

    private static AFKState Fresh(int id = 1) => new(id, Start, Start, new Dictionary<int, long>(), 17);

    private static ChapterOverall Chapter(int id, string reward = Sample, string seconds = "300") =>
        new() { Type = "1", StageID = id.ToString(), AFKReward = reward, AFKRewardTime = seconds };

    private static bool HasItem(int id) => id is 10001 or 10092 or 30001;

    private static AFKConfiguration Config(params ChapterOverall[] chapters) =>
        AFKConfiguration.Build([new() { FeatureKey = "AFK", BaseLevel = "2" }], chapters,
            chapters.Select(chapter => int.Parse(chapter.StageID)).ToArray(), HasItem);
}
