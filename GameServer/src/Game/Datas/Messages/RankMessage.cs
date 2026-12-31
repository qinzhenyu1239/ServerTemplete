using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages
{
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.ePullingRankReq)]
    public class ReqPullingRank : Message
    {
        [WireField(1)]
        public int typeId;
    }

    [WireMessage]
    public class RankItem
    {
        [WireField(1)]
        public string unick;

        [WireField(2)]
        public int highestFloor;

        [WireField(3)]
        public int uface;

        [WireField(4)]
        public long playerId;

        [WireField(5)]
        public long reachedAtUnix;

        [WireField(6)]
        public int rankNo;

        [WireField(7)]
        public int mainStage;

        [WireField(8)]
        public int resonanceLevel;

        [WireField(9)]
        public int baseLevel;

        public int value { get => highestFloor; set => highestFloor = value; }
        public long createTime { get => reachedAtUnix; set => reachedAtUnix = value; }
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.ePullingRankRes)]
    public class ResPullingRank : Message
    {
        [WireField(1)]
        public int status;

        [WireField(2)]
        public int selfIndex;

        [WireField(3)]
        public RankItem[] ranks = null;

        [WireField(4)]
        public long totalCount;

        [WireField(5)]
        public long selfRank = -1;

        [WireField(6)]
        public string errorMessage;

        [WireField(7)]
        public RankItem self;

        [WireField(8)]
        public int seasonId;

        [WireField(9)]
        public string seasonName;

        [WireField(10)]
        public long seasonEndAtUnix;

        [WireField(11)]
        public long seasonRemainingSeconds;
    }
}
