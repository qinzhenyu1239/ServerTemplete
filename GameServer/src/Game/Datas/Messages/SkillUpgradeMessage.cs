using System.Collections.Generic;
using Framework.Core.Serializer;
using Framework.Core.Utils;
using ProtoBuf;

namespace Game.Datas.Messages
{
    [ProtoContract]
    public sealed class SkillUpgradeItemMessage
    {
        [ProtoMember(1)] public int itemId;
        [ProtoMember(2)] public long quantity;
    }

    [ProtoContract]
    public sealed class SkillUpgradeStateMessage
    {
        [ProtoMember(1)] public int skillId;
        [ProtoMember(2)] public int level;
        [ProtoMember(3)] public int maxLevel;
        [ProtoMember(4)] public int requiredBaseLevel;
        [ProtoMember(5)] public List<SkillUpgradeItemMessage> costs;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetSkillUpgradeReq)]
    public sealed class ReqGetSkillUpgrade : Message { }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetSkillUpgradeRes)]
    public sealed class ResGetSkillUpgrade : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public List<SkillUpgradeStateMessage> skills;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUpgradeSkillReq)]
    public sealed class ReqUpgradeSkill : Message
    {
        [ProtoMember(1)] public int skillId;
        [ProtoMember(2)] public int expectedLevel;
        [ProtoMember(3)] public string operationId;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUpgradeSkillRes)]
    public sealed class ResUpgradeSkill : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string operationId;
        [ProtoMember(3)] public SkillUpgradeStateMessage skill;
        [ProtoMember(4)] public List<SkillUpgradeItemMessage> items;
    }
}
