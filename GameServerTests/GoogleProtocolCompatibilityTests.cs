using Framework.Core.Serializer;
using Game.Datas.Messages;

namespace GameServerTests;

public sealed class GoogleProtocolCompatibilityTests
{
    [Fact]
    public void AllGameMessagesHaveGeneratedReadersAndWriters()
    {
        var types = typeof(Message).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(Message)) && !t.IsAbstract);
        foreach (var type in types)
        {
            var source = (Message)Activator.CreateInstance(type);
            using var stream = new MemoryStream();
            Assert.True(GoogleProtocolCodec.TrySerialize(source, stream, out var error), $"{type.Name}: {error}");
            stream.Position = 0;
            Assert.True(GoogleProtocolCodec.TryDeserialize(type, stream, out var decoded, out error), $"{type.Name}: {error}");
            Assert.Equal(type, decoded.GetType());
        }
    }

    [Fact]
    public void ReadsPreviouslyEncodedTaskAndTowerPackets()
    {
        using var task = new MemoryStream(Convert.FromBase64String("EgfnjqnlrrZhIgQIARAD"));
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ReqUpdateTaskProgress), task, out var decoded, out var error), error);
        Assert.Equal(3L, Assert.IsType<ReqUpdateTaskProgress>(decoded).taskProgress[1]);

        using var tower = new MemoryStream(Convert.FromBase64String("CgfnjqnlrrZhEIG0xMMhGBEgESgRMgQIERAR"));
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ReqSettleTowerBattle), tower, out decoded, out error), error);
        var request = Assert.IsType<ReqSettleTowerBattle>(decoded);
        Assert.Equal(9000000001L, request.battleId);
        Assert.Equal(17, Assert.Single(request.encounteredMonsters).monsterId);
    }

    [Fact]
    public void TruncatedNestedMessageCannotReturnAPartialRequest()
    {
        using var stream = new MemoryStream(new byte[] { 16, 1, 50, 1, 128 });
        Assert.False(GoogleProtocolCodec.TryDeserialize(typeof(ReqSettleTowerBattle), stream, out var message, out _));
        Assert.Null(message);
    }
}
