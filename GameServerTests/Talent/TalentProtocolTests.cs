using Framework.Core.Serializer;
using Game.Datas.Messages;

namespace GameServerTests.Talent;

public sealed class TalentProtocolTests
{
    [Fact]
    public void SaveRequest_RoundTripsZeroLevelSelectionAndRevision()
    {
        var request = new ReqSaveTalentState
        {
            operationId = Guid.NewGuid().ToString("N"), seasonId = 2, expectedRevision = 9,
            nodes = new List<TalentNodeStateMessage>
            {
                new() { treeType = 1, treeId = 2, talentId = 2001, level = 0 },
                new() { treeType = 1, treeId = 2, talentId = 2002, level = 1 }
            }
        };
        ReqSaveTalentState actual = RoundTrip(request);
        Assert.Equal(request.operationId, actual.operationId);
        Assert.Equal(9, actual.expectedRevision);
        Assert.Equal(2, actual.nodes.Count);
        Assert.Equal(0, actual.nodes[0].level);
        Assert.Equal(1, actual.nodes[1].level);
    }

    [Fact]
    public void SaveResponse_RoundTripsServerPointItemAndBalance()
    {
        var response = new ResSaveTalentState
        {
            status = 1, operationId = Guid.NewGuid().ToString("N"),
            snapshot = new TalentSnapshotMessage
            {
                seasonId = 2, revision = 10, talentPointItemId = 10098, talentPointBalance = 42,
                nodes = new List<TalentNodeStateMessage> { new() { treeType = 3, treeId = 6, talentId = 61, level = 1 } }
            }
        };
        ResSaveTalentState actual = RoundTrip(response);
        Assert.Equal(10098, actual.snapshot.talentPointItemId);
        Assert.Equal(42, actual.snapshot.talentPointBalance);
        Assert.Equal(10, actual.snapshot.revision);
        Assert.Equal(6, actual.snapshot.nodes.Single().treeId);
    }

    private static T RoundTrip<T>(T value) where T : Message
    {
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(value, stream, out string error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(T), stream, out Message decoded, out error), error);
        return Assert.IsType<T>(decoded);
    }
}
