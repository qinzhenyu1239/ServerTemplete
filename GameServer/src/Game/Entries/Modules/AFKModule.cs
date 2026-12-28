using System.Collections.Generic;
using System.Linq;
using Framework.Core.Idempotency;
using Framework.Core.Net;
using Framework.Core.RateLimiting;
using Game.Core.GM_AFK;
using Game.Core.GM_Config;
using Game.Core.GM_Item;
using Game.Core.GM_Reconnect;
using Game.Datas.Excels;
using Game.Datas.Messages;

namespace Game.Entries.Modules;

public sealed class AFKModule
{
    public static AFKModule Instance { get; } = new();
    private readonly BusinessRequestRateLimiter claimLimiter = new();
    private AFKModule() { }

    public void Init()
    {
        var snapshot = GM_ConfigMgr.Instance.Writable;
        var unlocks = snapshot.GetAll<FeatureUnlock>();
        var columns = snapshot.Shared.Columns["chapteroverall.json"];
        // A server with a pre-AFK package must start before it can receive the new package.
        // Any part of the AFK schema opts the package into full validation.
        if (!columns.Contains(nameof(ChapterOverall.AFKReward)) &&
            !columns.Contains(nameof(ChapterOverall.AFKRewardTime)) &&
            !unlocks.Any(AFKConfiguration.IsUnlock))
            return;

        snapshot.AFK = AFKConfiguration.Build(unlocks, snapshot.GetAll<ChapterOverall>(),
            snapshot.Chapters.NormalStageIds, id => snapshot.Get<Item>(id) is { } item &&
                (item.type != 4 || snapshot.ItemUse.Drops.TryGetValue(id, out var groups) && groups.Count > 0));
    }

    public ResGetAFKInfo GetInfo(IdSession session, ReqGetAFKInfo request, long playerId)
    {
        if (!GM_ReconnectMgr.IsCurrentPlayer(session, playerId))
            return Map(new(Respones.AccountIsNotLogin));
        if (request == null) return Map(new(Respones.InvalidParams));
        return Map(GM_AFKMgr.Instance.GetInfo(playerId));
    }

    public ResClaimAFKReward Claim(IdSession session, ReqClaimAFKReward request, long playerId)
    {
        if (!GM_ReconnectMgr.IsCurrentPlayer(session, playerId))
            return Reply(Respones.AccountIsNotLogin);
        if (request == null || !OperationIdValidator.IsValid(request.operationId) || request.cycleId <= 0)
            return Reply(Respones.InvalidParams);
        if (!claimLimiter.TryAcquire(session, playerId))
            return Reply(Respones.RequestRateLimited);

        var result = GM_AFKMgr.Instance.Claim(playerId, request.cycleId, request.operationId);
        var response = Reply(result.Status);
        if (result.Status == Respones.OK)
        {
            response.rewards = MapRewards(result.Rewards);
            response.inventory = ItemModule.MapInventoryResponse(
                GM_ItemMgr.Instance.GetInventoryUpdate(playerId, request.inventoryVersion));
        }
        if (result.Status is Respones.OK or Respones.AFKNoRewards or Respones.AFKCycleChanged)
            response.info = Map(GM_AFKMgr.Instance.GetInfo(playerId));
        return response;

        ResClaimAFKReward Reply(Respones status) => new()
        {
            status = (int)status, operationId = request?.operationId, errorMessage = Error(status)
        };
    }

    internal static ResGetAFKInfo Map(AFKInfoResult result)
    {
        if (result.Status != Respones.OK)
            return new() { status = (int)result.Status, errorMessage = Error(result.Status) };
        var config = GM_ConfigMgr.Instance.Current.AFK;
        var state = result.State;
        var stage = config.Stages[state.StageId];
        return new()
        {
            status = (int)Respones.OK,
            stageId = state.StageId,
            serverTimeUnix = new System.DateTimeOffset(result.Now).ToUnixTimeSeconds(),
            elapsedSeconds = AFKSettlement.Elapsed(state, result.Now),
            maxSeconds = AFKConfiguration.MaxSeconds,
            intervalSeconds = stage.IntervalSeconds,
            nextRewardSeconds = AFKSettlement.NextRewardSeconds(config, state, result.Now),
            hourlyRewards = MapRewards(stage.HourlyRewards),
            rewards = MapRewards(state.Rewards),
            canClaim = state.Rewards.Count > 0,
            cycleId = state.CycleId
        };
    }

    private static List<ItemRewardMessage> MapRewards(IReadOnlyDictionary<int, long> values) =>
        values.OrderBy(pair => pair.Key)
            .Select(pair => new ItemRewardMessage { itemId = pair.Key, quantity = pair.Value }).ToList();

    private static string Error(Respones status) => status switch
    {
        Respones.OK => null,
        Respones.InvalidParams => "挂机请求参数无效。",
        Respones.AccountIsNotLogin => "玩家尚未登录。",
        Respones.AFKUnavailable => "挂机功能暂未开放。",
        Respones.LevelIsNotEnough => $"基地达到{GM_ConfigMgr.Instance.Current.AFK.RequiredBaseLevel}级后开放挂机。",
        Respones.AFKNoRewards => "暂无可领取的挂机奖励。",
        Respones.AFKCycleChanged => "本轮挂机奖励已领取，请查看最新奖励。",
        Respones.EconomicOperationConflict => "操作标识与之前的请求不一致。",
        Respones.RequestRateLimited => BusinessRequestRateLimiter.ErrorMessage,
        _ => "挂机请求失败，请稍后重试。"
    };
}
