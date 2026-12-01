using Framework.Core.Serializer;
using Game.Core.GM_Tower;
using Game.Datas.Excels;
using Game.Datas.Messages;

namespace GameServerTests;

public sealed class TowerConfigurationTests
{
    private static ChapterOverall Floor(int value) => new()
    { Type = "2", StageID = value.ToString() };

    private static TowerSeason Season(int id, string start, string end) => new()
    {
        SeasonID = id.ToString(), SeasonName = "S" + id,
        Activity_OpenLevel = "1", Start_Time = start, End_Time = end
    };

    [Fact]
    public void BeijingFiveOClockAndInclusiveEndSelectExactlyOneSeason()
    {
        TowerConfiguration config = TowerConfiguration.Build(
            new[] { Season(1, "2026.11.1", "2026.11.30"), Season(2, "2026.12.1", "2026.12.31") },
            new[] { Floor(1), Floor(2) }, Array.Empty<Stagedrop>(), _ => true);

        Assert.Equal(1, config.GetCurrentSeason(new DateTime(2026, 11, 30, 20, 59, 59, DateTimeKind.Utc)).SeasonId);
        Assert.Equal(2, config.GetCurrentSeason(new DateTime(2026, 11, 30, 21, 0, 0, DateTimeKind.Utc)).SeasonId);
        Assert.Null(config.GetCurrentSeason(new DateTime(2026, 12, 31, 21, 0, 0, DateTimeKind.Utc)));
        Assert.Empty(config.Stages[1].ClearDropIds);
    }

    [Fact]
    public void RejectsOverlappingSeasonsAndNonContinuousFloors()
    {
        Assert.Throws<InvalidOperationException>(() => TowerConfiguration.Build(
            new[] { Season(1, "2026.11.1", "2026.11.30"), Season(2, "2026.11.30", "2026.12.1") },
            new[] { Floor(1) }, Array.Empty<Stagedrop>(), _ => true));
        Assert.Throws<InvalidOperationException>(() => TowerConfiguration.Build(
            new[] { Season(1, "2026.11.1", "2026.11.30") },
            new[] { Floor(1), Floor(3) }, Array.Empty<Stagedrop>(), _ => true));
    }

    [Fact]
    public void RankResponse_RoundTripsSeasonTiming()
    {
        var response = new ResPullingRank
        {
            status = 1,
            selfIndex = 3,
            self = new RankItem { playerId = 42, highestFloor = 8 },
            seasonId = 2,
            seasonName = "技能赛季",
            seasonEndAtUnix = 3_393_059_400,
            seasonRemainingSeconds = 86_400
        };
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(response, stream, out string error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(
            typeof(ResPullingRank), stream, out Message decoded, out error), error);

        ResPullingRank actual = Assert.IsType<ResPullingRank>(decoded);
        Assert.Equal(42, actual.self.playerId);
        Assert.Equal(2, actual.seasonId);
        Assert.Equal("技能赛季", actual.seasonName);
        Assert.Equal(3_393_059_400, actual.seasonEndAtUnix);
        Assert.Equal(86_400, actual.seasonRemainingSeconds);
    }
}
