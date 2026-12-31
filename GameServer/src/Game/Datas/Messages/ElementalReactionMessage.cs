using System.Collections.Generic;
using Framework.Core.Serializer;
using Framework.Core.Utils;

namespace Game.Datas.Messages
{
    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetElementalReactionReq)]
    public sealed class ReqGetElementalReaction : Message { }

    [WireMessage]
    [MessageMeta((short)Module.PLAYER, (short)Cmd.eGetElementalReactionRes)]
    public sealed class ResGetElementalReaction : Message
    {
        [WireField(1)] public int status;
        [WireField(2)] public string errorMessage;
        [WireField(3)] public List<int> unlockedReactionIds = new();
    }
}
