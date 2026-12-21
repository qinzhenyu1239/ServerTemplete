using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages;

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eConfigVersionReq)]
public sealed class ReqConfigVersion : Message
{
    [WireField(1)] public string version;
}

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eConfigVersionRes)]
public sealed class ResConfigVersion : Message
{
    [WireField(2)] public bool matched;
    [WireField(3)] public long serverEpoch;
    [WireField(1)] public string version;
}

[WireMessage]
[MessageMeta((short)Module.PLAYER, (short)Cmd.eConfigChanged)]
public sealed class ResConfigChanged : Message
{
    [WireField(1)] public string version;
}
