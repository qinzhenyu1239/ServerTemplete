using Framework.Core.Serializer;
using Framework.Core.Utils;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [WireMessage]
    public sealed class ItemRewardMessage
    {
        [WireField(1)] public int itemId;
        [WireField(2)] public long quantity;
    }
    [WireMessage]
    public sealed class ItemUseResultMessage
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public string operationId;
        [WireField(4)] public int itemId;
        [WireField(5)] public List<ItemRewardMessage> rewards = new List<ItemRewardMessage>();
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUseItemReq)]
    public sealed class ReqUseItem : Message
    {
        [WireField(1)] public int itemId;
        [WireField(2)] public string operationId;
        [WireField(10)] public long inventoryVersion;
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUseItemRes)]
    public sealed class ResUseItem : Message
    {
        [WireField(1)] public ItemUseResultMessage result;
        [WireField(2)] public ResGetPlayerItems inventory;
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSetBaseSkinReq)]
    public sealed class ReqSetBaseSkin : Message
    {
        [WireField(1)] public int skinId;
        [WireField(10)] public long inventoryVersion;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSetBaseSkinRes)]
    public sealed class ResSetBaseSkin : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public ResGetPlayerItems inventory;
    }

    [WireMessage]
    public sealed class PlayerItemMessage
    {
        [WireField(1)] public int itemId;
        [WireField(2)] public long quantity;
        [WireField(3)] public bool isOnUse;
        [WireField(4)] public long instanceUid;
        [WireField(5)] public int affixId;
        [WireField(6)] public long? nextRecoveryTime;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetPlayerItemsReq)]
    public sealed class ReqGetPlayerItems : Message {
        [WireField(10)] public long inventoryVersion;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetPlayerItemsRes)]
    public sealed class ResGetPlayerItems : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public List<PlayerItemMessage> items = new List<PlayerItemMessage>();
        [WireField(4)] public long baseVersion;
        [WireField(5)] public long version;
        [WireField(6)] public long serverTime;
        [WireField(7)] public long nextResetTime;
        // 8-11 were used by the single-item recovery protocol. Do not reuse.
    }
}
