using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers
{
    [Controller]
    public sealed class ItemController
    {
        [RequestMapping]
        public object DoUseItem(IdSession session, ReqUseItem request, long playerId) =>
            ItemModule.Instance.HandlerUse(session, request, playerId);
        [RequestMapping]
        public object DoSetBaseSkin(IdSession session, ReqSetBaseSkin request, long playerId) =>
            ItemModule.Instance.HandlerSetBaseSkin(session, request, playerId);

        [RequestMapping]
        public object DoGetPlayerItems(
            IdSession session, ReqGetPlayerItems request, long playerId) =>
            ItemModule.Instance.HandlerGetAll(session, request, playerId);
    }
}
