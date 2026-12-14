using Framework.Core.Serializer;
using Framework.Core.Utils;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [WireMessage]
    [MessageMeta((short)Module.ACTIVITY, (short)Cmd.eGetGachaPoolInfoReq)]
    public class ReqGetGachaPoolInfo : Message
    {
        [WireField(1)]
        public int poolId;
    }

    [WireMessage]
    [MessageMeta((short)Module.ACTIVITY, (short)Cmd.eGetGachaPoolInfoRes)]
    public class ResGetGachaPoolInfo : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public int poolId;
        [WireField(4)] public int smallPityCount;
        [WireField(5)] public int smallPityMax;
        [WireField(6)] public int bigPityCount;
        [WireField(7)] public int bigPityMax;
        [WireField(8)] public long totalDrawCount;
        [WireField(9)] public int ticketItemId;
        [WireField(10)] public long ticketQuantity;
        [WireField(11)] public int diamondItemId;
        [WireField(12)] public long diamondQuantity;
        [WireField(13)] public int diamondCostPerDraw;
        [WireField(14)] public List<int> ownedCharacterIds = new List<int>();
    }

    [WireMessage]
    [MessageMeta((short)Module.ACTIVITY, (short)Cmd.eGachaDrawReq)]
    public class ReqGachaDraw : Message
    {
        [WireField(1)] public int poolId;
        [WireField(2)] public int drawCount;
        [WireField(3)] public string operationId;
    }

    [WireMessage]
    public class GachaResultItem
    {
        [WireField(1)] public int drawIndex;
        [WireField(2)] public int characterId;
        [WireField(3)] public int rarity;
        [WireField(4)] public bool isNewCharacter;
        [WireField(5)] public int fragmentItemId;
        [WireField(6)] public int fragmentNum;
    }

    [WireMessage]
    [MessageMeta((short)Module.ACTIVITY, (short)Cmd.eGachaDrawRes)]
    public class ResGachaDraw : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public long batchId;
        [WireField(4)] public int usedTicketCount;
        [WireField(5)] public int usedDiamondCount;
        [WireField(6)] public long ticketQuantity;
        [WireField(7)] public long diamondQuantity;
        [WireField(8)] public int smallPityCount;
        [WireField(9)] public int bigPityCount;
        [WireField(10)] public long totalDrawCount;
        [WireField(11)] public List<GachaResultItem> results = new List<GachaResultItem>();
        [WireField(12)] public string operationId;
    }
}
