using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers
{
    [Controller]
    public sealed class GemController
    {
        [RequestMapping]
        public object DoGetGemState(IdSession session, ReqGetGemState request, long playerId) =>
            GemModule.Instance.HandleGet(session, request, playerId);

        [RequestMapping]
        public object DoSynthesizeGem(IdSession session, ReqSynthesizeGem request, long playerId) =>
            GemModule.Instance.HandleSynthesize(session, request, playerId);

        [RequestMapping]
        public object DoSetGemSlot(IdSession session, ReqSetGemSlot request, long playerId) =>
            GemModule.Instance.HandleSetSlot(session, request, playerId);

    }
}
