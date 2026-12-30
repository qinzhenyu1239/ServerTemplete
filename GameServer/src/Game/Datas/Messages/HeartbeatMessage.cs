using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages
{
    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eHeartbeatReq)]
    public sealed class ReqHeartbeat : Message
    {
        [WireField(1)] public long clientUnixMilliseconds;
    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eHeartbeatRes)]
    public sealed class ResHeartbeat : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public long clientUnixMilliseconds;
        [WireField(3)] public long serverUnixMilliseconds;
        [WireField(4)] public long onlineTaskVersion;
    }
}
