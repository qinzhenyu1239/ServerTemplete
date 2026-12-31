using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers;

[Controller]
public sealed class ElementalReactionController
{
    [RequestMapping]
    public object DoGetElementalReaction(IdSession session, ReqGetElementalReaction request, long playerId) =>
        ElementalReactionModule.Instance.Get(session, request, playerId);
}
