using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers;

[Controller]
public sealed class ReturnController
{
    [RequestMapping]
    public object DoClaimReturnReward(IdSession session, ReqClaimReturnReward request, long playerId) =>
        ReturnModule.Instance.Claim(session, request, playerId);
}
