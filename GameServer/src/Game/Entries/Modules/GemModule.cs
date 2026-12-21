using Game.Core.GM_Config;
using Framework.Core.Idempotency;
using Framework.Core.Net;
using Framework.Core.RateLimiting;
using Framework.Core.Utils;
using Game.Core.EntityMgr;
using Game.Core.GM_Gem;
using Game.Datas.Excels;
using Game.Datas.Messages;
using System.Linq;

namespace Game.Entries.Modules
{
    public sealed class GemModule
    {
        public static readonly GemModule Instance = new();
        private readonly BusinessRequestRateLimiter synthesisLimiter = new();
        private readonly BusinessRequestRateLimiter slotLimiter = new();
        private GemModule() { }

        public void Init() => GM_GemMgr.Instance.Configure(
            GM_ConfigMgr.Instance.GetAll<Item>(),
            GM_ConfigMgr.Instance.GetAll<GemID>());

        public ResGetGemState HandleGet(IdSession session, ReqGetGemState request, long playerId)
        {
            if (!IsLoggedIn(playerId)) return StateError(Respones.AccountIsNotLogin);
            if (request == null) return StateError(Respones.InvalidParams);
            return MapState(GM_GemMgr.Instance.GetUpdate(playerId, 0), request.gemStamp);
        }

        public ResSynthesizeGem HandleSynthesize(
            IdSession session, ReqSynthesizeGem request, long playerId)
        {
            if (!CanMutate(session, playerId))
                return SynthesisError(Respones.AccountIsNotLogin, request?.operationId);
            if (request?.instanceUids == null || request.instanceUids.Count != 3 ||
                request.instanceUids.Distinct().Count() != 3 || request.instanceUids.Any(id => id <= 0) ||
                !OperationIdValidator.IsValid(request.operationId))
                return SynthesisError(Respones.InvalidParams, request?.operationId);

            if (!synthesisLimiter.TryAcquire(session, playerId))
                return new() { status = (int)Respones.RequestRateLimited, errorMessage = BusinessRequestRateLimiter.ErrorMessage, operationId = request.operationId };
            GemOperationResult result = GM_GemMgr.Instance.Synthesize(new GemSynthesisCommand
            {
                PlayerId = playerId,
                InstanceUids = request.instanceUids,
                OperationId = request.operationId
            });
            Respones status = MapStatus(result.Status);
            return new ResSynthesizeGem
            {
                status = (int)status,
                errorMessage = ErrorText(result.Status),
                operationId = result.OperationId,
                resultGem = MapGem(result.ResultGem),
                inventory = result.Status == GemStatus.Success ? ItemModule.OptionalUpdate(playerId, request.inventoryVersion) : null,
                state = result.Status == GemStatus.Success ? MapState(GM_GemMgr.Instance.GetUpdate(playerId, request.gemVersion)) : null
            };
        }

        public ResSetGemSlot HandleSetSlot(IdSession session, ReqSetGemSlot request, long playerId)
        {
            if (!CanMutate(session, playerId))
                return SlotError(Respones.AccountIsNotLogin, request?.operationId);
            if (request == null || request.equipType < 1 || request.equipType > 6 ||
                request.slotIndex < 0 || request.slotIndex > 4 || request.instanceUid < 0 ||
                !OperationIdValidator.IsValid(request.operationId))
                return SlotError(Respones.InvalidParams, request?.operationId);

            if (!slotLimiter.TryAcquire(session, playerId))
                return new() { status = (int)Respones.RequestRateLimited, errorMessage = BusinessRequestRateLimiter.ErrorMessage, operationId = request.operationId };
            GemOperationResult result = GM_GemMgr.Instance.SetSlot(new GemSlotCommand
            {
                PlayerId = playerId,
                EquipType = request.equipType,
                SlotIndex = request.slotIndex,
                InstanceUid = request.instanceUid,
                OperationId = request.operationId
            });
            return new ResSetGemSlot
            {
                status = (int)MapStatus(result.Status),
                errorMessage = ErrorText(result.Status),
                operationId = result.OperationId,
                inventory = result.Status == GemStatus.Success ? ItemModule.OptionalUpdate(playerId, request.inventoryVersion) : null,
                state = result.Status == GemStatus.Success ? MapState(GM_GemMgr.Instance.GetUpdate(playerId, request.gemVersion)) : null
            };
        }

