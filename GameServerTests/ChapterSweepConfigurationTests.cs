using Game.Core.GM_Chapter;
using Game.Core.GM_Item;
using Game.Datas.Excels;
using Game.Entries.Modules;
using Framework.Core.Utils;

public sealed class ChapterSweepConfigurationTests
{
    [Fact]
    public void Build_IndexesSweepRewardByStage()
    {
        ChapterConfiguration configuration = ChapterConfiguration.Build(
            Chapters(),
            Drops(),
            new[]
            {
                new Sweepdrop
                {
                    ID = "1", Type = "1", Stage_ID = "1", Drop_ID = "501"
                }
            },
            _ => true);

        Assert.Equal(501, configuration.SweepDropByStage[1]);
    }

    [Fact]
    public void Build_RejectsDuplicateSweepStage()
    {
        Sweepdrop[] sweeps =
        {
            new() { ID = "1", Type = "1", Stage_ID = "1", Drop_ID = "501" },
            new() { ID = "2", Type = "1", Stage_ID = "1", Drop_ID = "502" }
        };

        Assert.Throws<ArgumentException>(() =>
            ChapterConfiguration.Build(Chapters(), Drops(), sweeps, _ => true));
    }

    [Fact]
    public void Build_RejectsUnknownSweepDrop()
    {
        Sweepdrop[] sweeps =
        {
            new() { ID = "1", Type = "1", Stage_ID = "1", Drop_ID = "501" }
        };

        Assert.Throws<InvalidOperationException>(() =>
            ChapterConfiguration.Build(Chapters(), Drops(), sweeps, _ => false));
    }

    [Fact]
    public void DeployedCsvs_ProvideSweepRewardForEveryNormalChapter()
    {
        ItemUseConfiguration itemConfiguration = ItemModule.BuildUseConfiguration(
            ExcelUtils.GetConfigDatas<Item>(nameof(Item)),
            ExcelUtils.GetConfigDatas<Dropgroup>(nameof(Dropgroup)),
            ExcelUtils.GetConfigDatas<Dropbase>(nameof(Dropbase)));
        ChapterConfiguration configuration = ChapterConfiguration.Build(
            ExcelUtils.GetConfigDatas<ChapterOverall>(nameof(ChapterOverall)),
            ExcelUtils.GetConfigDatas<Stagedrop>(nameof(Stagedrop)),
            ExcelUtils.GetConfigDatas<Sweepdrop>(nameof(Sweepdrop)),
            itemConfiguration.AllDrops.ContainsKey);

        Assert.All(configuration.NormalStageIds,
            stageId => Assert.True(configuration.SweepDropByStage.ContainsKey(stageId)));
    }

    private static ChapterOverall[] Chapters() =>
        new[]
        {
            new ChapterOverall
            {
                ID = "1", Type = "1", StageID = "1", NightmareStageID = "10001",
                Physical_Output = "10,10027", Vit_Output = "15,10027"
            }
        };

    private static Stagedrop[] Drops()
    {
        int[] waves = { 1, 6, 13, 19, 20 };
        return waves.SelectMany(wave => new[]
        {
            new Stagedrop
            {
                ID = $"1-{wave}", Type = "1", Stage_ID = "1",
                WaveID = wave.ToString(), Drop_ID = (100 + wave).ToString()
            },
            new Stagedrop
            {
                ID = $"10001-{wave}", Type = "1", Stage_ID = "10001",
                WaveID = wave.ToString(), Drop_ID = (200 + wave).ToString()
            }
        }).ToArray();
    }
}
