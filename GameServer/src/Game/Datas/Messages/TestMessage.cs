using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages
{
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eTestUpdateGoodsReq)]
    public class ReqTestUpdateGooods : Message
    {
        [WireField(1)]
        public int typeId; // 拉取的任务类型，-1所有任务，默认-1;

        [WireField(2)]
        public int num; // 物品数目, > 0 增加， < 0是减少;

    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eTestLogicCmdEchoReq)]
    public class ReqTestLogicCmdEcho : Message
    {
        [WireField(1)]
        public string content;
    }


    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eTestUpdateGoddsRes)]
    public class ResTestUpdateGoods : Message
    {
        [WireField(1)]
        public int status;
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eTestLogicCmdEchoRes)]
    public class ResTestLogicCmdEcho : Message
    {
        [WireField(1)]
        public string content;
    }
}
