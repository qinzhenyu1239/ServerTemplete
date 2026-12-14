using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages {
    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eStartSkillReq)]
    public class ReqStartSkill : Message
    {
        [WireField(1)]
        public int skillId; // 玩家请求放的技能Id
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eStartSkillRes)]
    public class ResStartSkill : Message
    {
        
        [WireField(1)]
        public int seatOrWorldId; // 玩家在世界中对应的Id号;

        [WireField(2)]
        public int skillId; // 玩家请求放的技能Id号;
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eStartBuffReq)]
    public class ReqStartBuff : Message
    {
        [WireField(1)]
        public int buffId; // 玩家请求放的技能Id
    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eStartBuffRes)]
    public class ResStartBuff : Message
    {

        [WireField(1)]
        public int seatOrWorldId; // 玩家在世界中对应的Id号;

        [WireField(2)]
        public int buffId; // 玩家请求放的技能Id号;


    }

    [WireMessage]
    [MessageMeta((short)Module.SCENE, (short)Cmd.eLostHpRes)]
    public class ResLostHp : Message
    {

        [WireField(1)]
        public int seatOrWorldId; // 玩家在世界中对应的Id号;

        [WireField(2)]
        public int lostHp; // 玩家掉了多少血，如果有其它，再加其它数据;


    }
}

