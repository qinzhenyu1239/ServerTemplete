using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers;

[Controller]
public sealed class ServerNoticeController
{
    [RequestMapping]
    public object DoGetNoticeList(IdSession session, ReqNoticeList request, long playerId) =>
        ServerNoticeModule.Instance.HandlerGetNoticeList(session, request, playerId);
}
