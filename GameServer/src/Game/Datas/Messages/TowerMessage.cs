using Framework.Core.Serializer;
using Framework.Core.Utils;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [WireMessage]
    public sealed class TowerProgressMessage
    {
        [WireField(1)] public int seasonId;
        [WireField(2)] public string seasonName;
        [WireField(3)] public long seasonStartAtUnix;
        [WireField(4)] public long seasonEndAtUnix;
        [WireField(5)] public int highestFloor;
        [WireField(6)] public int nextFloor;
        [WireField(7)] public int maxFloor;
        [WireField(8)] public long highestFloorReachedAtUnix;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTowerProgressReq)]
    public sealed class ReqGetTowerProgress : Message { }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTowerProgressRes)]
    public sealed class ResGetTowerProgress : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public TowerProgressMessage progress;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eStartTowerBattleReq)]
    public sealed class ReqStartTowerBattle : Message
    {
        [WireField(1)] public string operationId;
        [WireField(2)] public int floor;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eStartTowerBattleRes)]
    public sealed class ResStartTowerBattle : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public string operationId;
        [WireField(4)] public long battleId;
        [WireField(5)] public int floor;
        [WireField(6)] public int seasonId;
        [WireField(7)] public long expiresAtUnix;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSettleTowerBattleReq)]
    public sealed class ReqSettleTowerBattle : Message
    {
        [WireField(1)] public string operationId;
        [WireField(2)] public long battleId;
        [WireField(3)] public int battleResult;
        [WireField(4)] public int highestWave;
        [WireField(5)] public int elapsedSeconds;
        [WireField(6)] public List<MonsterEncounterMessage> encounteredMonsters = new();
        [WireField(14)] public long inventoryVersion;
        [WireField(15)] public List<int> triggeredReactionIds = new();
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSettleTowerBattleRes)]
    public sealed class ResSettleTowerBattle : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public string operationId;
        [WireField(4)] public long battleId;
        [WireField(5)] public int battleResult;
        [WireField(6)] public int highestWave;
        [WireField(7)] public List<ItemRewardMessage> rewards = new();
        [WireField(8)] public List<PlayerItemMessage> inventoryChanges = new();
        [WireField(9)] public TowerProgressMessage progress;
        [WireField(10)] public List<int> newlyUnlockedAtlasIds = new();
        [WireField(14)] public ResGetPlayerItems inventory;
        [WireField(15)] public List<int> newlyUnlockedReactionIds = new();
    }
}
