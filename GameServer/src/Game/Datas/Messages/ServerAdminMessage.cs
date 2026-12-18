using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages
{
    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eAdminConfigReq)]
    public sealed class ReqAdminConfig : Message
    {
        [WireField(1)] public int serverId;
        [WireField(2)] public string payload;
        [WireField(6)] public long timestamp;
        [WireField(7)] public string nonce;
        [WireField(8)] public string signature;
    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eAdminMailReq)]
    public sealed class ReqAdminMail : Message
    {
        [WireField(1)] public int serverId;
        [WireField(2)] public string payload;
        [WireField(6)] public long timestamp;
        [WireField(7)] public string nonce;
        [WireField(8)] public string signature;
    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eGetServerStatusReq)]
    public sealed class ReqGetServerStatus : Message
    {
        [WireField(1)] public int serverId;
        [WireField(6)] public long timestamp;
        [WireField(7)] public string nonce;
        [WireField(8)] public string signature;
    }

    [WireMessage]
    [MessageMeta((short)Module.AUTH, (short)Cmd.eSetServerStatusReq)]
    public sealed class ReqSetServerStatus : Message
    {
        [WireField(1)] public int serverId;
        [WireField(2)] public int operationStatus;
        [WireField(3)] public string maintenanceNotice;
        [WireField(4)] public long maintenanceEndTime;
        // Field 5 is retired.
        [WireField(6)] public long timestamp;
        [WireField(7)] public string nonce;
        [WireField(8)] public string signature;
    }
}
