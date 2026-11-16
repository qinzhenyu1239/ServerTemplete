using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers
{
    /// <summary>
    /// 排行榜协议入口。排行榜请求独立于玩家资料和背包等玩家控制器接口。
    /// </summary>
    [Controller]
    public sealed class RankController
    {
        [RequestMapping]
        public object DoReqPullingRank(IdSession session, ReqPullingRank request, long playerId) =>
            RankModule.Instance.HandlerPullingRank(session, request, playerId);
    }
}
