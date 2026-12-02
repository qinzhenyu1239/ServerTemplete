using Game.Core.GM_Talent;
using Game.Datas.Excels;

namespace GameServerTests.Talent;

public sealed class TalentConfigurationTests
{
    [Fact]
    public void Build_ParsesParentsMajorTalentAndPointItem()
    {
        TalentConfiguration configuration = TalentConfiguration.Build(new[]
        {
            Node("1", "1", "1", "1", "1001", "1", "2", "1002"),
            Node("1", "1", "1", "1", "1002", "1", "2", ""),
            Node("1", "1", "1", "2", "1099", "", "", "")
        }, new[] { new Item { id = 9001, name_cn = "天赋点", ItemMAX = 9999 } });

        IReadOnlyDictionary<int, TalentNodeDefinition> season = configuration.GetSeason(1);
        Assert.Equal(9001, configuration.PointItemId);
        Assert.Equal(9999, configuration.PointItemMaximum);
        Assert.Equal(new[] { 1001 }, season[1002].Parents);
        Assert.True(season[1099].IsMajor);
        Assert.Equal(1, season[1099].MaxLevel);
        Assert.Equal(0, season[1099].PointCost);
    }

    [Fact]
    public void Build_RejectsUnlockAcrossTrees()
    {
        Assert.Throws<InvalidOperationException>(() => TalentConfiguration.Build(new[]
        {
            Node("1", "1", "1", "1", "1001", "1", "1", "2001"),
            Node("1", "1", "2", "1", "2001", "1", "1", "")
        }, Array.Empty<Item>()));
    }

    private static Game.Datas.Excels.TalentTree Node(string season, string treeType, string treeId,
        string talentType, string talentId, string pointCost, string maxLevel, string unlock) => new()
    {
        ID = talentId,
        Season = season,
        TreeType = treeType,
        TreeID = treeId,
        TalentType = talentType,
        TalentID = talentId,
        Floor = "0",
        PointCost = pointCost,
        TalentLv = maxLevel,
        Unlock = unlock
    };
}
