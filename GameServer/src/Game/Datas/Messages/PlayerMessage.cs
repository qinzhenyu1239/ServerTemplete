using Framework.Core.Serializer;
using Framework.Core.Utils;
using System.Collections.Generic;

namespace Game.Datas.Messages {
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eEnterLogicServerReq)]
    public class ReqEnterLogicServer : Message
    {
        [WireField(1)]
        public int typeId; // 请求是那种游戏逻辑实例


        [WireField(2)]
        public int zoneId; // 请求是哪个分区的游戏逻辑实例;

        [WireField(3)]
        public int instId; // 请求是哪个游戏逻辑服的实例Id, -1,服务端自动分配;

        [WireField(4)]
        public long openId = 0; // 玩家登录时的OpenId,如果有的化;

    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eExchangeProductReq)]
    public class ReqExchangeProduct : Message
    {
        [WireField(1)]
        public int productId; // 产品id;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.ePullingBonuesListReq)]
    public class ReqPullingBonuesList : Message
    {
        [WireField(1)]
        public int typeId; // 奖励的主类型

    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.ePullingMailMsgReq)]
    public class ReqPullingMailMsg : Message
    {
        [WireField(1)]
        public int typeId; // 拉取的任务类型，-1所有任务，默认-1;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.ePullingPackDataReq)]
    public class ReqPullingPackData : Message
    {
        [WireField(1)]
        public int typeId; // 拉取的背包数据的类型, -1标识拉取所有的背包数据;

        /*
        [WireField(1)]
        public int startIndex; // 开始的索引 

        [WireField(2)]
        public int num; // -1 表示拉取全部
        */

    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.ePullingPlayerDataReq)]
    public class ReqPullingPlayerData : Message
    {
        [WireField(1)]
        public int job;// 玩家的职业，具体的根据游戏需求来制定; -1

        // ...
        [WireField(2)]
        public long openId; // 玩家的openId;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eRecvBonuesReq)]
    public class ReqRecvBonues : Message
    {
        [WireField(1)]
        public long bonuesId;
    }


    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eRecvLoginBonuesReq)]
    public class ReqRecvLoginBonues : Message
    {
        [WireField(1)]
        public int type;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSelectPlayerReq)]
    public class ReqSelectPlayer : Message
    {
        [WireField(1)]
        public int job;// 玩家的职业，具体的根据游戏需求来制定; -1

        [WireField(2)]
        public string uname; // 玩家在游戏中的名字

        [WireField(3)]
        public int usex; // 玩家在游戏中的性别;

        [WireField(4)]
        public int charactorId; // 玩家的角色Id;

        [WireField(5)]
        public long openId; // 玩家openId,可选;
        // ... 注意:我们这里是通用模板，如果游戏设定中没有，可以自行修改改;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUpdateMailMsgReq)]
    public class ReqUpdateMailMsg : Message
    {
        [WireField(1)]
        public long mailMsgId; // 邮件ID;

        [WireField(2)]
        public int status; // 状态
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eEnterLogicServerRes)]
    public class ResEnterLogicServer : Message
    {
        [WireField(1)]
        public int status; // 返回状态码;

    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eExchangeProductRes)]
    public class ResExchangeProduct : Message
    {
        [WireField(1)]
        public int status;
    }

    [WireMessage]
    public class BonuesItem
    {
        [WireField(1)]
        public long bonuesId;

        [WireField(2)]
        public string bonuesDesic;

        [WireField(3)]
        public int status;

        [WireField(4)]
        public int typeId;

        // 其它的，你可以自己再添加，比如需要开始时间与结束时间
    }


    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.ePullingBonuesListRes)]
    public class ResPullingBonuesList : Message
    {
        [WireField(1)]
        public int status;


        [WireField(2)]
        public BonuesItem[] bonues = null;
    }

    [WireMessage]
    public class MailMsgItem
    {
        [WireField(1)]
        public int status;

        [WireField(2)]
        public string msgBody;

        [WireField(3)]
        public int sendTime;

        [WireField(4)]
        public long msgId;

        // 其它的，你可以自己再添加，比如需要开始时间与结束时间
    }


    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.ePullingMailMsgRes)]
    public class ResPullingMailMsg : Message
    {
        [WireField(1)]
        public int status;


        [WireField(2)]
        public List<MailMsgItem> mailMessages = new List<MailMsgItem>();
    }

    [WireMessage]
    public class GoodsItem
    {
        [WireField(1)]
        public int typeId;

        [WireField(2)]
        public int num;

        [WireField(3)]
        public byte[] strengData = null;

    }

    [WireMessage]
    public class DicGoodsItem
    {
        [WireField(1)]
        public int mainType;

        [WireField(2)]
        // public List<GoodsItem> Value;
        public GoodsItem[] Value;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.ePullingPackDataRes)]
    public class ResPullingPackData : Message
    {
        [WireField(1)]
        public int status;


        [WireField(2)]
        // public List<DicGoodsItem> packGoods = null;
        public DicGoodsItem[] packGoods = null;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.ePullingPlayerDataRes)]
    public class ResPullingPlayerData : Message
    {
        [WireField(1)]
        public int status = 0;


        // ... PlayerInfo后面在定义;
        [WireField(2)]
        public PlayerInfo pInfo = null;

        [WireField(3)]
        public int isReConnectGame;// 玩家的职业，具体的根据游戏需求来制定; -1

        [WireField(4)]
        public long playerId; // 网关模式需要playerId
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eRecvBonuesRes)]
    public class ResRecvBonues : Message
    {
        [WireField(1)]
        public int status;

        [WireField(2)]
        public int typeId;


        [WireField(3)]
        public int b1;

        [WireField(4)]
        public int b2;

        [WireField(5)]
        public int b3;

        [WireField(6)]
        public int b4;

        [WireField(7)]
        public int b5;

    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eRecvLoginBonuesRes)]
    public class ResRecvLoginBonues : Message
    {
        [WireField(1)]
        public int status;


        [WireField(2)]
        public int num;

    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSelectPlayerRes)]
    public class ResSelectPlayer : Message
    {
        [WireField(1)]
        public int status = 0;


        // ... PlayerInfo后面在定义;
        [WireField(2)]
        public PlayerInfo pInfo = null;

        [WireField(3)]
        public int isReConnectGame;// 玩家的职业，具体的根据游戏需求来制定; -1

        [WireField(4)]
        public long playerId;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUpdategMailMsgRes)]
    public class ResUpdateMailMsg : Message
    {
        [WireField(1)]
        public int status;
    }


}
