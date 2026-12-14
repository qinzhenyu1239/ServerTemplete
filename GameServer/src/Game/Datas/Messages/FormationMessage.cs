using Framework.Core.Serializer;
using Framework.Core.Utils;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [WireMessage]
    public sealed class FormationModuleRuleMessage
    {
        [WireField(1)] public int moduleId;
        [WireField(2)] public int slotCount;
        [WireField(3)] public int minDeployCount;
        [WireField(4)] public int maxDeployCount;
    }

    [WireMessage]
    public sealed class FormationSlotMessage
    {
        [WireField(1)] public int slotIndex;
        [WireField(2)] public int characterId;
    }

    [WireMessage]
    public sealed class PlayerFormationMessage
    {
        [WireField(1)] public int moduleId;
        [WireField(2)] public int formationId;
        [WireField(3)] public long version;
        [WireField(4)] public List<FormationSlotMessage> slots = new List<FormationSlotMessage>();
    }

    [WireMessage]
    public sealed class OwnedCharacterBriefMessage
    {
        [WireField(1)] public int characterId;
        [WireField(2)] public int star;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetPlayerFormationsReq)]
    public sealed class ReqGetPlayerFormations : Message { }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetPlayerFormationsRes)]
    public sealed class ResGetPlayerFormations : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public List<FormationModuleRuleMessage> moduleRules = new List<FormationModuleRuleMessage>();
        [WireField(4)] public List<PlayerFormationMessage> formations = new List<PlayerFormationMessage>();
        [WireField(5)] public List<OwnedCharacterBriefMessage> characters = new List<OwnedCharacterBriefMessage>();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSavePlayerFormationReq)]
    public sealed class ReqSavePlayerFormation : Message
    {
        [WireField(1)] public int moduleId;
        [WireField(2)] public int formationId;
        [WireField(3)] public long expectedVersion;
        [WireField(4)] public List<FormationSlotMessage> slots = new List<FormationSlotMessage>();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSavePlayerFormationRes)]
    public sealed class ResSavePlayerFormation : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public PlayerFormationMessage formation;
    }
}
