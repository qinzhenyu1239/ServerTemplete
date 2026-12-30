using Framework.Core.Idempotency;
using Framework.Core.Serializer;
using Framework.Core.Utils;
using Game.Core.GM_MonsterAtlas;
using Game.Datas.Excels;
using Game.Datas.Messages;

namespace GameServerTests;

public sealed class MonsterAtlasTests
{
    [Fact]
    public void InvalidViewedBatchesAreRejectedBeforeDatabaseAccess()
    {
        var manager = GM_MonsterAtlasMgr.Instance;
        foreach (var ids in new[] { null, Array.Empty<int>(), new[] { 1, 0 }, Enumerable.Range(1, 65).ToArray() })
            Assert.Equal((int)Game.Respones.InvalidParams, manager.MarkViewedBatch(1, ids));
    }

    [Fact]
    public void SameStageAndWaveUseTheCorrectGameplayType()
    {
        var config = new MonsterAtlasConfiguration(
            ExcelUtils.GetConfigDatas<MonsterAtlas>(nameof(MonsterAtlas)),
            ExcelUtils.GetConfigDatas<EnemyStageData>(nameof(EnemyStageData)),
            ExcelUtils.GetConfigDatas<Monster>(nameof(Monster)));

        var reported = new[] { new MonsterEncounter(2, 1), new MonsterEncounter(2, 7), new MonsterEncounter(1, 1) };
        Assert.Equal(new[] { 1, 2 }, config.Resolve(1, 1, 7, reported));
        Assert.Equal(new[] { 1 }, config.Resolve(1, 1, 6, reported));
        Assert.Equal(new[] { 1 }, config.Resolve(2, 1, 7, reported));
        Assert.Equal(new[] { 2 }, config.Resolve(2, 2, 7, reported));
    }

    [Fact]
    public void RequestsWithoutAnAtlasReportKeepTheExistingOperationHash()
    {
        Assert.Equal(OperationRequestHasher.Compute("stage-settle", 17L, 2, 0, 10),
            MonsterAtlasSettlement.Hash("stage-settle", 17, 2, 0, 10, null));
    }

    [Fact]
    public void AtlasAndBothBattleContractsRoundTrip()
    {
        var encounter = new MonsterEncounterMessage { monsterId = 3, wave = 7 };
        var chapter = RoundTrip(new ReqSettleStageBattle
        {
            battleId = 10, battleResult = 1, highestWave = 20, encounteredMonsters = new() { encounter },
            remainingHp = 0.750001f, inventoryVersion = 31
        });
        Assert.Equal(7, Assert.Single(chapter.encounteredMonsters).wave);
        Assert.Equal(0.750001f, chapter.remainingHp);
        Assert.Equal(31, chapter.inventoryVersion);
        Assert.Equal(3, Assert.Single(RoundTrip(new ReqSettleTowerBattle
            { battleId = 10, battleResult = 2, highestWave = 6, encounteredMonsters = new() { encounter } }).encounteredMonsters).monsterId);
        Assert.Equal(3, Assert.Single(RoundTrip(new ResSettleStageBattle
            { newlyUnlockedAtlasIds = new() { 3 } }).newlyUnlockedAtlasIds));
        Assert.Equal(3, Assert.Single(RoundTrip(new ResSettleTowerBattle
            { newlyUnlockedAtlasIds = new() { 3 } }).newlyUnlockedAtlasIds));
        var entry = Assert.Single(RoundTrip(new ResGetMonsterAtlas
            { status = 1, unlockedEntries = new() { new() { atlasId = 3, unlockedAtUnix = 123, hasNew = true } } }).unlockedEntries);
        Assert.Equal(123L, entry.unlockedAtUnix);
        Assert.True(entry.hasNew);
        Assert.Equal(new[] { 3, 5 }, RoundTrip(new ReqMarkMonsterAtlasViewed { atlasIds = new() { 3, 5 } }).atlasIds);
        Assert.Equal(3, RoundTrip(new ReqMarkMonsterAtlasViewed { atlasId = 3 }).atlasId);
        Assert.Equal(1, RoundTrip(new ResMarkMonsterAtlasViewed { status = 1 }).status);
    }

    private static T RoundTrip<T>(T source) where T : Message
    {
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(source, stream, out string error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(T), stream, out Message actual, out error), error);
        return Assert.IsType<T>(actual);
    }
}
