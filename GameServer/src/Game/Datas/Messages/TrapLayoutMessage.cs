using System.Collections.Generic;
using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages;

[WireMessage]
public sealed class TrapPlacementMessage
{
    [WireField(1)] public int trapId;
    [WireField(2)] public List<int> cellIds = new();
}

[WireMessage]
public sealed class TrapLayoutMessage
{
    [WireField(1)] public ulong version;
    [WireField(2)] public int openCells;
    [WireField(3)] public int powerLimit;
    [WireField(4)] public List<TrapPlacementMessage> placements = new();
    [WireField(5)] public List<int> unlockedCellIds = new();
}

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTrapLayoutReq)]
public sealed class ReqGetTrapLayout : Message { }

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTrapLayoutRes)]
public sealed class ResGetTrapLayout : Message
{
    [WireField(1)] public int status;
    [WireField(2)] public TrapLayoutMessage layout;
}

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eSaveTrapLayoutReq)]
public sealed class ReqSaveTrapLayout : Message
{
    [WireField(1)] public ulong expectedVersion;
    [WireField(2)] public List<TrapPlacementMessage> placements = new();
}

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eSaveTrapLayoutRes)]
public sealed class ResSaveTrapLayout : Message
{
    [WireField(1)] public int status;
    [WireField(2)] public TrapLayoutMessage layout;
}

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eUnlockTrapCellReq)]
public sealed class ReqUnlockTrapCell : Message
{
    [WireField(1)] public int cellId;
    [WireField(2)] public string operationId;
    [WireField(14)] public long inventoryVersion;
}

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eUnlockTrapCellRes)]
public sealed class ResUnlockTrapCell : Message
{
    [WireField(1)] public int status;
    [WireField(2)] public string operationId;
    [WireField(3)] public int cellId;
    [WireField(4)] public bool changed;
    [WireField(5)] public List<TrapItemMessage> items = new();
    [WireField(14)] public ResGetPlayerItems inventory;
}
