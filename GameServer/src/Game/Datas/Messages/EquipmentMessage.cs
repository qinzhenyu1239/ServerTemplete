using Framework.Core.Serializer;
using Framework.Core.Utils;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [WireMessage]
    public sealed class EquipmentSlotMessage
    {
        [WireField(1)] public int slotType;
        [WireField(2)] public int slotLevel;
        [WireField(3)] public int equippedItemId;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetEquipmentSlotsReq)]
    public sealed class ReqGetEquipmentSlots : Message { }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetEquipmentSlotsRes)]
    public sealed class ResGetEquipmentSlots : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public List<EquipmentSlotMessage> slots = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSetEquipmentReq)]
    public sealed class ReqSetEquipment : Message
    {
        [WireField(1)] public int slotType;
        [WireField(2)] public int itemId;
        [WireField(10)] public long inventoryVersion;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSetEquipmentRes)]
    public sealed class ResSetEquipment : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public List<EquipmentSlotMessage> slots = new();
        [WireField(4)] public ResGetPlayerItems inventory;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUpgradeEquipmentReq)]
    public sealed class ReqUpgradeEquipment : Message
    {
        [WireField(1)] public int slotType;
        [WireField(2)] public int targetLevel;
        [WireField(10)] public long inventoryVersion;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUpgradeEquipmentRes)]
    public sealed class ResUpgradeEquipment : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public List<EquipmentSlotMessage> slots = new();
        [WireField(4)] public ResGetPlayerItems inventory;
    }

    [WireMessage]
    public sealed class EquipmentDecomposeItemMessage
    {
        [WireField(1)] public int itemId;
        [WireField(2)] public long quantity;
    }

    [WireMessage]
    public sealed class EquipmentDecomposeResultMessage
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public string operationId;
        [WireField(4)] public int itemId;
        [WireField(5)] public List<ItemRewardMessage> rewards = new();
        [WireField(6)] public List<EquipmentDecomposeItemMessage> items = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eDecomposeEquipmentReq)]
    public sealed class ReqDecomposeEquipment : Message
    {
        // Legacy callers set itemId for one copy. A batch sets only items.
        [WireField(1)] public int itemId;
        [WireField(2)] public string operationId;
        [WireField(3)] public List<EquipmentDecomposeItemMessage> items = new();
        [WireField(10)] public long inventoryVersion;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eDecomposeEquipmentRes)]
    public sealed class ResDecomposeEquipment : Message
    {
        [WireField(1)] public EquipmentDecomposeResultMessage result;
        [WireField(2)] public ResGetPlayerItems inventory;
    }
}