        internal static ResGetGemState MapState(GemStateResult result, long gemStamp = 0)
        {
            if (result.Status != GemStatus.Success) return StateError(Respones.SystemErr);
            bool reuse = gemStamp != 0 && result.BaseVersion == 0 &&
                gemStamp == SnapshotStamp.Gems(result.Instances.OrderBy(g => g.InstanceUid)
                    .Select(g => (g.InstanceUid, g.ItemId, g.AffixId, g.EquipType, g.Rarity, g.IsOnUse)));
            return new ResGetGemState
            {
                status = (int)Respones.OK,
                baseVersion = result.BaseVersion, version = result.Version,
                reuseGems = reuse,
                gems = reuse ? new() : result.Instances.Select(MapGem).ToList(),
                slots = result.Slots.Select(slot => new GemSlotMessage
                {
                    equipType = slot.EquipType,
                    slotIndex = slot.SlotIndex,
                    instanceUid = slot.InstanceUid
                }).ToList()
            };
        }

        private static GemInstanceMessage MapGem(GemInstanceSnapshot gem) => gem == null ? null :
            new GemInstanceMessage
            {
                instanceUid = gem.InstanceUid,
                itemId = gem.ItemId,
                affixId = gem.AffixId,
                equipType = gem.EquipType,
                rarity = gem.Rarity,
                isOnUse = gem.IsOnUse
            };

        private static Respones MapStatus(GemStatus status) => status switch
        {
            GemStatus.Success => Respones.OK,
            GemStatus.Invalid => Respones.InvalidParams,
            GemStatus.NotOwned => Respones.GemNotOwned,
            GemStatus.InUse => Respones.GemInUse,
            GemStatus.RuleMismatch => Respones.GemRuleMismatch,
            GemStatus.MaxRarity => Respones.GemMaxRarity,
            GemStatus.DuplicateEffect => Respones.GemDuplicateEffect,
            GemStatus.Conflict => Respones.EconomicOperationConflict,
            GemStatus.ConfigError => Respones.GemConfigError,
            _ => Respones.GemOperationFailed
        };

        private static string ErrorText(GemStatus status) => status switch
        {
            GemStatus.Success => null,
            GemStatus.NotOwned => "宝石不存在或不属于当前玩家。",
            GemStatus.InUse => "宝石正在镶嵌中，不能执行该操作。",
            GemStatus.RuleMismatch => "宝石品质或部位不符合操作规则。",
            GemStatus.MaxRarity => "宝石已达到最高品质。",
            GemStatus.DuplicateEffect => "该部位已经镶嵌相同效果的宝石。",
            GemStatus.Conflict => "操作标识与之前的请求不一致。",
            GemStatus.ConfigError => "宝石配置错误。",
            GemStatus.Invalid => "宝石请求参数无效。",
            _ => "宝石操作失败，请刷新后重试。"
        };

        private static bool IsLoggedIn(long playerId) => playerId > 0 &&
            GM_AccountEntityMgr.Instance.GetPlayerById(playerId) != null;
        private static bool CanMutate(IdSession session, long playerId) => IsLoggedIn(playerId) &&
            session != null && session.playerId == playerId &&
            ReferenceEquals(GM_EntityMgr.Instance.Get(playerId)?.uPlayer.s, session);
        private static ResGetGemState StateError(Respones status) => new()
            { status = (int)status, errorMessage = "宝石状态读取失败。" };
        private static ResSynthesizeGem SynthesisError(Respones status, string operationId) => new()
            { status = (int)status, errorMessage = "宝石合成请求无效。", operationId = operationId };
        private static ResSetGemSlot SlotError(Respones status, string operationId) => new()
            { status = (int)status, errorMessage = "宝石镶嵌请求无效。", operationId = operationId };
    }
}
