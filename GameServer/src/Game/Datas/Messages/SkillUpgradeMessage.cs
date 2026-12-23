using System.Collections.Generic;
using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages
{
    [WireMessage]
    public sealed class SkillUpgradeItemMessage
    {
        [WireField(1)] public int itemId;
        [WireField(2)] public long quantity;
    }

    [WireMessage]
    public sealed class SkillUpgradeStateMessage
    {
        [WireField(1)] public int skillId;
        [WireField(2)] public int level;
        [WireField(3)] public int maxLevel;
        [WireField(4)] public int requiredBaseLevel;
        [WireField(5)] public List<SkillUpgradeItemMessage> costs;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetSkillUpgradeReq)]
    public sealed class ReqGetSkillUpgrade : Message { }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetSkillUpgradeRes)]
    public sealed class ResGetSkillUpgrade : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public List<SkillUpgradeStateMessage> skills;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUpgradeSkillReq)]
    public sealed class ReqUpgradeSkill : Message
    {
        [WireField(1)] public int skillId;
        [WireField(2)] public int expectedLevel;
        [WireField(3)] public string operationId;
        [WireField(14)] public long inventoryVersion;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUpgradeSkillRes)]
    public sealed class ResUpgradeSkill : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string operationId;
        [WireField(3)] public SkillUpgradeStateMessage skill;
        [WireField(4)] public List<SkillUpgradeItemMessage> items;
        [WireField(5)] public int missingItemId;
        [WireField(14)] public ResGetPlayerItems inventory;
    }
}
