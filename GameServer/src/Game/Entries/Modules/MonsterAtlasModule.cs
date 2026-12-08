using System;
using System.Collections.Generic;
using System.Linq;
using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Core.EntityMgr;
using Game.Core.GM_MonsterAtlas;
using Game.Datas.Excels;
using Game.Datas.Messages;

namespace Game.Entries.Modules;

public sealed class MonsterAtlasModule
{
    public static MonsterAtlasModule Instance { get; } = new();

    public void Init() => GM_MonsterAtlasMgr.Instance.Configure(new MonsterAtlasConfiguration(
        ExcelUtils.GetConfigDatas<MonsterAtlas>(nameof(MonsterAtlas)),
        ExcelUtils.GetConfigDatas<EnemyStageData>(nameof(EnemyStageData)),
        ExcelUtils.GetConfigDatas<Monster>(nameof(Monster))));

    public ResGetMonsterAtlas Get(IdSession session, ReqGetMonsterAtlas request, long playerId)
    {
        if (playerId <= 0 || session?.playerId != playerId ||
            !ReferenceEquals(GM_EntityMgr.Instance.Get(playerId)?.uPlayer.s, session))
            return new() { status = (int)Respones.AccountIsNotLogin, errorMessage = "请先登录。" };
        if (request == null) return new() { status = (int)Respones.InvalidParams, errorMessage = "请求无效。" };

        var result = GM_MonsterAtlasMgr.Instance.Get(playerId);
        return new()
        {
            status = result.Status,
            errorMessage = result.Status == (int)Respones.OK ? null : "读取怪物图鉴失败。",
            unlockedEntries = result.Entries.Select(row => new MonsterAtlasEntryMessage
                { atlasId = row.AtlasId, unlockedAtUnix = row.UnlockedAtUnix }).ToList()
        };
    }
    

    internal static MonsterEncounter[] MapEncounters(IReadOnlyList<MonsterEncounterMessage> rows) =>
        rows == null || rows.Count > MonsterAtlasSettlement.MaxEncounters
            ? Array.Empty<MonsterEncounter>()
            : rows.Where(row => row != null).Select(row => new MonsterEncounter(row.monsterId, row.wave)).ToArray();
}
