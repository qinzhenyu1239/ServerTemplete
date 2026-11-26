using Framework.Core.Serializer;
using Game.Datas.Messages;

namespace GameServerTests.Equipment;

public sealed class EquipmentDecomposeProtocolTests
{
    [Fact]
    public void GoogleCodec_RoundTripsEquipmentDecomposeMessages()
    {
        var response = new ResDecomposeEquipment
        {
            result = new EquipmentDecomposeResultMessage
            {
                status = 1,
                operationId = "equipment-decompose-test",
                itemId = 2001,
                rewards = new List<ItemRewardMessage>
                {
                    new() { itemId = 10010, quantity = 2 }
                }
            },
            inventory = new ResGetPlayerItems
            {
                status = 1,
                items = new List<PlayerItemMessage>
                {
                    new() { itemId = 10010, quantity = 2 }
                }
            }
        };
        using var stream = new MemoryStream();

        Assert.True(GoogleProtocolCodec.TrySerialize(response, stream, out string error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(
            typeof(ResDecomposeEquipment), stream, out var decoded, out error), error);
        var actual = Assert.IsType<ResDecomposeEquipment>(decoded);
        Assert.Equal(2001, actual.result.itemId);
        Assert.Equal(2, actual.result.rewards.Single().quantity);
    }
}
