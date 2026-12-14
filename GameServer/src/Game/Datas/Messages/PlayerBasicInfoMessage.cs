using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages
{
    public enum PlayerProfileField { Avatar = 1, AvatarFrame = 2, Title = 3, Background = 4, Achievements = 5, Characters = 6, Signature = 7, Name = 8 }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetPlayerBasicInfoReq)]
    public sealed class ReqGetPlayerBasicInfo : Message { }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetPlayerBasicInfoRes)]
    public sealed class ResGetPlayerBasicInfo : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public long playerId;
        [WireField(4)] public int avatarId;
        [WireField(5)] public string name;
        [WireField(6)] public long guildId;
        [WireField(7)] public long createTime;
        [WireField(8)] public int titleId;
        [WireField(9)] public string signature;
        [WireField(10)] public int avatarFrameId;
        [WireField(11)] public int backgroundId;
        [WireField(12)] public string displayAchievementIds;
        [WireField(13)] public string displayCharacterIds;
        [WireField(14)] public int baseLevel; // 基地等级
        [WireField(15)] public int mainStage; // 主线关卡章节编号
        [WireField(16)] public int resonanceLevel; // 共鸣等级
        [WireField(17)] public int towerHighestFloor;
        [WireField(18)] public int towerSeasonId;
        [WireField(19)] public long baseExp;
        [WireField(20)] public long baseExpToNextLevel;
        [WireField(21)] public int baseMaxLevel;
        public int towerStage { get => towerHighestFloor; set => towerHighestFloor = value; }
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUpdatePlayerBasicInfoReq)]
    public sealed class ReqUpdatePlayerBasicInfo : Message
    {
        [WireField(1)] public PlayerProfileField[] updateFields;
        [WireField(2)] public int? avatarId;
        [WireField(3)] public int? avatarFrameId;
        [WireField(4)] public int? titleId;
        [WireField(5)] public int? backgroundId;
        [WireField(6)] public string displayAchievementIds;
        [WireField(7)] public string displayCharacterIds;
        [WireField(8)] public string signature;
        [WireField(9)] public string name;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eUpdatePlayerBasicInfoRes)]
    public sealed class ResUpdatePlayerBasicInfo : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public long playerId;
        [WireField(4)] public int avatarId;
        [WireField(5)] public string name;
        [WireField(6)] public long guildId;
        [WireField(7)] public long createTime;
        [WireField(8)] public int titleId;
        [WireField(9)] public string signature;
        [WireField(10)] public int avatarFrameId;
        [WireField(11)] public int backgroundId;
        [WireField(12)] public string displayAchievementIds;
        [WireField(13)] public string displayCharacterIds;
        [WireField(14)] public int baseLevel; // 基地等级
        [WireField(15)] public int mainStage; // 主线关卡章节编号
        [WireField(16)] public int resonanceLevel; // 共鸣等级
        [WireField(17)] public int towerHighestFloor;
        [WireField(18)] public int towerSeasonId;
        [WireField(19)] public long baseExp;
        [WireField(20)] public long baseExpToNextLevel;
        [WireField(21)] public int baseMaxLevel;
        public int towerStage { get => towerHighestFloor; set => towerHighestFloor = value; }
    }
}
