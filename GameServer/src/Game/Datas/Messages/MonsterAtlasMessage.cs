using System.Collections.Generic;
using Framework.Core.Serializer;
using Framework.Core.Utils;
using ProtoBuf;

namespace Game.Datas.Messages
{
    [ProtoContract]
    public sealed class MonsterEncounterMessage
    {
        [ProtoMember(1)] public int monsterId;
        [ProtoMember(2)] public int wave;
    }

    [ProtoContract]
    public sealed class MonsterAtlasEntryMessage
    {
        [ProtoMember(1)] public int atlasId;
        [ProtoMember(2)] public long unlockedAtUnix;
        [ProtoMember(3)] public bool hasNew;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetMonsterAtlasReq)]
    public sealed class ReqGetMonsterAtlas : Message { }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetMonsterAtlasRes)]
    public sealed class ResGetMonsterAtlas : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public List<MonsterAtlasEntryMessage> unlockedEntries = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMarkMonsterAtlasViewedReq)]
    public sealed class ReqMarkMonsterAtlasViewed : Message
    {
        [ProtoMember(1)] public int atlasId;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMarkMonsterAtlasViewedRes)]
    public sealed class ResMarkMonsterAtlasViewed : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
    }
}
