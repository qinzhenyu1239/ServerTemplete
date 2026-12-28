using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Framework.Core.Idempotency;
using Framework.Core.Net;
using Framework.Core.RateLimiting;
using Game.Core.GM_Config;
using Game.Core.GM_Item;
using Game.Core.GM_Reconnect;
using Game.Core.GM_Return;
using Game.Datas.Excels;
using Game.Datas.Messages;

namespace Game.Entries.Modules;

public sealed class ReturnModule
{
    public static ReturnModule Instance { get; } = new();
    private readonly BusinessRequestRateLimiter claimLimiter = new();
    private ReturnModule() { }

    internal void Init()
    {
        var config = GM_ConfigMgr.Instance.Writable;
        config.ReturnRewards = BuildRewards(config.GetAll<ReturnReward>(), id =>
            config.Get<Item>(id) is { ItemMAX: >= 0 } item &&
            (item.type != 4 || config.ItemUse.Drops.TryGetValue(id, out var drops) && drops.Count > 0));
    }

    internal static IReadOnlyList<ReturnItem> BuildRewards(IEnumerable<ReturnReward> rows, Func<int, bool> hasItem)
    {
        var ordered = new SortedDictionary<int, ReturnItem>();
        foreach (var row in rows)
        {
            if (!int.TryParse(row.ID, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0 ||
                !int.TryParse(row.ItemID, NumberStyles.None, CultureInfo.InvariantCulture, out var itemId) ||
                itemId <= 0 || !hasItem(itemId) ||
                !long.TryParse(row.ItemCount, NumberStyles.None, CultureInfo.InvariantCulture, out var quantity) ||
                quantity <= 0 || !ordered.TryAdd(id, new(itemId, quantity)))
                throw new InvalidOperationException($"Invalid ReturnReward row {row.ID}: {row.ItemID} x {row.ItemCount}.");
        }
        if (ordered.Count == 0) throw new InvalidOperationException("ReturnReward is empty.");
        return Array.AsReadOnly(ordered.Values.GroupBy(item => item.ItemId)
            .Select(group => new ReturnItem(group.Key, group.Sum(item => item.Quantity))).ToArray());
    }

    internal void OnLogin(long playerId, ResGameAuthenticate response)
    {
        var login = GM_ReturnMgr.Instance.OnLogin(playerId);
        response.returnPending = login.Pending;
        response.returnStartedNow = login.StartedNow;
        response.returnId = login.ReturnId;
        if (login.Pending)
            response.returnRewards = login.Rewards.Select(item =>
                new ItemRewardMessage { itemId = item.ItemId, quantity = item.Quantity }).ToList();
    }

    internal ResClaimReturnReward Claim(IdSession session, ReqClaimReturnReward request, long playerId)
    {
        if (!GM_ReconnectMgr.IsCurrentPlayer(session, playerId))
            return Reply(Respones.AccountIsNotLogin);
        if (request == null || request.returnId <= 0 || !OperationIdValidator.IsValid(request.operationId))
            return Reply(Respones.InvalidParams);
        if (!claimLimiter.TryAcquire(session, playerId))
            return Reply(Respones.RequestRateLimited);

        var claim = GM_ReturnMgr.Instance.Claim(playerId, request.returnId, request.operationId);
        var response = Reply(claim.Status);
        if (claim.Status == Respones.OK)
        {
            response.rewards = MapItems(claim.Receipt.Rewards);
            response.overflow = MapItems(claim.Receipt.Overflow);
            response.inventory = ItemModule.MapInventoryResponse(
                GM_ItemMgr.Instance.GetInventoryUpdate(playerId, request.inventoryVersion));
        }
        return response;

        ResClaimReturnReward Reply(Respones status) => new()
        {
            status = (int)status, operationId = request?.operationId, returnId = request?.returnId ?? 0,
            errorMessage = status switch
            {
                Respones.OK => null,
                Respones.AccountIsNotLogin => "玩家尚未登录。",
                Respones.InvalidParams => "回归奖励请求参数无效。",
                Respones.ReturnUnavailable => "本轮回归奖励已领取或已失效。",
                Respones.RequestRateLimited => BusinessRequestRateLimiter.ErrorMessage,
                _ => "领取回归奖励失败，请稍后重试。"
            }
        };
    }

    private static List<ItemRewardMessage> MapItems(IReadOnlyDictionary<int, long> items) =>
        items.Select(pair => new ItemRewardMessage { itemId = pair.Key, quantity = pair.Value }).ToList();
}
