using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers
{
    [Controller]
    public sealed class TalentController
    {
        [RequestMapping]
        public object DoGetTalentState(IdSession session, ReqGetTalentState request, long playerId) =>
            TalentModule.Instance.HandleGet(session, request, playerId);

        [RequestMapping]
        public object DoSaveTalentState(IdSession session, ReqSaveTalentState request, long playerId) =>
            TalentModule.Instance.HandleSave(session, request, playerId);
    }
}
