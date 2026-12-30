using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages;

[WireMessage]
[MessageMeta((short)Module.AUTH, (short)Cmd.eAdminGetAccountBasicInfoReq)]
public sealed class ReqAdminGetAccountBasicInfo : Message
{
    [WireField(1)] public int serverId;
    [WireField(2)] public long accountId;
    [WireField(3)] public string accountName;
    [WireField(6)] public long timestamp;
    [WireField(7)] public string nonce;
    [WireField(8)] public string signature;
}
