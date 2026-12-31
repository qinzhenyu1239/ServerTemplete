using System.Linq;
using Framework.Core.Net;
using Game.Core.EntityMgr;
using Game.Core.GM_ElementalReaction;
using Game.Datas.Messages;

namespace Game.Entries.Modules;

public sealed class ElementalReactionModule
{
    public static ElementalReactionModule Instance { get; } = new();

    public ResGetElementalReaction Get(IdSession session, ReqGetElementalReaction request, long playerId)
    {
        if (playerId <= 0 || session?.playerId != playerId ||
            !ReferenceEquals(GM_EntityMgr.Instance.Get(playerId)?.uPlayer.s, session))
            return new() { status = (int)Respones.AccountIsNotLogin, errorMessage = "请先登录。" };
        if (request == null)
            return new() { status = (int)Respones.InvalidParams, errorMessage = "请求无效。" };

        var result = GM_ElementalReactionMgr.Instance.Get(playerId);
        return new()
        {
            status = result.Status,
            errorMessage = result.Status == (int)Respones.OK ? null : "读取元素反应图鉴失败。",
            unlockedReactionIds = result.UnlockedReactionIds.ToList()
        };
    }
}
