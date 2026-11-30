using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers
{
    [Controller]
    public sealed class SignInController
    {
        [RequestMapping]
        public object DoGetSignInState(IdSession session, ReqGetSignInState request, long playerId) =>
            SignInModule.Instance.HandlerGetState(session, request, playerId);

        [RequestMapping]
        public object DoMakeUpSignIn(IdSession session, ReqMakeUpSignIn request, long playerId) =>
            SignInModule.Instance.HandlerMakeUp(session, request, playerId);

        [RequestMapping]
        public object DoClaimTotalSignIn(IdSession session, ReqClaimTotalSignIn request, long playerId) =>
            SignInModule.Instance.HandlerClaimMilestone(session, request, playerId);
    }
}
