using Framework.Core.Serializer;
using Framework.Core.Utils;
using System.Collections.Generic;

namespace Game.Datas.Messages;

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eClaimReturnRewardReq)]
public sealed class ReqClaimReturnReward : Message
{
    [WireField(1)] public string operationId;
    [WireField(2)] public long returnId;
    [WireField(14)] public long inventoryVersion;
}

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eClaimReturnRewardRes)]
public sealed class ResClaimReturnReward : Message
{
    [WireField(1)] public int status;
    [WireField(2)] public string errorMessage;
    [WireField(3)] public string operationId;
    [WireField(4)] public List<ItemRewardMessage> rewards = new();
    [WireField(5)] public long returnId;
    [WireField(6)] public List<ItemRewardMessage> overflow = new();
    [WireField(14)] public ResGetPlayerItems inventory;
}
