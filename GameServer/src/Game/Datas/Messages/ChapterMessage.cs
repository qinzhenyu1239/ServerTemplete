using Framework.Core.Serializer;
using Framework.Core.Utils;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [WireMessage]
    public sealed class ChapterProgressMessage
    {
        [WireField(1)] public int stageId;
        [WireField(2)] public int highestWave;
        [WireField(3)] public bool isCleared;
        [WireField(4)] public long clearedAtUnix;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetChapterProgressReq)]
    public sealed class ReqGetChapterProgress : Message { }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetChapterProgressRes)]
    public sealed class ResGetChapterProgress : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public int mainStage;
        [WireField(4)] public List<ChapterProgressMessage> progress = new();
        [WireField(5)] public List<int> unlockedStageIds = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eStartStageBattleReq)]
    public sealed class ReqStartStageBattle : Message
    {
        [WireField(1)] public string operationId;
        [WireField(2)] public int stageId;
        [WireField(14)] public long inventoryVersion;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eStartStageBattleRes)]
    public sealed class ResStartStageBattle : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public string operationId;
        [WireField(4)] public long battleId;
        [WireField(5)] public int stageId;
        [WireField(6)] public int staminaItemId;
        [WireField(7)] public int staminaCost;
        [WireField(8)] public long remainingStamina;
        [WireField(9)] public long expiresAtUnix;
        [WireField(14)] public ResGetPlayerItems inventory;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSettleStageBattleReq)]
    public sealed class ReqSettleStageBattle : Message
    {
        [WireField(1)] public string operationId;
        [WireField(2)] public long battleId;
        [WireField(3)] public int battleResult;
        [WireField(4)] public int highestWave;
        [WireField(5)] public int elapsedSeconds;
        [WireField(6)] public List<MonsterEncounterMessage> encounteredMonsters = new();
        [WireField(7)] public float remainingHp;
        [WireField(14)] public long inventoryVersion;
        [WireField(15)] public List<int> triggeredReactionIds = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSettleStageBattleRes)]
    public sealed class ResSettleStageBattle : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public string operationId;
        [WireField(4)] public long battleId;
        [WireField(5)] public int battleResult;
        [WireField(6)] public int highestWave;
        [WireField(7)] public List<ItemRewardMessage> rewards = new();
        [WireField(8)] public List<PlayerItemMessage> inventoryChanges = new();
        [WireField(9)] public ChapterProgressMessage progress;
        [WireField(10)] public List<int> unlockedStageIds = new();
        [WireField(11)] public int mainStage;
        [WireField(12)] public List<int> newlyUnlockedAtlasIds = new();
        [WireField(14)] public ResGetPlayerItems inventory;
        [WireField(15)] public List<int> newlyUnlockedReactionIds = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSweepChapterReq)]
    public sealed class ReqSweepChapter : Message
    {
        [WireField(1)] public string operationId;
        [WireField(2)] public int stageId;
        [WireField(14)] public long inventoryVersion;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSweepChapterRes)]
    public sealed class ResSweepChapter : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public string operationId;
        [WireField(4)] public int stageId;
        [WireField(5)] public int ticketItemId;
        [WireField(6)] public long remainingTickets;
        [WireField(7)] public List<ItemRewardMessage> rewards = new();
        [WireField(8)] public List<PlayerItemMessage> inventoryChanges = new();
        [WireField(14)] public ResGetPlayerItems inventory;
    }
}
