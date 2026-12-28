using Framework.Core.Serializer;
using Framework.Core.Utils;
using System.Collections.Generic;

namespace Game.Datas.Messages;

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eGetAFKInfoReq)]
public sealed class ReqGetAFKInfo : Message { }

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eGetAFKInfoRes)]
public sealed class ResGetAFKInfo : Message
{
    [WireField(1)] public int status;
    [WireField(2)] public string errorMessage;
    [WireField(3)] public int stageId;
    [WireField(4)] public long serverTimeUnix;
    [WireField(5)] public int elapsedSeconds;
    [WireField(6)] public int maxSeconds;
    [WireField(7)] public int intervalSeconds;
    [WireField(8)] public int nextRewardSeconds;
    [WireField(9)] public List<ItemRewardMessage> hourlyRewards = new();
    [WireField(10)] public List<ItemRewardMessage> rewards = new();
    [WireField(11)] public bool canClaim;
    [WireField(12)] public long cycleId;
}

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eClaimAFKRewardReq)]
public sealed class ReqClaimAFKReward : Message
{
    [WireField(1)] public string operationId;
    [WireField(2)] public long cycleId;
    [WireField(14)] public long inventoryVersion;
}

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eClaimAFKRewardRes)]
public sealed class ResClaimAFKReward : Message
{
    [WireField(1)] public int status;
    [WireField(2)] public string errorMessage;
    [WireField(3)] public string operationId;
    [WireField(4)] public List<ItemRewardMessage> rewards = new();
    [WireField(5)] public ResGetAFKInfo info;
    [WireField(14)] public ResGetPlayerItems inventory;
}
