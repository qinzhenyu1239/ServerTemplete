using Framework.Core.Serializer;
using Framework.Core.Utils;
using ProtoBuf;

namespace Game.Datas.Messages
{
    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSaveGuideProgressReq)]
    public sealed class ReqSaveGuideProgress : Message
    {
        [ProtoMember(1)] public int lastCompletedStep;
        [ProtoMember(2)] public string operationId;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSaveGuideProgressRes)]
    public sealed class ResSaveGuideProgress : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public string operationId;
        [ProtoMember(4)] public int lastCompletedStep;
    }
}
