using Game.Core.GM_Talent;

namespace GameServerTests.Talent;

public sealed class TalentRulesTests
{
    [Fact]
    public void MajorTalents_AreExclusiveWithinEachTreeType()
    {
        var definitions = new[] { Major(11, 1, 1), Major(12, 1, 1), Major(21, 2, 3) }
            .ToDictionary(node => node.TalentId);
        Assert.True(GM_TalentMgr.ValidateRequested(new[]
            { State(11, 1, 1, 1), State(12, 1, 1, 0), State(21, 2, 3, 1) }, definitions));
        Assert.False(GM_TalentMgr.ValidateRequested(new[]
            { State(11, 1, 1, 1), State(12, 1, 1, 1), State(21, 2, 3, 1) }, definitions));
    }

    [Fact]
    public void FloorThreshold_CannotUsePointsFromAnotherTreeType()
    {
        var definitions = new[]
        {
            new TalentNodeDefinition { TalentId = 11, TreeType = 1, TreeId = 1, MaxLevel = 5, PointCost = 1 },
            new TalentNodeDefinition { TalentId = 12, TreeType = 1, TreeId = 1, MaxLevel = 1, Floor = 5 },
            new TalentNodeDefinition { TalentId = 21, TreeType = 2, TreeId = 3, MaxLevel = 5, PointCost = 1 }
        }.ToDictionary(node => node.TalentId);
        Assert.False(GM_TalentMgr.ValidateRequested(new[]
            { State(11, 1, 1, 0), State(12, 1, 1, 1), State(21, 2, 3, 5) }, definitions));
        Assert.True(GM_TalentMgr.ValidateRequested(new[]
            { State(11, 1, 1, 5), State(12, 1, 1, 1), State(21, 2, 3, 0) }, definitions));
    }

    [Fact]
    public void SelectedBranch_MustIncludeZeroLevelNodesAndCannotMixBranches()
    {
        var definitions = new[] { Major(11, 1, 1), Major(12, 1, 1), Major(13, 1, 2) }
            .ToDictionary(node => node.TalentId);
        Assert.False(GM_TalentMgr.ValidateRequested(new[] { State(11, 1, 1, 1) }, definitions));
        Assert.False(GM_TalentMgr.ValidateRequested(new[]
            { State(11, 1, 1, 0), State(12, 1, 1, 0), State(13, 1, 2, 0) }, definitions));
        Assert.True(GM_TalentMgr.ValidateRequested(new[]
            { State(11, 1, 1, 0), State(12, 1, 1, 0) }, definitions));
        Assert.False(GM_TalentMgr.ValidateRequested(Array.Empty<TalentNodeSnapshot>(), definitions));
    }

    private static TalentNodeDefinition Major(int id, int type, int tree) => new()
        { TalentId = id, TreeType = type, TreeId = tree, TalentType = 2, MaxLevel = 1 };

    private static TalentNodeSnapshot State(int id, int type, int tree, int level) => new()
        { TalentId = id, TreeType = type, TreeId = tree, Level = level };
}
