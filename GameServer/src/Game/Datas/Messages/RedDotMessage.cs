using Framework.Core.Serializer;
using Framework.Core.Utils;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [WireMessage]
    public sealed class RedDotStateMessage
    {
        [WireField(1)] public int nodeId;
        [WireField(2)] public bool isActive;
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eRedDotInitReq)]
    public sealed class ReqRedDotInit : Message { }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eRedDotInitRes)]
    public sealed class ResRedDotInit : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string configVersion;
        [WireField(3)] public long stateVersion;
        [WireField(5)] public List<RedDotStateMessage> states = new();
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eRedDotViewReq)]
    public sealed class ReqRedDotView : Message
    {
        [WireField(1)] public int nodeId;
        [WireField(2)] public long tipVersion;
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eRedDotViewRes)]
    public sealed class ResRedDotView : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string configVersion;
        [WireField(3)] public long stateVersion;
        [WireField(4)] public List<RedDotStateMessage> states = new();
    }
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eRedDotChanged)]
    public sealed class ResRedDotChanged : Message
    {
        [WireField(1)] public string configVersion;
        [WireField(2)] public long stateVersion;
        [WireField(3)] public List<RedDotStateMessage> states = new();
    }
}
