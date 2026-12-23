using Game.Core.GM_Config;
using System;
using System.Linq;
using Framework.Core.Idempotency;
using Framework.Core.Net;
using Framework.Core.RateLimiting;
using Framework.Core.Utils;
using Game.Core.EntityMgr;
using Game.Core.GM_SkillUpgrade;
using Game.Datas.Excels;
using Game.Datas.Messages;

namespace Game.Entries.Modules;

public sealed class SkillUpgradeModule
{
    public static SkillUpgradeModule Instance { get; } = new();
    private readonly BusinessRequestRateLimiter upgradeLimiter = new();

    public void Init() => GM_SkillUpgradeMgr.Instance.Configure(new SkillUpgradeConfiguration(
        GM_ConfigMgr.Instance.GetAll<SkillUpgrade>(),
        id => GM_ConfigMgr.Instance.Get<Item>(id.ToString()) != null));

    public ResGetSkillUpgrade GetSkills(IdSession session, ReqGetSkillUpgrade request, long playerId)
    {
        if (!IsCurrentSession(session, playerId)) return new() { status = (int)SkillUpgradeStatus.Unauthorized };
        if (request == null) return new() { status = (int)SkillUpgradeStatus.Invalid };
        var result = GM_SkillUpgradeMgr.Instance.GetSkills(playerId);
        return new() { status = (int)result.Status, skills = result.Skills?.Select(Map).ToList() };
    }

    public ResUpgradeSkill Upgrade(IdSession session, ReqUpgradeSkill request, long playerId)
    {
        if (!IsCurrentSession(session, playerId))
            return new() { status = (int)SkillUpgradeStatus.Unauthorized, operationId = request?.operationId };
        if (request == null || request.skillId <= 0 || request.expectedLevel <= 0 ||
            request.expectedLevel > ushort.MaxValue || !OperationIdValidator.IsValid(request.operationId))
            return new() { status = (int)SkillUpgradeStatus.Invalid, operationId = request?.operationId };

        if (!upgradeLimiter.TryAcquire(session, playerId))
            return new() { status = (int)Respones.RequestRateLimited, operationId = request.operationId };
        var result = GM_SkillUpgradeMgr.Instance.Upgrade(new SkillUpgradeCommand(
            playerId, request.skillId, request.expectedLevel, request.operationId));
        return new()
        {
            status = (int)result.Status, operationId = request.operationId,
            skill = Map(result.Skill),
            missingItemId = result.MissingItemId,
            inventory = result.Status == SkillUpgradeStatus.Success ? ItemModule.OptionalUpdate(playerId, request.inventoryVersion) : null,
            items = request.inventoryVersion > 0 ? new() : result.Items?.Select(Map).ToList()
        };
    }

    private static bool IsCurrentSession(IdSession session, long playerId) =>
        playerId > 0 && session?.playerId == playerId &&
        GM_AccountEntityMgr.Instance.GetPlayerById(playerId) != null &&
        ReferenceEquals(GM_EntityMgr.Instance.Get(playerId)?.uPlayer.s, session);

    private static SkillUpgradeStateMessage Map(SkillState state) => state == null ? null : new()
    {
        skillId = state.SkillId, level = state.Level, maxLevel = state.MaxLevel,
        requiredBaseLevel = state.RequiredBaseLevel, costs = state.Costs.Select(Map).ToList()
    };

    private static SkillUpgradeItemMessage Map(SkillCost item) =>
        new() { itemId = item.ItemId, quantity = item.Quantity };
}
