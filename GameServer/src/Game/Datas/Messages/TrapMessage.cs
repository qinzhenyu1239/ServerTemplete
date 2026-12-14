using System.Collections.Generic;
using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages;

[WireMessage]
public sealed class TrapItemMessage
{
    [WireField(1)] public int itemId;
    [WireField(2)] public long quantity;
}

[WireMessage]
public sealed class TrapStateMessage
{
    [WireField(1)] public int trapId;
    [WireField(2)] public int level;
    [WireField(3)] public int maxLevel;
    [WireField(4)] public int chapterType;
    [WireField(5)] public int stageId;
    [WireField(6)] public bool chapterMet;
    [WireField(7)] public List<TrapItemMessage> costs = new();
}

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTrapsReq)]
public sealed class ReqGetTraps : Message { }

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTrapsRes)]
public sealed class ResGetTraps : Message
{
    [WireField(1)] public int status;
    [WireField(2)] public List<TrapStateMessage> traps = new();
}

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eChangeTrapReq)]
public sealed class ReqChangeTrap : Message
{
    [WireField(1)] public int trapId;
    [WireField(2)] public int expectedLevel;
    [WireField(3)] public int operationType;
    [WireField(4)] public string operationId;
}

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eChangeTrapRes)]
public sealed class ResChangeTrap : Message
{
    [WireField(1)] public int status;
    [WireField(2)] public string operationId;
    [WireField(3)] public TrapStateMessage trap;
    [WireField(4)] public List<TrapItemMessage> items = new();
}
