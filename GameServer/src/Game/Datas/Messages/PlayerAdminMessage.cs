using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages;

[WireMessage]
[MessageMeta((short)Module.AUTH, (short)Cmd.eAdminGetPlayerResourcesReq)]
public sealed class ReqAdminGetPlayerResources : Message
{
    [WireField(1)] public int serverId;
    [WireField(2)] public long playerId;
    [WireField(3)] public string filters;
    [WireField(4)] public int page;
    [WireField(6)] public long timestamp;
    [WireField(7)] public string nonce;
    [WireField(8)] public string signature;
}

[WireMessage]
[MessageMeta((short)Module.AUTH, (short)Cmd.eAdminGetPlayerIncomeReq)]
public sealed class ReqAdminGetPlayerIncome : Message
{
    [WireField(1)] public int serverId;
    [WireField(2)] public long playerId;
    [WireField(3)] public string filters;
    [WireField(4)] public int page;
    [WireField(6)] public long timestamp;
    [WireField(7)] public string nonce;
    [WireField(8)] public string signature;
}

[WireMessage]
[MessageMeta((short)Module.AUTH, (short)Cmd.eAdminSearchPlayerReq)]
public sealed class ReqAdminSearchPlayer : Message
{
    [WireField(1)] public int serverId;
    [WireField(2)] public int mode;
    [WireField(3)] public string keyword;
    [WireField(4)] public int page;
    [WireField(6)] public long timestamp;
    [WireField(7)] public string nonce;
    [WireField(8)] public string signature;
}

[WireMessage]
[MessageMeta((short)Module.AUTH, (short)Cmd.eAdminGetPlayerBasicInfoReq)]
public sealed class ReqAdminGetPlayerBasicInfo : Message
{
    [WireField(1)] public int serverId;
    [WireField(2)] public long playerId;
    [WireField(6)] public long timestamp;
    [WireField(7)] public string nonce;
    [WireField(8)] public string signature;
}

[WireMessage]
[MessageMeta((short)Module.AUTH, (short)Cmd.eAdminGetPlayerSkillsReq)]
public sealed class ReqAdminGetPlayerSkills : Message
{
    [WireField(1)] public int serverId;
    [WireField(2)] public long playerId;
    [WireField(4)] public int page;
    [WireField(6)] public long timestamp;
    [WireField(7)] public string nonce;
    [WireField(8)] public string signature;
}

[WireMessage]
[MessageMeta((short)Module.AUTH, (short)Cmd.eAdminGetPlayerTrapsReq)]
public sealed class ReqAdminGetPlayerTraps : Message
{
    [WireField(1)] public int serverId;
    [WireField(2)] public long playerId;
    [WireField(4)] public int page;
    [WireField(6)] public long timestamp;
    [WireField(7)] public string nonce;
    [WireField(8)] public string signature;
}

[WireMessage]
[MessageMeta((short)Module.AUTH, (short)Cmd.eAdminGetPlayerEquipmentReq)]
public sealed class ReqAdminGetPlayerEquipment : Message
{
    [WireField(1)] public int serverId;
    [WireField(2)] public long playerId;
    [WireField(6)] public long timestamp;
    [WireField(7)] public string nonce;
    [WireField(8)] public string signature;
}

[WireMessage]
[MessageMeta((short)Module.AUTH, (short)Cmd.eAdminGetPlayerTowerReq)]
public sealed class ReqAdminGetPlayerTower : Message
{
    [WireField(1)] public int serverId;
    [WireField(2)] public long playerId;
    [WireField(4)] public int page;
    [WireField(6)] public long timestamp;
    [WireField(7)] public string nonce;
    [WireField(8)] public string signature;
}

[WireMessage]
[MessageMeta((short)Module.AUTH, (short)Cmd.eAdminGetPlayerTowerTransitionsReq)]
public sealed class ReqAdminGetPlayerTowerTransitions : Message
{
    [WireField(1)] public int serverId;
    [WireField(2)] public long playerId;
    [WireField(4)] public int page;
    [WireField(6)] public long timestamp;
    [WireField(7)] public string nonce;
    [WireField(8)] public string signature;
}

[WireMessage]
[MessageMeta((short)Module.AUTH, (short)Cmd.eAdminGetPlayerTalentsReq)]
public sealed class ReqAdminGetPlayerTalents : Message
{
    [WireField(1)] public int serverId;
    [WireField(2)] public long playerId;
    [WireField(4)] public int page;
    [WireField(6)] public long timestamp;
    [WireField(7)] public string nonce;
    [WireField(8)] public string signature;
}

[WireMessage]
[MessageMeta((short)Module.AUTH, (short)Cmd.eAdminGetPlayerAtlasReq)]
public sealed class ReqAdminGetPlayerAtlas : Message
{
    [WireField(1)] public int serverId;
    [WireField(2)] public long playerId;
    [WireField(3)] public int filter;
    [WireField(4)] public int page;
    [WireField(6)] public long timestamp;
    [WireField(7)] public string nonce;
    [WireField(8)] public string signature;
}
