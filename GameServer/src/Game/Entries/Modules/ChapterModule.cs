using Framework.Core.Idempotency;
using Framework.Core.Net;
using Framework.Core.RateLimiting;
using Framework.Core.Utils;
using Game.Core.EntityMgr;
using Game.Core.GM_Chapter;
using Game.Core.GM_Item;
using Game.Datas.Excels;
using Game.Datas.Messages;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Entries.Modules
{
    public sealed class ChapterModule
    {
        public static readonly ChapterModule Instance = new();
        private readonly TokenBucketRateLimiter<long> playerStartLimiter =
            new(12, 3, TimeSpan.FromMinutes(10));
        private readonly TokenBucketRateLimiter<long> playerSettleLimiter =
            new(30, 6, TimeSpan.FromMinutes(10));
        private readonly TokenBucketRateLimiter<string> ipLimiter =
            new(100, 20, TimeSpan.FromMinutes(10), StringComparer.Ordinal);

        private ChapterModule() { }

        public void Init()
        {
            ChapterConfiguration configuration = ChapterConfiguration.Build(
                ExcelUtils.GetConfigDatas<ChapterOverall>(nameof(ChapterOverall)),
                ExcelUtils.GetConfigDatas<Stagedrop>(nameof(Stagedrop)),
                GM_ItemMgr.Instance.HasConfiguredDrop);
            GM_ChapterMgr.Instance.Configure(configuration);
        }

        public ResGetChapterProgress HandlerGetProgress(
            IdSession session, ReqGetChapterProgress request, long playerId)
        {
            if (!CanUseSession(session, playerId) || request == null)
                return new ResGetChapterProgress
                {
                    status = (int)Respones.AccountIsNotLogin,
                    errorMessage = "玩家尚未登录。"
                };
            ChapterSnapshotResult result = GM_ChapterMgr.Instance.GetSnapshot(playerId);
            return new ResGetChapterProgress
            {
                status = result.Status,
                errorMessage = ErrorMessage(result.Status),
                mainStage = result.MainStage,
                progress = result.Progress.Select(MapProgress).ToList(),
                unlockedStageIds = result.UnlockedStageIds.ToList()
            };
        }

        public ResStartStageBattle HandlerStart(
            IdSession session, ReqStartStageBattle request, long playerId)
        {
            if (!CanUseSession(session, playerId))
                return StartError(Respones.AccountIsNotLogin, request?.operationId);
            if (request == null || request.stageId <= 0 || !OperationIdValidator.IsValid(request.operationId))
                return StartError(Respones.InvalidParams, request?.operationId);
            if (RateLimited(session, playerId, playerStartLimiter))
                return StartError(Respones.RequestRateLimited, request.operationId);

            StageStartResult result = GM_ChapterMgr.Instance.Start(
                playerId, request.stageId, request.operationId);
            return new ResStartStageBattle
            {
                status = result.Status,
                errorMessage = ErrorMessage(result.Status),
                operationId = result.OperationId,
                battleId = result.BattleId,
                stageId = result.StageId,
                staminaItemId = result.StaminaItemId,
                staminaCost = result.StaminaCost,
                remainingStamina = result.RemainingStamina,
                expiresAtUnix = ToUnix(result.ExpiresAt)
            };
        }

        public ResSettleStageBattle HandlerSettle(
            IdSession session, ReqSettleStageBattle request, long playerId)
        {
            if (!CanUseSession(session, playerId))
                return SettleError(Respones.AccountIsNotLogin, request?.operationId, request?.battleId ?? 0);
            if (request == null || request.battleId <= 0 ||
                !OperationIdValidator.IsValid(request.operationId))
                return SettleError(Respones.InvalidParams, request?.operationId, request?.battleId ?? 0);
            if (RateLimited(session, playerId, playerSettleLimiter))
                return SettleError(Respones.RequestRateLimited, request.operationId, request.battleId);

            StageSettleResult result = GM_ChapterMgr.Instance.Settle(
                playerId, request.battleId, request.battleResult,
                request.highestWave, request.elapsedSeconds, request.operationId);
            return new ResSettleStageBattle
            {
                status = result.Status,
                errorMessage = ErrorMessage(result.Status),
                operationId = result.OperationId,
                battleId = result.BattleId,
                battleResult = result.BattleResult,
                highestWave = result.HighestWave,
                rewards = result.Rewards.Select(pair => new ItemRewardMessage
                    { itemId = pair.Key, quantity = pair.Value }).ToList(),
                inventoryChanges = result.InventoryChanges.Select(pair => new PlayerItemMessage
                    { itemId = pair.Key, quantity = pair.Value }).ToList(),
                progress = result.Progress == null ? null : MapProgress(result.Progress),
                unlockedStageIds = result.UnlockedStageIds.ToList(),
                mainStage = result.MainStage
            };
        }

        private bool RateLimited(IdSession session, long playerId,
            TokenBucketRateLimiter<long> playerLimiter)
        {
            string ip = RequestRateLimiter.GetIp(session?.client);
            return !playerLimiter.TryAcquire(playerId) ||
                !string.IsNullOrWhiteSpace(ip) && !ipLimiter.TryAcquire(ip);
        }

        private static ChapterProgressMessage MapProgress(ChapterProgressSnapshot value) => new()
        {
            stageId = value.StageId,
            highestWave = value.HighestWave,
            isCleared = value.ClearedAt != null,
            clearedAtUnix = value.ClearedAt == null ? 0 : ToUnix(value.ClearedAt.Value)
        };

        private static long ToUnix(DateTime value) => value == default ? 0 :
            new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)).ToUnixTimeSeconds();

        private static ResStartStageBattle StartError(Respones status, string operationId) => new()
        {
            status = (int)status, errorMessage = ErrorMessage((int)status), operationId = operationId
        };

        private static ResSettleStageBattle SettleError(
            Respones status, string operationId, long battleId) => new()
        {
            status = (int)status, errorMessage = ErrorMessage((int)status),
            operationId = operationId, battleId = battleId
        };

        private static string ErrorMessage(int status) => (Respones)status switch
        {
            Respones.OK => null,
            Respones.InvalidParams => "请求参数无效。",
            Respones.AccountIsNotLogin => "玩家尚未登录。",
            Respones.StageNotFound => "关卡不存在或奖励配置尚未开放。",
            Respones.StageLocked => "关卡尚未解锁。",
            Respones.StageStaminaNotEnough => "体力不足。",
            Respones.StageBattleNotFound => "战斗记录不存在。",
            Respones.StageBattleExpired => "战斗已过期，不能结算。",
            Respones.StageSettlementInvalid => "结算数据未通过基础校验。",
            Respones.StageConfigError => "章节奖励配置错误。",
            Respones.EconomicOperationConflict => "操作标识与之前的请求不一致。",
            Respones.RequestRateLimited => "操作过于频繁，请稍后重试。",
            _ => "章节操作失败，请刷新后核对结果。"
        };

        private static bool CanUseSession(IdSession session, long playerId) =>
            playerId > 0 && session != null && session.playerId == playerId &&
            GM_AccountEntityMgr.Instance.GetPlayerById(playerId) != null &&
            ReferenceEquals(GM_EntityMgr.Instance.Get(playerId)?.uPlayer.s, session);
    }
}
