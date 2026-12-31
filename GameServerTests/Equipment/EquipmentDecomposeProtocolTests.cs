using Framework.Core.Serializer;
using Game.Datas.Messages;

namespace GameServerTests.Equipment;

public sealed class EquipmentDecomposeProtocolTests
{
    [Fact]
    public void GoogleCodec_AcceptsLegacySingleItemRequest()
    {
        // Existing clients send only itemId (1), operationId (2) and inventoryVersion (10).
        using var legacy = new MemoryStream(Convert.FromHexString("08D10F1203616263502A"));
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ReqDecomposeEquipment), legacy,
            out var decoded, out var error), error);
        var single = Assert.IsType<ReqDecomposeEquipment>(decoded);
        Assert.Equal((2001, "abc", 42L), (single.itemId, single.operationId, single.inventoryVersion));
        Assert.Empty(single.items);
    }

    [Fact]
    public void GoogleCodec_MatchesUnityBatchRequestAndResponse()
    {
        const string requestBody = "CAASIDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAxGgYI4dQDEAIaBgji1AMQA1Aq";
        const string responseBody = "Cj4IARogMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDEgACoGCJFOEJYBMgYI4dQDEAIyBgji1AMQAw==";
        using var stream = new MemoryStream(Convert.FromBase64String(requestBody));
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ReqDecomposeEquipment), stream, out var decoded, out var error), error);
        var batch = Assert.IsType<ReqDecomposeEquipment>(decoded);
        Assert.Equal(148, batch.GetCmd());
        Assert.Equal(0, batch.itemId);
        Assert.Equal("00000000000000000000000000000001", batch.operationId);
        Assert.Equal(42, batch.inventoryVersion);
        Assert.Equal(new[] { (60001, 2L), (60002, 3L) }, batch.items.Select(i => (i.itemId, i.quantity)));
        var response = new ResDecomposeEquipment
        {
            result = new EquipmentDecomposeResultMessage
            {
                status = 1, operationId = batch.operationId, items = batch.items,
                rewards = [new() { itemId = 10001, quantity = 150 }]
            }
        };
        Assert.Equal(149, response.GetCmd());
        Assert.Equal(responseBody, Convert.ToBase64String(SerializerHelper.PBEncoder(response)));
    }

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
