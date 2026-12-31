using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers;

[Controller]
public sealed class TrapController
{
    [RequestMapping]
    public object DoGetTraps(IdSession session, ReqGetTraps request, long playerId) => TrapModule.Instance.Get(session, playerId, request?.compact == true);

    [RequestMapping]
    public object DoChangeTrap(IdSession session, ReqChangeTrap request, long playerId) => TrapModule.Instance.Change(session, request, playerId);

    [RequestMapping]
    public object DoGetTrapLayout(IdSession session, ReqGetTrapLayout request, long playerId) => TrapModule.Instance.GetLayout(session, playerId);

    [RequestMapping]
    public object DoSaveTrapLayout(IdSession session, ReqSaveTrapLayout request, long playerId) => TrapModule.Instance.SaveLayout(session, request, playerId);

    [RequestMapping]
    public object DoUnlockTrapCell(IdSession session, ReqUnlockTrapCell request, long playerId) => TrapModule.Instance.UnlockCell(session, request, playerId);
}
