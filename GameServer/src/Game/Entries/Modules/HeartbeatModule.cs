using Framework.Core.Net;
using Game.Core.GM_OnlineTime;
using Game.Datas.Messages;
using System;

namespace Game.Entries.Modules;

public sealed class HeartbeatModule
{
    public static HeartbeatModule Instance { get; } = new();

    public ResHeartbeat Handle(IdSession session, ReqHeartbeat request, long playerId) => new()
    {
        status = playerId > 0 ? (int)Respones.OK : (int)Respones.AccountIsNotLogin,
        clientUnixMilliseconds = request?.clientUnixMilliseconds ?? 0,
        serverUnixMilliseconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        onlineTaskVersion = playerId > 0 ? GM_OnlineTimeMgr.Instance.TaskVersion(session) : 0
    };
}
