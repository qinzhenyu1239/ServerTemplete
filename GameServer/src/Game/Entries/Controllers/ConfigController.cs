using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers;

[Controller]
public sealed class ConfigController
{
    [RequestMapping]
    public object Version(IdSession session, ReqConfigVersion request, long playerId) =>
        ConfigModule.Version(playerId, request?.version);
}
