using Framework.Core.Serializer;
using Framework.Core.Utils;
using ProtoBuf;

namespace Game.Datas.Messages
{
    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.ePullingRankReq)]
    public class ReqPullingRank : Message
    {
        [ProtoMember(1, IsRequired = true)]
        public int typeId;
    }

    [ProtoContract]
    public class RankItem
    {
        [ProtoMember(1, IsRequired = true)]
        public string unick;

        [ProtoMember(2, IsRequired = true)]
        public int highestFloor;

        [ProtoMember(3)]
        public int uface;

        [ProtoMember(4)]
        public long playerId;

        [ProtoMember(5)]
        public long reachedAtUnix;

        [ProtoMember(6)]
        public int rankNo;

        [ProtoIgnore] public int value { get => highestFloor; set => highestFloor = value; }
        [ProtoIgnore] public long createTime { get => reachedAtUnix; set => reachedAtUnix = value; }
    }

    [ProtoContract]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.ePullingRankRes)]
    public class ResPullingRank : Message
    {
        [ProtoMember(1, IsRequired = true)]
        public int status;

        [ProtoMember(2, IsRequired = true)]
        public int selfIndex;

        [ProtoMember(3)]
        public RankItem[] ranks = null;

        [ProtoMember(4)]
        public long totalCount;

        [ProtoMember(5)]
        public long selfRank = -1;

        [ProtoMember(6)]
        public string errorMessage;

        [ProtoMember(7)]
        public RankItem self;

        [ProtoMember(8)]
        public int seasonId;

        [ProtoMember(9)]
        public string seasonName;

        [ProtoMember(10)]
        public long seasonEndAtUnix;

        [ProtoMember(11)]
        public long seasonRemainingSeconds;
    }
}
