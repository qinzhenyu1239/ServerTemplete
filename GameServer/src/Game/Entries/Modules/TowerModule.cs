using Framework.Core.Idempotency;
using Framework.Core.Net;
using Framework.Core.RateLimiting;
using Framework.Core.Utils;
using Game;
using Game.Core.EntityMgr;
using Game.Core.GM_Item;
using Game.Core.GM_Tower;
using Game.Datas.Excels;
using Game.Datas.Messages;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Entries.Modules
{
    public sealed class TowerModule
    {
        public static TowerModule Instance { get; } = new();
        private readonly TokenBucketRateLimiter<long> startLimiter = new(12, 3, TimeSpan.FromMinutes(10));
        private readonly TokenBucketRateLimiter<long> settleLimiter = new(30, 6, TimeSpan.FromMinutes(10));
        private readonly TokenBucketRateLimiter<string> ipLimiter =
            new(100, 20, TimeSpan.FromMinutes(10), StringComparer.Ordinal);

        private TowerModule() { }

        public void Init()
        {
            TowerConfiguration configuration = TowerConfiguration.Build(
                ExcelUtils.GetConfigDatas<TowerSeason>(nameof(TowerSeason)),
                ExcelUtils.GetConfigDatas<ChapterOverall>(nameof(ChapterOverall)),
                ExcelUtils.GetConfigDatas<Stagedrop>(nameof(Stagedrop)),
                GM_ItemMgr.Instance.HasConfiguredDrop,
                GM_ItemMgr.Instance.GetConfiguredDropItemIds,
                ExcelUtils.GetConfigDatas<RankReward>(nameof(RankReward)),
                itemId => ExcelUtils.GetConfigData<Item>(itemId.ToString()) != null,
                ExcelUtils.GetConfigDatas<Item>(nameof(Item)));
            GM_TowerMgr.Instance.Configure(configuration);
        }

        public ResGetTowerProgress HandlerGetProgress(
            IdSession session, ReqGetTowerProgress request, long playerId)
        {
            if (!CanUseSession(session, playerId) || request == null)
                return ProgressError(Respones.AccountIsNotLogin);
            TowerSnapshotResult result = GM_TowerMgr.Instance.GetSnapshot(playerId);
            return new ResGetTowerProgress
            {
                status = result.Status,
                errorMessage = ErrorMessage(result.Status),
                progress = MapProgress(result.Progress)
            };
        }

        public ResStartTowerBattle HandlerStart(
            IdSession session, ReqStartTowerBattle request, long playerId)
        {
            if (!CanUseSession(session, playerId))
                return StartError(Respones.AccountIsNotLogin, request?.operationId, request?.floor ?? 0);
            if (request == null || request.floor <= 0 || !OperationIdValidator.IsValid(request.operationId))
                return StartError(Respones.InvalidParams, request?.operationId, request?.floor ?? 0);
            if (RateLimited(session, playerId, startLimiter))
                return StartError(Respones.RequestRateLimited, request.operationId, request.floor);
            TowerStartResult result = GM_TowerMgr.Instance.Start(playerId, request.floor, request.operationId);
            return new ResStartTowerBattle
            {
                status = result.Status,
                errorMessage = ErrorMessage(result.Status),
                operationId = result.OperationId,
                battleId = result.BattleId,
                floor = result.Floor,
                seasonId = result.SeasonId,
                expiresAtUnix = ToUnix(result.ExpiresAt)
            };
        }

        public ResSettleTowerBattle HandlerSettle(
            IdSession session, ReqSettleTowerBattle request, long playerId)
        {
            if (!CanUseSession(session, playerId))
                return SettleError(Respones.AccountIsNotLogin, request?.operationId, request?.battleId ?? 0);
            if (request == null || request.battleId <= 0 ||
                !OperationIdValidator.IsValid(request.operationId))
                return SettleError(Respones.InvalidParams, request?.operationId, request?.battleId ?? 0);
            if (RateLimited(session, playerId, settleLimiter))
                return SettleError(Respones.RequestRateLimited, request.operationId, request.battleId);
            TowerSettleResult result = GM_TowerMgr.Instance.Settle(playerId, request.battleId,
                request.battleResult, request.highestWave, request.elapsedSeconds, request.operationId,
                MonsterAtlasModule.MapEncounters(request.encounteredMonsters));
            return new ResSettleTowerBattle
            {
                status = result.Status,
                errorMessage = ErrorMessage(result.Status),
                operationId = result.OperationId,
                battleId = result.BattleId,
                battleResult = result.BattleResult,
                highestWave = result.HighestWave,
                newlyUnlockedAtlasIds = result.NewlyUnlockedAtlasIds.ToList(),
                rewards = result.Rewards.Select(value =>
                    new ItemRewardMessage { itemId = value.Key, quantity = value.Value }).ToList(),
                inventoryChanges = result.InventoryChanges.Select(value =>
                    new PlayerItemMessage { itemId = value.Key, quantity = value.Value }).ToList(),
                progress = MapProgress(result.Progress)
            };
        }

        private bool RateLimited(IdSession session, long playerId, TokenBucketRateLimiter<long> limiter)
        {
            string ip = RequestRateLimiter.GetIp(session?.client);
            return !limiter.TryAcquire(playerId) ||
                   !string.IsNullOrWhiteSpace(ip) && !ipLimiter.TryAcquire(ip);
        }

          public static TowerProgressMessage MapProgress(TowerProgressSnapshot value) => value == null ? null : new()
        {
            seasonId = value.SeasonId,
            seasonName = value.SeasonName,
            seasonStartAtUnix = ToUnix(value.SeasonStartUtc),
            seasonEndAtUnix = ToUnix(value.SeasonEndUtc),
            highestFloor = value.HighestFloor,
            nextFloor = value.NextFloor,
            maxFloor = value.MaxFloor,
            highestFloorReachedAtUnix = value.HighestFloorReachedAt.HasValue
                ? ToUnix(value.HighestFloorReachedAt.Value) : 0
        };

        private static ResGetTowerProgress ProgressError(Respones status) => new()
        {
            status = (int)status,
            errorMessage = ErrorMessage((int)status)
        };

        private static ResStartTowerBattle StartError(Respones status, string operationId, int floor) => new()
        {
            status = (int)status,
            errorMessage = ErrorMessage((int)status),
            operationId = operationId,
            floor = floor
        };

        private static ResSettleTowerBattle SettleError(Respones status, string operationId, long battleId) => new()
        {
            status = (int)status,
            errorMessage = ErrorMessage((int)status),
            operationId = operationId,
            battleId = battleId
        };

        public static string ErrorMessage(int status) => (Respones)status switch
        {
            Respones.OK => null,
            Respones.InvalidParams => "请求参数无效。",
            Respones.AccountIsNotLogin => "玩家尚未登录。",
            Respones.PlayerIsNotExist => "玩家不存在。",
            Respones.TowerSeasonClosed => "爬塔赛季未开放。",
            Respones.TowerLevelLocked => "玩家等级尚未达到爬塔开放条件。",
            Respones.TowerFloorNotFound => "爬塔关卡不存在。",
            Respones.TowerFloorLocked => "只能挑战当前进度的下一层。",
            Respones.StageBattleNotFound => "爬塔战斗记录不存在。",
            Respones.StageBattleExpired => "爬塔战斗已过期。",
            Respones.StageSettlementInvalid => "结算数据未通过校验。",
            Respones.TowerConfigError => "爬塔配置错误。",
            Respones.EconomicOperationConflict => "操作标识与之前的请求不一致。",
            Respones.RequestRateLimited => "操作过于频繁，请稍后重试。",
            _ => "爬塔操作失败，请刷新后重试。"
        };

        public static long ToUnix(DateTime value) => value == default ? 0 :
            new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)).ToUnixTimeSeconds();

        private static bool CanUseSession(IdSession session, long playerId) =>
            playerId > 0 && session != null && session.playerId == playerId &&
            GM_AccountEntityMgr.Instance.GetPlayerById(playerId) != null &&
            ReferenceEquals(GM_EntityMgr.Instance.Get(playerId)?.uPlayer.s, session);
    } 
}
