using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages
{
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSaveGuideProgressReq)]
    public sealed class ReqSaveGuideProgress : Message
    {
        [WireField(1)] public int lastCompletedStep;
        [WireField(2)] public string operationId;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSaveGuideProgressRes)]
    public sealed class ResSaveGuideProgress : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public string operationId;
        [WireField(4)] public int lastCompletedStep;
    }
}
