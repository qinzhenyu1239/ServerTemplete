using Framework.Core.Serializer;
using Framework.Core.Utils;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [WireMessage]
    public sealed class TalentNodeStateMessage
    {
        [WireField(1)] public int treeType;
        [WireField(2)] public int treeId;
        [WireField(3)] public int talentId;
        [WireField(4)] public int level;
    }

    [WireMessage]
    public sealed class TalentSnapshotMessage
    {
        [WireField(1)] public int seasonId;
        [WireField(2)] public long revision;
        [WireField(3)] public int talentPointItemId;
        [WireField(4)] public long talentPointBalance;
        [WireField(5)] public List<TalentNodeStateMessage> nodes = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTalentStateReq)]
    public sealed class ReqGetTalentState : Message { }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTalentStateRes)]
    public sealed class ResGetTalentState : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public TalentSnapshotMessage snapshot;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSaveTalentStateReq)]
    public sealed class ReqSaveTalentState : Message
    {
        [WireField(1)] public string operationId;
        [WireField(2)] public int seasonId;
        [WireField(3)] public long expectedRevision;
        [WireField(4)] public List<TalentNodeStateMessage> nodes = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSaveTalentStateRes)]
    public sealed class ResSaveTalentState : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public string operationId;
        [WireField(4)] public TalentSnapshotMessage snapshot;
    }
}
