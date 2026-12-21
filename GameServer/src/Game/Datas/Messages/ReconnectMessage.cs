using System.Collections.Generic;
using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages;

[WireMessage]
public sealed class ReconnectVersion
{
    [WireField(1)] public int command;
    [WireField(2)] public long version;
}

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eReconnectSyncReq)]
public sealed class ReqReconnectSync : Message
{
    [WireField(1)] public long serverEpoch;
    [WireField(2)] public List<ReconnectVersion> versions = new();
    [WireField(3)] public long taskStamp;
}

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eReconnectSyncRes)]
public sealed class ResReconnectSync : Message
{
    [WireField(1)] public int status;
    [WireField(2)] public long serverEpoch;
    [WireField(3)] public long serverTime;
    // Only explicit matches may be reused. Missing or failed probes must refresh.
    [WireField(4)] public List<int> matched = new();
}
