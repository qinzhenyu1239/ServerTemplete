using Framework.Core.Serializer;
using Framework.Core.Utils;
using ProtoBuf;
using System.Collections.Generic;

namespace Game.Datas.Messages
{
    [ProtoContract]
    public sealed class TowerProgressMessage
    {
        [ProtoMember(1)] public int seasonId;
        [ProtoMember(2)] public string seasonName;
        [ProtoMember(3)] public long seasonStartAtUnix;
        [ProtoMember(4)] public long seasonEndAtUnix;
        [ProtoMember(5)] public int highestFloor;
        [ProtoMember(6)] public int nextFloor;
        [ProtoMember(7)] public int maxFloor;
        [ProtoMember(8)] public long highestFloorReachedAtUnix;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTowerProgressReq)]
    public sealed class ReqGetTowerProgress : Message { }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetTowerProgressRes)]
    public sealed class ResGetTowerProgress : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public TowerProgressMessage progress;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eStartTowerBattleReq)]
    public sealed class ReqStartTowerBattle : Message
    {
        [ProtoMember(1)] public string operationId;
        [ProtoMember(2)] public int floor;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eStartTowerBattleRes)]
    public sealed class ResStartTowerBattle : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public string operationId;
        [ProtoMember(4)] public long battleId;
        [ProtoMember(5)] public int floor;
        [ProtoMember(6)] public int seasonId;
        [ProtoMember(7)] public long expiresAtUnix;
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSettleTowerBattleReq)]
    public sealed class ReqSettleTowerBattle : Message
    {
        [ProtoMember(1)] public string operationId;
        [ProtoMember(2)] public long battleId;
        [ProtoMember(3)] public int battleResult;
        [ProtoMember(4)] public int highestWave;
        [ProtoMember(5)] public int elapsedSeconds;
        [ProtoMember(6)] public List<MonsterEncounterMessage> encounteredMonsters = new();
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eSettleTowerBattleRes)]
    public sealed class ResSettleTowerBattle : Message
    {
        [ProtoMember(1)] public int status;
        [ProtoMember(2)] public string errorMessage;
        [ProtoMember(3)] public string operationId;
        [ProtoMember(4)] public long battleId;
        [ProtoMember(5)] public int battleResult;
        [ProtoMember(6)] public int highestWave;
        [ProtoMember(7)] public List<ItemRewardMessage> rewards = new();
        [ProtoMember(8)] public List<PlayerItemMessage> inventoryChanges = new();
        [ProtoMember(9)] public TowerProgressMessage progress;
        [ProtoMember(10)] public List<int> newlyUnlockedAtlasIds = new();
    }
}
