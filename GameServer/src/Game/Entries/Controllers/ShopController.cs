using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers
{
    [Controller]
    public sealed class ShopController
    {
        [RequestMapping]
        public object DoGetShopList(IdSession session, ReqGetShopList request, long playerId) =>
            ShopModule.Instance.HandlerGetShopList(session, request, playerId);

        [RequestMapping]
        public object DoPurchaseShopProduct(IdSession session, ReqPurchaseShopProduct request, long playerId) =>
            ShopModule.Instance.HandlerPurchase(session, request, playerId);
    }
}
