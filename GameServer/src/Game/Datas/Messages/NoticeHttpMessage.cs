using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages;

[WireMessage]
[MessageMeta((short)Module.AUTH, (short)Cmd.eNoticeHttpReq)]
public sealed class ReqNoticeHttp : Message
{
    [WireField(1)] public int serverId;
    [WireField(2)] public string payload;
    [WireField(6)] public long timestamp;
    [WireField(7)] public string nonce;
    [WireField(8)] public string signature;
}
