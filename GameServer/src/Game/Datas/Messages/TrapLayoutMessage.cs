using System.Collections.Generic;
using Framework.Core.Serializer;
using Framework.Core.Utils;
using ProtoBuf;

namespace Game.Datas.Messages;

[ProtoContract]
public sealed class TrapPlacementMessage
{
    [ProtoMember(1)] public int trapId;
    [ProtoMember(2, IsPacked = false)] public List<int> cellIds = new();
}

[ProtoContract]
public sealed class TrapLayoutMessage
{
    [ProtoMember(1)] public ulong version;
    [ProtoMember(2)] public int openCells;
    [ProtoMember(3)] public int powerLimit;
    [ProtoMember(4)] public List<TrapPlacementMessage> placements = new();
}

[ProtoContract]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTrapLayoutReq)]
public sealed class ReqGetTrapLayout : Message { }

[ProtoContract]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTrapLayoutRes)]
public sealed class ResGetTrapLayout : Message
{
    [ProtoMember(1)] public int status;
    [ProtoMember(2)] public TrapLayoutMessage layout;
}

[ProtoContract]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eSaveTrapLayoutReq)]
public sealed class ReqSaveTrapLayout : Message
{
    [ProtoMember(1)] public ulong expectedVersion;
    [ProtoMember(2)] public List<TrapPlacementMessage> placements = new();
}

[ProtoContract]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eSaveTrapLayoutRes)]
public sealed class ResSaveTrapLayout : Message
{
    [ProtoMember(1)] public int status;
    [ProtoMember(2)] public TrapLayoutMessage layout;
}
