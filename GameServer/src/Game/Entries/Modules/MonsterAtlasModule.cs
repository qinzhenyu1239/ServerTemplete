using Game.Core.GM_Config;
using System;
using System.Collections.Generic;
using System.Linq;
using Framework.Core.Net;
using Framework.Core.RateLimiting;
using Framework.Core.Utils;
using Game.Core.EntityMgr;
using Game.Core.GM_MonsterAtlas;
using Game.Datas.Excels;
using Game.Datas.Messages;

namespace Game.Entries.Modules;

public sealed class MonsterAtlasModule
{
    public static MonsterAtlasModule Instance { get; } = new();
    private readonly BusinessRequestRateLimiter markViewedLimiter = new();

    public void Init() => GM_MonsterAtlasMgr.Instance.Configure(new MonsterAtlasConfiguration(
        GM_ConfigMgr.Instance.GetAll<MonsterAtlas>(),
        GM_ConfigMgr.Instance.GetAll<EnemyStageData>(),
        GM_ConfigMgr.Instance.GetAll<Monster>()));

    public ResGetMonsterAtlas Get(IdSession session, ReqGetMonsterAtlas request, long playerId)
    {
        if (!IsCurrentSession(session, playerId))
            return new() { status = (int)Respones.AccountIsNotLogin, errorMessage = "请先登录。" };
        if (request == null) return new() { status = (int)Respones.InvalidParams, errorMessage = "请求无效。" };

        var result = GM_MonsterAtlasMgr.Instance.Get(playerId);
        return new()
        {
            status = result.Status,
            errorMessage = result.Status == (int)Respones.OK ? null : "读取怪物图鉴失败。",
            unlockedEntries = result.Entries.Select(row => new MonsterAtlasEntryMessage
                { atlasId = row.AtlasId, unlockedAtUnix = row.UnlockedAtUnix, hasNew = row.HasNew }).ToList()
        };
    }

    public ResMarkMonsterAtlasViewed MarkViewed(IdSession session, ReqMarkMonsterAtlasViewed request, long playerId)
    {
        if (!IsCurrentSession(session, playerId))
            return new() { status = (int)Respones.AccountIsNotLogin, errorMessage = "请先登录。" };
        bool batch = request?.atlasIds is { Count: > 0 };
        if (request == null || (batch
            ? request.atlasId != 0 || request.atlasIds.Count > GM_MonsterAtlasMgr.MaxViewedBatch
            : request.atlasId <= 0))
            return new() { status = (int)Respones.InvalidParams, errorMessage = "请求无效。" };

        if (!markViewedLimiter.TryAcquire(session, playerId))
            return new() { status = (int)Respones.RequestRateLimited, errorMessage = BusinessRequestRateLimiter.ErrorMessage };
        int status = batch
            ? GM_MonsterAtlasMgr.Instance.MarkViewedBatch(playerId, request.atlasIds)
            : GM_MonsterAtlasMgr.Instance.MarkViewed(playerId, request.atlasId);
        return new()
        {
            status = status,
            errorMessage = status switch
            {
                (int)Respones.OK => null,
                (int)Respones.InvalidParams => "怪物尚未解锁。",
                _ => "确认图鉴查看失败。"
            }
        };
    }

    private static bool IsCurrentSession(IdSession session, long playerId) =>
        playerId > 0 && session?.playerId == playerId &&
        ReferenceEquals(GM_EntityMgr.Instance.Get(playerId)?.uPlayer.s, session);

    internal static MonsterEncounter[] MapEncounters(IReadOnlyList<MonsterEncounterMessage> rows) =>
        rows == null || rows.Count > MonsterAtlasSettlement.MaxEncounters
            ? Array.Empty<MonsterEncounter>()
            : rows.Where(row => row != null).Select(row => new MonsterEncounter(row.monsterId, row.wave)).ToArray();
}
