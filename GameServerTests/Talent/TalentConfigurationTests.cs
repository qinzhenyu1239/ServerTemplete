using Game.Core.GM_Talent;
using Game.Core.GM_Tower;
using Framework.Core.Utils;
using Game.Datas.Excels;

namespace GameServerTests.Talent;

public sealed class TalentConfigurationTests
{
    [Fact]
    public void DeployedCsv_UsesPointItemsFromTowerSeasons()
    {
        string previous = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = AppContext.BaseDirectory;
            Item[] items = ExcelUtils.GetConfigDatas<Item>(nameof(Item)).ToArray();
            TowerConfiguration tower = TowerConfiguration.Build(
                ExcelUtils.GetConfigDatas<TowerSeason>(nameof(TowerSeason)),
                ExcelUtils.GetConfigDatas<ChapterOverall>(nameof(ChapterOverall)),
                ExcelUtils.GetConfigDatas<Stagedrop>(nameof(Stagedrop)), _ => true,
                hasItem: id => items.Any(item => item.id == id), itemRows: items);
            TalentConfiguration talent = TalentConfiguration.Build(
                ExcelUtils.GetConfigDatas<Game.Datas.Excels.TalentTree>("TalentTree"), tower.Seasons);
            foreach (TowerSeasonDefinition season in tower.Seasons)
            {
                Assert.True(talent.Configured(season.SeasonId));
                Assert.Equal(season.PointItemId, talent.GetPointItemId(season.SeasonId));
                Assert.Equal(9, items.Single(item => item.id == season.PointItemId).type);
            }
        }
        finally { Environment.CurrentDirectory = previous; }
    }

    [Fact]
    public void Build_ParsesParentsMajorTalentAndPointItem()
    {
        TalentConfiguration configuration = TalentConfiguration.Build(new[]
        {
            Node("1", "1", "1", "1", "1001", "1", "2", "1002"),
            Node("1", "1", "1", "1", "1002", "1", "2", ""),
            Node("1", "1", "1", "2", "1099", "", "", "")
        }, new[] { new TowerSeasonDefinition { SeasonId = 1, PointItemId = 9001, PointItemMaximum = 9999 } });

        IReadOnlyDictionary<int, TalentNodeDefinition> season = configuration.GetSeason(1);
        Assert.Equal(9001, configuration.GetPointItemId(1));
        Assert.Equal(9999, configuration.GetPointItemMaximum(1));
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
        }, Array.Empty<TowerSeasonDefinition>()));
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
