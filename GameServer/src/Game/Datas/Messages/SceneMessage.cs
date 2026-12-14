using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages {
    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eExitLogicServerReq)]
    public class ReqExitLogicServer : Message
    {
        [WireField(1)]
        public int quitReason; // 离开游戏的原因
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eExitLogicServerRes)]
    public class ResExitLogicServer : Message
    {
        [WireField(1)]
        public int status; // 返回玩家的状态
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eReconnRoomRes)]
    public class ResReconnRoom : Message
    {
        [WireField(1)]
        public ResEnterRoom room;

        [WireField(2)]
        public ResSitdown selfSitdown;

        // 房间中的每个正在游戏玩家中基本信息;
        [WireField(3)]
        public ResUserArrivedSeat[] seats;


    }

}
