using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers;

[Controller]
public sealed class SkillUpgradeController
{
    [RequestMapping]
    public object DoGetSkillUpgrade(IdSession session, ReqGetSkillUpgrade request, long playerId) =>
        SkillUpgradeModule.Instance.GetSkills(session, request, playerId);

    [RequestMapping]
    public object DoUpgradeSkill(IdSession session, ReqUpgradeSkill request, long playerId) =>
        SkillUpgradeModule.Instance.Upgrade(session, request, playerId);
}
