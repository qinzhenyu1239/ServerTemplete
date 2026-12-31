using System.Reflection;
using Framework.Core.Idempotency;
using Framework.Core.Serializer;
using Game.Core.GM_Chapter;
using Game.Core.GM_ElementalReaction;
using Game.Core.GM_MonsterAtlas;
using Game.Core.GM_Tower;
using Game.Datas.Messages;

namespace GameServerTests;

public sealed class BattleReactionSettlementTests
{
    [Fact]
    public void BothSettlementContractsRoundTripReactionIdsOnField15()
    {
        var stage = RoundTrip(new ReqSettleStageBattle
        {
            triggeredReactionIds = [5, 1, 5], remainingHp = 0.75f, inventoryVersion = 14,
            encounteredMonsters = [new() { monsterId = 3, wave = 2 }]
        }, nameof(ReqSettleStageBattle.triggeredReactionIds));
        Assert.Equal(new[] { 5, 1, 5 }, stage.triggeredReactionIds);
        Assert.Equal(0.75f, stage.remainingHp);
        Assert.Equal(14, stage.inventoryVersion);
        Assert.Equal(3, Assert.Single(stage.encounteredMonsters).monsterId);

        var tower = RoundTrip(new ReqSettleTowerBattle
        {
            triggeredReactionIds = [1, 8], inventoryVersion = 42,
            encounteredMonsters = [new() { monsterId = 2, wave = 6 }]
        }, nameof(ReqSettleTowerBattle.triggeredReactionIds));
        Assert.Equal(new[] { 1, 8 }, tower.triggeredReactionIds);
        Assert.Equal(42, tower.inventoryVersion);
        Assert.Equal(6, Assert.Single(tower.encounteredMonsters).wave);

        var stageReply = RoundTrip(new ResSettleStageBattle
        {
            newlyUnlockedAtlasIds = [4], newlyUnlockedReactionIds = [1, 5]
        }, nameof(ResSettleStageBattle.newlyUnlockedReactionIds));
        Assert.Equal(4, Assert.Single(stageReply.newlyUnlockedAtlasIds));
        Assert.Equal(new[] { 1, 5 }, stageReply.newlyUnlockedReactionIds);

        var towerReply = RoundTrip(new ResSettleTowerBattle
        {
            newlyUnlockedAtlasIds = [8], newlyUnlockedReactionIds = [1, 2]
        }, nameof(ResSettleTowerBattle.newlyUnlockedReactionIds));
        Assert.Equal(8, Assert.Single(towerReply.newlyUnlockedAtlasIds));
        Assert.Equal(new[] { 1, 2 }, towerReply.newlyUnlockedReactionIds);
    }

    [Theory]
    [InlineData("stage-settle")]
    [InlineData("stage-settle:hp=0.75")]
    [InlineData("tower-settle")]
    public void ReactionFingerprintPreservesOldRequestsAndIgnoresOrderAndDuplicates(string kind)
    {
        string original = MonsterAtlasSettlement.Hash(kind, 17, 2, 6, 10, [new MonsterEncounter(1, 1)]);
        string Hash(IReadOnlyList<int> ids) =>
            ElementalReactionSettlement.AddToHash(original, ElementalReactionSettlement.Normalize(ids));

        Assert.Equal(original, Hash(null));
        Assert.Equal(original, Hash([]));
        Assert.Equal(original, Hash(Enumerable.Repeat(1, ElementalReactionSettlement.MaxReportedIds + 1).ToArray()));
        Assert.NotEqual(original, Hash([1, 5]));
        Assert.Equal(Hash([1, 5]), Hash([5, 1, 5]));
        Assert.NotEqual(Hash([1, 5]), Hash([1, 8]));
    }

    [Fact]
    public void PreReactionSettlementSnapshotsReplayWithNoNewReactions()
    {
        const string legacy = """{"Status":1,"NewlyUnlockedAtlasIds":[2]}""";
        var stage = EconomicOperationPersistence.Deserialize<StageSettleResult>(legacy);
        var tower = EconomicOperationPersistence.Deserialize<TowerSettleResult>(legacy);
        Assert.Empty(stage.NewlyUnlockedReactionIds);
        Assert.Empty(tower.NewlyUnlockedReactionIds);
        Assert.Equal(2, Assert.Single(stage.NewlyUnlockedAtlasIds));
        Assert.Equal(2, Assert.Single(tower.NewlyUnlockedAtlasIds));
    }

    private static T RoundTrip<T>(T message, string fieldName) where T : Message
    {
        Assert.Equal(15, typeof(T).GetField(fieldName).GetCustomAttribute<WireFieldAttribute>().Number);
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(message, stream, out string error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(T), stream, out var decoded, out error), error);
        return Assert.IsType<T>(decoded);
    }
}
