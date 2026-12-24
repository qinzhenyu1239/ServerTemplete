using Game;
using Game.Core.GM_Chapter;
using Game.Core.GM_Item;
using Game.Core.EntityMgr;
using Game.Datas.DBEntities;
using Game.Datas.Excels;
using Game.Datas.GMEntities;
using Game.Entries.Modules;
using GameServerTests.Gacha;
using Framework.Core.Utils;

public sealed class ChapterConfigurationTests
{
    [Fact]
    public void IsUnlocked_MatchesFullListForSparseStagesAndLegacyProgress()
    {
        var config = ChapterConfiguration.Build(
            new[] { Chapter(1, 10001), Chapter(3, 10003) },
            Drops(1, 1).Concat(Drops(10001, 101))
                .Concat(Drops(3, 201)).Concat(Drops(10003, 301)).ToArray(), _ => true);
        foreach (int mainStage in new[] { 0, 1, 2, 3, 4 })
        foreach (int cleared in new[] { 0, 1, 3, 10001 })
        {
            var progress = new[] { new ChapterProgressSnapshot { StageId = cleared, ClearedAt = DateTime.UtcNow } };
            var unlocked = config.GetUnlocked(progress, mainStage);
            foreach (var stage in config.Stages.Values)
                Assert.Equal(unlocked.Contains(stage.StageId),
                    config.IsUnlocked(stage, mainStage, id => id == cleared));
        }
        Assert.True(config.IsUnlocked(config.Stages[3], 3, _ => throw new InvalidOperationException()));
        Assert.True(config.IsUnlocked(config.Stages[10001], 2, _ => throw new InvalidOperationException()));
    }

    [Fact]
    public void Build_AllowsRepeatedStageWaveRowsAndKeepsEveryDrop()
    {
        ChapterConfiguration configuration = ChapterConfiguration.Build(
            new[] { Chapter(1, 10001) },
            Drops(1, 1).Concat(Drops(10001, 101).Append(
                new Stagedrop { ID = "999", Type = "1", Stage_ID = "10001", WaveID = "6", Drop_ID = "999" }))
                .ToArray(),
            _ => true);

        Assert.Equal(2, configuration.Stages[10001].DropsByWave[6].Count);
        Assert.Contains(107, configuration.Stages[10001].DropsByWave[6]);
        Assert.Contains(999, configuration.Stages[10001].DropsByWave[6]);
    }

    [Fact]
    public void GetUnlocked_UnlocksNextNormalAndMatchingNightmareAfterClear()
    {
        ChapterConfiguration configuration = ChapterConfiguration.Build(
            new[] { Chapter(1, 10001), Chapter(2, 10002) },
            Drops(1, 1).Concat(Drops(10001, 101))
                .Concat(Drops(2, 201)).Concat(Drops(10002, 301)).ToArray(),
            _ => true);

        IReadOnlyList<int> unlocked = configuration.GetUnlocked(new[]
        {
            new ChapterProgressSnapshot { StageId = 1, HighestWave = 20, ClearedAt = DateTime.UtcNow }
        });

        Assert.Contains(1, unlocked);
        Assert.Contains(2, unlocked);
        Assert.Contains(10001, unlocked);
        Assert.DoesNotContain(10002, unlocked);
    }

    [Fact]
    public void DeployedCsvs_BuildAllConfiguredChaptersWithExpectedCheckpoints()
    {
        IReadOnlyCollection<ChapterOverall> chapters =
            ExcelUtils.GetConfigDatas<ChapterOverall>(nameof(ChapterOverall));
        ItemUseConfiguration itemConfiguration = ItemModule.BuildUseConfiguration(
            ExcelUtils.GetConfigDatas<Item>(nameof(Item)),
            ExcelUtils.GetConfigDatas<Dropgroup>(nameof(Dropgroup)),
            ExcelUtils.GetConfigDatas<Dropbase>(nameof(Dropbase)));
        ChapterConfiguration chapterConfiguration = ChapterConfiguration.Build(
            chapters,
            ExcelUtils.GetConfigDatas<Stagedrop>(nameof(Stagedrop)),
            itemConfiguration.AllDrops.ContainsKey);

        Assert.Equal(chapters.Count(row => row.Type == "1"),
            chapterConfiguration.NormalStageIds.Count);
        Assert.True(chapterConfiguration.Stages.Count > chapterConfiguration.NormalStageIds.Count);
        Assert.All(chapterConfiguration.Stages.Values,
            stage => Assert.Equal(new[] { 1, 6, 13, 19, 20 },
                stage.DropsByWave.Keys.OrderBy(wave => wave)));
    }

    [Fact]
    public void GetSnapshot_UsesLoadedOnlineChapterComponentBeforeDatabase()
    {
        const long playerId = -930001;
        var configurationField = typeof(GM_ChapterMgr).GetProperty(
            "configuration",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        object previousConfiguration = configurationField.GetValue(GM_ChapterMgr.Instance);
        GM_EntityMgr.Instance.Init();
        GM_PlayerEntity entity = GachaMySqlTestEnvironment.AddOnlinePlayer(
            playerId, new Dictionary<int, long>());
        entity.uPlayer.playerInfo = new Player { id = playerId, mainStage = 1 };
        entity.uChapter.isLoaded = true;
        entity.uChapter.progress = new Dictionary<int, ChapterProgressSnapshot>
        {
            [1] = new ChapterProgressSnapshot
            {
                StageId = 1, HighestWave = 20, ClearedAt = DateTime.UtcNow
            }
        };
        ChapterConfiguration configuration = ChapterConfiguration.Build(
            new[] { Chapter(1, 10001), Chapter(2, 10002) },
            Drops(1, 1).Concat(Drops(10001, 101))
                .Concat(Drops(2, 201)).Concat(Drops(10002, 301)).ToArray(),
            _ => true);
        GM_ChapterMgr.Instance.Configure(configuration);

        try
        {
            ChapterSnapshotResult result = GM_ChapterMgr.Instance.GetSnapshot(playerId);

            Assert.Equal((int)Respones.OK, result.Status);
            Assert.Single(result.Progress);
            Assert.Equal(20, result.Progress[0].HighestWave);
            Assert.Contains(2, result.UnlockedStageIds);
            Assert.Contains(10001, result.UnlockedStageIds);
        }
        finally
        {
            configurationField.SetValue(GM_ChapterMgr.Instance, previousConfiguration);
            GM_EntityMgr.Instance.RemovePlayer(playerId);
        }
    }

    private static ChapterOverall Chapter(int normal, int nightmare) => new()
    {
        ID = normal.ToString(), StageID = normal.ToString(), Type = "1",
        Physical_Output = "10,10027", NightmareStageID = nightmare.ToString(),
        Vit_Output = "15,10027"
    };

    private static IEnumerable<Stagedrop> Drops(int stageId, int dropBase)
    {
        int[] waves = { 1, 6, 13, 19, 20 };
        for (int index = 0; index < waves.Length; index++)
            yield return new Stagedrop
            {
                ID = $"{stageId}-{index}", Type = "1", Stage_ID = stageId.ToString(),
                WaveID = waves[index].ToString(), Drop_ID = (dropBase + waves[index]).ToString()
            };
    }
}
