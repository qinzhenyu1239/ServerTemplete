using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers
{
    [Controller]
    public sealed class TowerController
    {
        [RequestMapping]
        public object DoGetTowerProgress(IdSession session, ReqGetTowerProgress request, long playerId) =>
            TowerModule.Instance.HandlerGetProgress(session, request, playerId);

        [RequestMapping]
        public object DoStartTowerBattle(IdSession session, ReqStartTowerBattle request, long playerId) =>
            TowerModule.Instance.HandlerStart(session, request, playerId);

        [RequestMapping]
        public object DoSettleTowerBattle(IdSession session, ReqSettleTowerBattle request, long playerId) =>
            TowerModule.Instance.HandlerSettle(session, request, playerId);
    }
}
