using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers
{
    [Controller]
    public sealed class HeartbeatController
    {
        [RequestMapping]
        public object DoHeartbeat(IdSession session, ReqHeartbeat request, long playerId) =>
            HeartbeatModule.Instance.Handle(session, request, playerId);
    }
}
