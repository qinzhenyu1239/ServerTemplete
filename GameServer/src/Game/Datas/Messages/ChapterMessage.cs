using Framework.Core.Serializer;
using Framework.Core.Utils;
using ProtoBuf;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [ProtoContract]
    public sealed class ChapterProgressMessage
    {
        [ProtoMember(1)] public int stageId;
        [ProtoMember(2)] public int highestWave;
        [ProtoMember(3)] public bool isCleared;
        [ProtoMember(4)] public long clearedAtUnix;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetChapterProgressReq)]
    public sealed class ReqGetChapterProgress : Message { }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetChapterProgressRes)]
    public sealed class ResGetChapterProgress : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public int mainStage;
        [ProtoMember(4)] public List<ChapterProgressMessage> progress = new();
        [ProtoMember(5)] public List<int> unlockedStageIds = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eStartStageBattleReq)]
    public sealed class ReqStartStageBattle : Message
    {
        [ProtoMember(1)] public string operationId;
        [ProtoMember(2)] public int stageId;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eStartStageBattleRes)]
    public sealed class ResStartStageBattle : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public string operationId;
        [ProtoMember(4)] public long battleId;
        [ProtoMember(5)] public int stageId;
        [ProtoMember(6)] public int staminaItemId;
        [ProtoMember(7)] public int staminaCost;
        [ProtoMember(8)] public long remainingStamina;
        [ProtoMember(9)] public long expiresAtUnix;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSettleStageBattleReq)]
    public sealed class ReqSettleStageBattle : Message
    {
        [ProtoMember(1)] public string operationId;
        [ProtoMember(2)] public long battleId;
        [ProtoMember(3)] public int battleResult;
        [ProtoMember(4)] public int highestWave;
        [ProtoMember(5)] public int elapsedSeconds;
        [ProtoMember(6)] public List<MonsterEncounterMessage> encounteredMonsters = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSettleStageBattleRes)]
    public sealed class ResSettleStageBattle : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public string operationId;
        [ProtoMember(4)] public long battleId;
        [ProtoMember(5)] public int battleResult;
        [ProtoMember(6)] public int highestWave;
        [ProtoMember(7)] public List<ItemRewardMessage> rewards = new();
        [ProtoMember(8)] public List<PlayerItemMessage> inventoryChanges = new();
        [ProtoMember(9)] public ChapterProgressMessage progress;
        [ProtoMember(10)] public List<int> unlockedStageIds = new();
        [ProtoMember(11)] public int mainStage;
        [ProtoMember(12)] public List<int> newlyUnlockedAtlasIds = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSweepChapterReq)]
    public sealed class ReqSweepChapter : Message
    {
        [ProtoMember(1)] public string operationId;
        [ProtoMember(2)] public int stageId;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSweepChapterRes)]
    public sealed class ResSweepChapter : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public string operationId;
        [ProtoMember(4)] public int stageId;
        [ProtoMember(5)] public int ticketItemId;
        [ProtoMember(6)] public long remainingTickets;
        [ProtoMember(7)] public List<ItemRewardMessage> rewards = new();
        [ProtoMember(8)] public List<PlayerItemMessage> inventoryChanges = new();
    }
}
