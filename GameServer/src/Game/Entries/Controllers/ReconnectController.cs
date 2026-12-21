using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers;

[Controller]
public sealed class ReconnectController
{
    [RequestMapping]
    public object Sync(IdSession session, ReqReconnectSync request, long playerId) =>
        ReconnectModule.Instance.Sync(session, request, playerId);
}
