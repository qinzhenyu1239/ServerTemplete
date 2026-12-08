using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers
{
    [Controller]
    public sealed class GuideProgressController
    {
        [RequestMapping]
        public object Save(IdSession session, ReqSaveGuideProgress request, long playerId) =>
            GuideProgressModule.Instance.Save(session, request, playerId);
    }
}
