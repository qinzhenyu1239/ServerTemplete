using Framework.Core.Serializer;
using Framework.Core.Utils;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [WireMessage]
    public sealed class GemInstanceMessage
    {
        [WireField(1)] public long instanceUid;
        [WireField(2)] public int itemId;
        [WireField(3)] public int affixId;
        [WireField(4)] public int equipType;
        [WireField(5)] public int rarity;
        [WireField(6)] public bool isOnUse;
    }

    [WireMessage]
    public sealed class GemSlotMessage
    {
        [WireField(1)] public int equipType;
        [WireField(2)] public int slotIndex;
        [WireField(3)] public long instanceUid;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetGemStateReq)]
    public sealed class ReqGetGemState : Message {
        [WireField(1)] public long gemStamp;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetGemStateRes)]
    public sealed class ResGetGemState : Message
    {
        [WireField(7)] public bool reuseGems;
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public List<GemInstanceMessage> gems = new();
        [WireField(4)] public List<GemSlotMessage> slots = new();
        [WireField(5)] public long baseVersion;
        [WireField(6)] public long version;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSynthesizeGemReq)]
    public sealed class ReqSynthesizeGem : Message
    {
        [WireField(1)] public List<long> instanceUids = new();
        [WireField(2)] public string operationId;
        [WireField(10)] public long inventoryVersion;
        [WireField(11)] public long gemVersion;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSynthesizeGemRes)]
    public sealed class ResSynthesizeGem : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public string operationId;
        [WireField(4)] public GemInstanceMessage resultGem;
        [WireField(5)] public ResGetGemState state;
        [WireField(10)] public ResGetPlayerItems inventory;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSetGemSlotReq)]
    public sealed class ReqSetGemSlot : Message
    {
        [WireField(1)] public int equipType;
        [WireField(2)] public int slotIndex;
        [WireField(3)] public long instanceUid;
        [WireField(4)] public string operationId;
        [WireField(10)] public long inventoryVersion;
        [WireField(11)] public long gemVersion;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSetGemSlotRes)]
    public sealed class ResSetGemSlot : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public string operationId;
        [WireField(4)] public ResGetGemState state;
        [WireField(10)] public ResGetPlayerItems inventory;
    }

}
