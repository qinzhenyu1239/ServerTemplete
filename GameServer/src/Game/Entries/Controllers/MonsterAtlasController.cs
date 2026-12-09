using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers;

[Controller]
public sealed class MonsterAtlasController
{
    [RequestMapping]
    public object DoGetMonsterAtlas(IdSession session, ReqGetMonsterAtlas request, long playerId) =>
        MonsterAtlasModule.Instance.Get(session, request, playerId);

    [RequestMapping]
    public object DoMarkMonsterAtlasViewed(IdSession session, ReqMarkMonsterAtlasViewed request, long playerId) =>
        MonsterAtlasModule.Instance.MarkViewed(session, request, playerId);
}
