using Framework.Core.Serializer;
using Framework.Core.Utils;
using ProtoBuf;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [ProtoContract]
    public sealed class GemInstanceMessage
    {
        [ProtoMember(1)] public long instanceUid;
        [ProtoMember(2)] public int itemId;
        [ProtoMember(3)] public int affixId;
        [ProtoMember(4)] public int equipType;
        [ProtoMember(5)] public int rarity;
        [ProtoMember(6)] public bool isOnUse;
    }

    [ProtoContract]
    public sealed class GemSlotMessage
    {
        [ProtoMember(1)] public int equipType;
        [ProtoMember(2)] public int slotIndex;
        [ProtoMember(3)] public long instanceUid;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetGemStateReq)]
    public sealed class ReqGetGemState : Message { }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetGemStateRes)]
    public sealed class ResGetGemState : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public List<GemInstanceMessage> gems = new();
        [ProtoMember(4)] public List<GemSlotMessage> slots = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSynthesizeGemReq)]
    public sealed class ReqSynthesizeGem : Message
    {
        [ProtoMember(1)] public List<long> instanceUids = new();
        [ProtoMember(2)] public string operationId;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSynthesizeGemRes)]
    public sealed class ResSynthesizeGem : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public string operationId;
        [ProtoMember(4)] public GemInstanceMessage resultGem;
        [ProtoMember(5)] public ResGetGemState state;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSetGemSlotReq)]
    public sealed class ReqSetGemSlot : Message
    {
        [ProtoMember(1)] public int equipType;
        [ProtoMember(2)] public int slotIndex;
        [ProtoMember(3)] public long instanceUid;
        [ProtoMember(4)] public string operationId;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSetGemSlotRes)]
    public sealed class ResSetGemSlot : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public string operationId;
        [ProtoMember(4)] public ResGetGemState state;
    }

}
