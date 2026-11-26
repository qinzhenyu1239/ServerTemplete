using Framework.Core.Serializer;
using Framework.Core.Utils;
using ProtoBuf;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [ProtoContract]
    public sealed class EquipmentSlotMessage
    {
        [ProtoMember(1)] public int slotType;
        [ProtoMember(2)] public int slotLevel;
        [ProtoMember(3)] public int equippedItemId;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetEquipmentSlotsReq)]
    public sealed class ReqGetEquipmentSlots : Message { }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetEquipmentSlotsRes)]
    public sealed class ResGetEquipmentSlots : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public List<EquipmentSlotMessage> slots = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSetEquipmentReq)]
    public sealed class ReqSetEquipment : Message
    {
        [ProtoMember(1)] public int slotType;
        [ProtoMember(2)] public int itemId;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSetEquipmentRes)]
    public sealed class ResSetEquipment : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public List<EquipmentSlotMessage> slots = new();
        [ProtoMember(4)] public ResGetPlayerItems inventory;
    }

    [ProtoContract]
    public sealed class EquipmentDecomposeResultMessage
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public string operationId;
        [ProtoMember(4)] public int itemId;
        [ProtoMember(5)] public List<ItemRewardMessage> rewards = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eDecomposeEquipmentReq)]
    public sealed class ReqDecomposeEquipment : Message
    {
        [ProtoMember(1)] public int itemId;
        [ProtoMember(2)] public string operationId;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eDecomposeEquipmentRes)]
    public sealed class ResDecomposeEquipment : Message
    {
        [ProtoMember(1)] public EquipmentDecomposeResultMessage result;
        [ProtoMember(2)] public ResGetPlayerItems inventory;
    }
}
