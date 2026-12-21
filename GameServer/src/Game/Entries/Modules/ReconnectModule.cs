using System;
using System.IO;
using System.Linq;
using Framework.Core.Net;
using Framework.Core.RateLimiting;
using Framework.Core.Serializer;
using Game.Core.GM_Gem;
using Game.Core.GM_Item;
using Game.Core.GM_Reconnect;
using Game.Datas.Messages;

namespace Game.Entries.Modules;

internal sealed class ReconnectModule
{
    internal static ReconnectModule Instance { get; } = new();
    private readonly BusinessRequestRateLimiter limiter = new();

    internal ResReconnectSync Sync(IdSession session, ReqReconnectSync request, long playerId)
    {
        var reply = new ResReconnectSync { serverEpoch = GM_ReconnectMgr.ServerEpoch };
        if (!GM_ReconnectMgr.IsCurrentPlayer(session, playerId))
        {
            reply.status = (int)Respones.AccountIsNotLogin;
            return reply;
        }
        if (!Valid(request))
        {
            reply.status = (int)Respones.InvalidParams;
            return reply;
        }
        if (!limiter.TryAcquire(session, playerId))
        {
            reply.status = (int)Respones.RequestRateLimited;
            return reply;
        }
        reply.status = (int)Respones.OK;
        if (request.serverEpoch != reply.serverEpoch) return reply;
        foreach (var entry in request.versions.OrderBy(x => x.command == (int)Cmd.eGetPlayerItemsRes ? 0 : x.command))
        {
            try
            {
                if (Matches(session, playerId, entry, request.taskStamp)) reply.matched.Add(entry.command);
            }
            catch (Exception error)
            {
                // An unavailable snapshot falls through to the normal module refresh.
                NLog.LogManager.GetCurrentClassLogger().Warn(error, $"Reconnect probe failed: {entry.command}");
            }
        }
        if (!GM_ReconnectMgr.IsCurrentPlayer(session, playerId))
            return new ResReconnectSync { status = (int)Respones.AccountIsNotLogin };
        reply.serverTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return reply;
    }

    internal static bool Valid(ReqReconnectSync request) =>
        request?.versions is { Count: > 0 and <= GM_ReconnectMgr.MaxModules } &&
        request.versions.All(x => x != null && x.version != 0) &&
        request.versions.Select(x => x.command).Distinct().Count() == request.versions.Count;

    private static bool Matches(IdSession session, long id, ReconnectVersion entry, long taskStamp)
    {
        var cmd = (Cmd)entry.command;
        if (cmd == Cmd.eGetPlayerItemsRes) return GM_ItemMgr.Instance.InventoryMatches(id, entry.version);
        if (cmd == Cmd.eGetGemStateRes) return GM_GemMgr.Instance.GemsMatch(id, entry.version);

        // Only the fixed account-wide read queries are eligible. Reuse their settlement,
        // filtering and visibility rules, including business day and season rollover.
        Message result = cmd switch
        {
            Cmd.eGetPlayerBasicInfoRes => PlayerModule.Instance.HandlerGetPlayerBasicInfo(session, new(), id),
            Cmd.eMailSummaryRes => MailModule.Instance.HandlerGetMailSummary(session, new(), id),
            Cmd.ePullingRankRes => RankModule.Instance.HandlerPullingRank(session, new() { typeId = (int)RankType.TowerSeason }, id),
            Cmd.eGetShopListRes => ShopModule.Instance.HandlerGetShopList(session, new() { compact = true }, id),
            Cmd.eGetSignInStateRes => SignInModule.Instance.HandlerGetState(session, new(), id),
            Cmd.eGetTalentStateRes => TalentModule.Instance.HandleGet(session, new(), id),
            Cmd.eGetTaskProgressRes => TaskModule.Instance.GetTaskProgress(session, new() { compact = true, sparse = true }, id),
            Cmd.eGetActivityProgressRes => TaskModule.Instance.GetActivityProgress(session, new() { compact = true, taskStamp = taskStamp }, id),
            Cmd.eGetSkillUpgradeRes => SkillUpgradeModule.Instance.GetSkills(session, new(), id),
            Cmd.eGetMonsterAtlasRes => MonsterAtlasModule.Instance.Get(session, new(), id),
            Cmd.eGetTrapsRes => TrapModule.Instance.Get(session, id, true),
            Cmd.eGetTrapLayoutRes => TrapModule.Instance.GetLayout(session, id),
            _ => null
        };
        return result != null && Version(entry.command, result) == entry.version;
    }

    internal static long Version(int command, Message result)
    {
        using var stream = new MemoryStream();
        if (!GoogleProtocolCodec.TrySerialize(result, stream, out _)) return 0;
        return ReconnectFingerprint.Compute(command, stream.GetBuffer(), 0, (int)stream.Length);
    }
}
