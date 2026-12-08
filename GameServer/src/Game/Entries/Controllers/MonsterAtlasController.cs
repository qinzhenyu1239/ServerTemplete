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
}
