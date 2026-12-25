using System.Collections.Generic;
using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages
{
    [WireMessage]
    public sealed class MonsterEncounterMessage
    {
        [WireField(1)] public int monsterId;
        [WireField(2)] public int wave;
    }

    [WireMessage]
    public sealed class MonsterAtlasEntryMessage
    {
        [WireField(1)] public int atlasId;
        [WireField(2)] public long unlockedAtUnix;
        [WireField(3)] public bool hasNew;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetMonsterAtlasReq)]
    public sealed class ReqGetMonsterAtlas : Message { }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetMonsterAtlasRes)]
    public sealed class ResGetMonsterAtlas : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public List<MonsterAtlasEntryMessage> unlockedEntries = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMarkMonsterAtlasViewedReq)]
    public sealed class ReqMarkMonsterAtlasViewed : Message
    {
        [WireField(1)] public int atlasId;
        [WireField(2)] public List<int> atlasIds = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eMarkMonsterAtlasViewedRes)]
    public sealed class ResMarkMonsterAtlasViewed : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
    }
}
