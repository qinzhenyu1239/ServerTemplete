using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages
{
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetCharacterInfoReq)]
    public class ReqGetCharacterInfo : Message
    {
        [WireField(1)] public int characterId;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetCharacterInfoRes)]
    public class ResGetCharacterInfo : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public int characterId;
        [WireField(4)] public int star;
        [WireField(5)] public int pieceItemId;
        [WireField(6)] public long pieceQuantity;
        [WireField(7)] public int nextStar;
        [WireField(8)] public int nextPieceCount;
        [WireField(9)] public bool isMaxStar;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eCharacterStarUpReq)]
    public class ReqCharacterStarUp : Message
    {
        [WireField(1)] public int characterId;
        [WireField(2)] public int targetStar;
        [WireField(3)] public string operationId;
    }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eCharacterStarUpRes)]
    public class ResCharacterStarUp : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public int characterId;
        [WireField(4)] public int requestedStar;
        [WireField(5)] public int previousStar;
        [WireField(6)] public int currentStar;
        [WireField(7)] public bool didUpgrade;
        [WireField(8)] public int consumedPieceCount;
        [WireField(9)] public int pieceItemId;
        [WireField(10)] public long remainingPieceQuantity;
        [WireField(11)] public bool isMaxStar;
        [WireField(12)] public int nextStar;
        [WireField(13)] public int nextPieceCount;
        [WireField(14)] public string operationId;
    }
}
