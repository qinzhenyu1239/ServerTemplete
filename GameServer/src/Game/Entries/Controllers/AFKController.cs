using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers;

[Controller]
public sealed class AFKController
{
    [RequestMapping]
    public object DoGetAFKInfo(IdSession session, ReqGetAFKInfo request, long playerId) =>
        AFKModule.Instance.GetInfo(session, request, playerId);

    [RequestMapping]
    public object DoClaimAFKReward(IdSession session, ReqClaimAFKReward request, long playerId) =>
        AFKModule.Instance.Claim(session, request, playerId);
}
