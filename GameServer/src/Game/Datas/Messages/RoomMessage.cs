using Framework.Core.Serializer;
using Framework.Core.Utils;
using Newtonsoft.Json;

namespace Game.Datas.Messages {
    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eSitdownReq)]
    public class ReqSitdown : Message
    {
        [WireField(1)]
        public int seatId; // 玩家座位号
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eSitdownRes)]
    public class ResSitdown : Message
    {
        [WireField(1)]
        public int status; // 

        [WireField(2)]
        public int seatId; // 

    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eStandupReq)]
    public class ReqStandup : Message
    {
        [WireField(1)]
        public int reserve; // 保留
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eStandupRes)]
    public class ResStandup : Message
    {
        [WireField(1)]
        public int status; // 
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eTalkMsgReq)]
    public class ReqTalkMsg : Message
    {
        [WireField(1)]
        public int talkType; // 默认为0，普通文字聊天, 1 语音聊天

        [WireField(2)]
        public string msgBodyOrAudioUrl; // 默认为0，普通文字聊天, 1 语音聊天语音文件的url
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eTalkMsgRes)]
    public class ResTalkMsg : Message
    {
        [WireField(1)]
        public int roomInViewId; // 房间里面的谁说的，我们旁观列表;

        [WireField(2)]
        public int talkType; // 默认为0，普通文字聊天, 1 语音聊天

        [WireField(3)]
        public string msgBodyOrAudioUrl; // 默认为0，普通文字聊天, 1 语音文件的url
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.ePlayerIsReadyReq)]
    public class ReqPlayerIsReady : Message
    {
        [WireField(1)]
        public int reserve; // 保留
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.ePlayerIsReadyRes)]
    public class ResPlayerIsReady : Message
    {
        [WireField(1)]
        public int status;

        [WireField(2)]
        public int seatId;


    }

    // 服务器主动通知
    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eEnterRoomRes)]
    public class ResEnterRoom : Message
    {
        [WireField(1)]
        public int roomId; //  zid, stype; 

        // 房间的状态
        [WireField(2)]
        public int roomState;
        // end

        // 在房间旁观列表的id
        [WireField(3)]
        public int roomInViewId;
        // end
    }

    // 服务器主动通知
    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eUserArrivedSeatRes)]
    public class ResUserArrivedSeat : Message
    {
        [WireField(1)]
        public string unick; 

        [WireField(2)]
        public int usex;

        [WireField(3)]
        public int uface;

        [WireField(4)]
        public int seatId;

        [WireField(5)]
        public int playInRoomState;

        // ...
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eUserExitSeatRes)]
    public class ResUserExitSeat : Message {
        [WireField(1)]
        public int seatId;
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eRoundReadyRes)]
    public class ResRoundReady : Message
    {
        [WireField(1)]
        public int roundTime;  // 本局游戏的时长

        // ...
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eRoundStartedRes)]
    public class ResRoundStarted : Message
    {
        [WireField(1)]
        public int reserve; // 保留
        // ...
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eRoundCheckOutRes)]
    public class ResRoundCheckOut : Message
    {
        [WireField(1)]
        public int reserve; // 保留
        // ...
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eRoundClearRes)]
    public class ResRoundClear : Message
    {
        [WireField(1)]
        public int reserve; // 保留
        // ...
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.ePlayerEscapeRes)]
    public class ResPlayerEscape : Message
    {
        [WireField(1)]
        public int seatId; // 哪个座位上玩家逃跑;
        // ...
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.ePlayerOptReq)]
    public class ReqPlayerOpt : Message
    {
        [WireField(1)]
        public int optType;

        [WireField(2)]
        public int v1;

        [WireField(3)]
        public int v2;

        [WireField(4)]
        public int v3;
        // ...
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.ePlayerOptRes)]
    public class ResPlayerOpt : Message
    {
        [WireField(1)]
        public int status; // 保留


        [WireField(2)]
        public int seatId;

        [WireField(3)]
        public int optType;

        [WireField(4)]
        public int v1;

        [WireField(5)]
        public int v2;

        [WireField(6)]
        public int v3;
    }

    [WireMessage]
    public class FrameOpt {
        [WireField(1)]
        public int seatId;

        [WireField(2)]
        public int optType;

        [WireField(3)]
        public int v1;

        [WireField(4)]
        public int v2;
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eFrameSyncDataRes)]
    public class ResFrameSyncData : Message {
        [WireField(1)]
        public int frameId; // 每一帧的ID号

        [WireField(2)]
        public FrameOpt[] playersOptSet;
    }
}

