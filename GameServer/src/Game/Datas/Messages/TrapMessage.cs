using System.Collections.Generic;
using Framework.Core.Serializer;
using Framework.Core.Utils;
using ProtoBuf;

namespace Game.Datas.Messages;

[ProtoContract]
public sealed class TrapItemMessage
{
    [ProtoMember(1)] public int itemId;
    [ProtoMember(2)] public long quantity;
}

[ProtoContract]
public sealed class TrapStateMessage
{
    [ProtoMember(1)] public int trapId;
    [ProtoMember(2)] public int level;
    [ProtoMember(3)] public int maxLevel;
    [ProtoMember(4)] public int chapterType;
    [ProtoMember(5)] public int stageId;
    [ProtoMember(6)] public bool chapterMet;
    [ProtoMember(7)] public List<TrapItemMessage> costs = new();
}

[ProtoContract]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTrapsReq)]
public sealed class ReqGetTraps : Message { }

[ProtoContract]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTrapsRes)]
public sealed class ResGetTraps : Message
{
    [ProtoMember(1)] public int status;
    [ProtoMember(2)] public List<TrapStateMessage> traps = new();
}

[ProtoContract]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eChangeTrapReq)]
public sealed class ReqChangeTrap : Message
{
    [ProtoMember(1)] public int trapId;
    [ProtoMember(2)] public int expectedLevel;
    [ProtoMember(3)] public int operationType;
    [ProtoMember(4)] public string operationId;
}

[ProtoContract]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eChangeTrapRes)]
public sealed class ResChangeTrap : Message
{
    [ProtoMember(1)] public int status;
    [ProtoMember(2)] public string operationId;
    [ProtoMember(3)] public TrapStateMessage trap;
    [ProtoMember(4)] public List<TrapItemMessage> items = new();
}
