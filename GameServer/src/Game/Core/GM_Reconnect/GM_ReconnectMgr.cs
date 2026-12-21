using System;
using Framework.Core.Net;
using Game.Core.EntityMgr;

namespace Game.Core.GM_Reconnect;

// Each process owns independent inventory and gem revisions.
internal static class GM_ReconnectMgr
{
    internal static readonly long ServerEpoch = Random.Shared.NextInt64(1, long.MaxValue);
    internal const int MaxModules = 14;

    internal static bool IsCurrentPlayer(IdSession session, long playerId) =>
        playerId > 0 && session != null && session.accountId > 0 && session.playerId == playerId &&
        ReferenceEquals(GM_EntityMgr.Instance.Get(playerId)?.uPlayer.s, session);
}
