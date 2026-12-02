using Framework.Core.Serializer;
using Framework.Core.Utils;
using ProtoBuf;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [ProtoContract]
    public sealed class TalentNodeStateMessage
    {
        [ProtoMember(1)] public int treeType;
        [ProtoMember(2)] public int treeId;
        [ProtoMember(3)] public int talentId;
        [ProtoMember(4)] public int level;
    }

    [ProtoContract]
    public sealed class TalentSnapshotMessage
    {
        [ProtoMember(1)] public int seasonId;
        [ProtoMember(2)] public long revision;
        [ProtoMember(3)] public int talentPointItemId;
        [ProtoMember(4)] public long talentPointBalance;
        [ProtoMember(5)] public List<TalentNodeStateMessage> nodes = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTalentStateReq)]
    public sealed class ReqGetTalentState : Message { }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTalentStateRes)]
    public sealed class ResGetTalentState : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public TalentSnapshotMessage snapshot;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSaveTalentStateReq)]
    public sealed class ReqSaveTalentState : Message
    {
        [ProtoMember(1)] public string operationId;
        [ProtoMember(2)] public int seasonId;
        [ProtoMember(3)] public long expectedRevision;
        [ProtoMember(4)] public List<TalentNodeStateMessage> nodes = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSaveTalentStateRes)]
    public sealed class ResSaveTalentState : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public string operationId;
        [ProtoMember(4)] public TalentSnapshotMessage snapshot;
    }
}
