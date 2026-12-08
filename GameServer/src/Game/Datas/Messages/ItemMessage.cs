using Framework.Core.Serializer;
using Framework.Core.Utils;
using ProtoBuf;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [ProtoContract]
    public sealed class ItemRewardMessage
    {
        [ProtoMember(1)] public int itemId;
        [ProtoMember(2)] public long quantity;
    }
    [ProtoContract]
    public sealed class ItemUseResultMessage
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public string operationId;
        [ProtoMember(4)] public int itemId;
        [ProtoMember(5)] public List<ItemRewardMessage> rewards = new List<ItemRewardMessage>();
    }
    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUseItemReq)]
    public sealed class ReqUseItem : Message
    {
        [ProtoMember(1)] public int itemId;
        [ProtoMember(2)] public string operationId;
    }
    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUseItemRes)]
    public sealed class ResUseItem : Message
    {
        [ProtoMember(1)] public ItemUseResultMessage result;
        [ProtoMember(2)] public ResGetPlayerItems inventory;
    }
    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSetBaseSkinReq)]
    public sealed class ReqSetBaseSkin : Message
    {
        [ProtoMember(1)] public int skinId;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSetBaseSkinRes)]
    public sealed class ResSetBaseSkin : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public ResGetPlayerItems inventory;
    }

    [ProtoContract]
    public sealed class PlayerItemMessage
    {
        [ProtoMember(1)] public int itemId;
        [ProtoMember(2)] public long quantity;
        [ProtoMember(3)] public bool isOnUse;
        [ProtoMember(4)] public long instanceUid;
        [ProtoMember(5)] public int affixId;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetPlayerItemsReq)]
    public sealed class ReqGetPlayerItems : Message { }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetPlayerItemsRes)]
    public sealed class ResGetPlayerItems : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public List<PlayerItemMessage> items = new List<PlayerItemMessage>();
    }
}
