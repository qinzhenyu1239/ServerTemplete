using Game.Core.GM_Config;
using Framework.Core.Idempotency;
using Framework.Core.Net;
using Framework.Core.RateLimiting;
using Framework.Core.Utils;
using Game.Core.EntityMgr;
using Game.Core.GM_Shop;
using Game.Datas.Excels;
using Game.Datas.Messages;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Game.Entries.Modules
{
    public sealed class ShopModule
    {
        public static readonly ShopModule Instance = new();
        private readonly BusinessRequestRateLimiter purchaseLimiter = new();
        private ShopCatalog catalog => GM_ConfigMgr.Instance.Current.Shops;
        private ShopModule() { }

        public void Init()
        {
            var rows = GM_ConfigMgr.Instance.GetAll<Shop>();
            HashSet<int> itemIds = GM_ConfigMgr.Instance.GetAll<Item>().Select(i => i.id).ToHashSet();
            var all = new Dictionary<int, ShopProductDefinition>();
            foreach (Shop row in rows)
            {
                ShopProductDefinition definition = BuildDefinition(row, itemIds);
                if (!all.TryAdd(definition.ProductId, definition))
                    throw new InvalidOperationException($"Duplicate shop product ID {definition.ProductId}.");
            }
            GM_ConfigMgr.Instance.Writable.Shops = new ShopCatalog(rows
                .Where(r => r.is_show == 1 && r.Item_status == 1).Select(r => all[r.ID]));
        }

        public ResGetShopList HandlerGetShopList(IdSession session, ReqGetShopList request, long playerId)
        {
            if (playerId <= 0)
                return ListError(Respones.AccountIsNotLogin, "Player is not logged in.");
            if (request == null || request.shopType < 0 || request.shopType > 4)
                return ListError(Respones.InvalidParams, "Invalid shop type.");
            ShopSnapshotResult result = GM_ShopMgr.Instance.GetSnapshot(playerId, catalog, request.shopType);
            if (result.Status == ShopStatus.PlayerNotFound)
                return ListError(Respones.AccountIsNotLogin, "Player is not logged in.");
            if (result.Status != ShopStatus.Success)
                return ListError(Respones.ShopPurchaseFailed, "Failed to query shop.");
            return new ResGetShopList
            {
                status = (int)Respones.OK,
                serverTimeUnix = ToUnix(result.ServerUtc),
                shops = MapSections(result, request.compact)
            };
        }

        internal static List<ShopSectionMessage> MapSections(ShopSnapshotResult result, bool compact)
        {
            var sections = new List<ShopSectionMessage>(result.DisplayCurrencyByShopType.Count);
            ShopSectionMessage section = null;
            foreach (var product in result.Products)
            {
                int type = product.Definition.ShopType;
                if (section == null || section.shopType != type)
                {
                    int currencyId = result.DisplayCurrencyByShopType[type];
                    section = new ShopSectionMessage
                    {
                        shopType = type, showCurrencyItemId = currencyId,
                        currencyQuantity = Balance(result.ItemBalances, currencyId)
                    };
                    sections.Add(section);
                }
                if (compact) section.states.Add(MapState(product));
                else section.products.Add(MapProduct(product));
            }
            return sections;
        }

        public ResPurchaseShopProduct HandlerPurchase(
            IdSession session, ReqPurchaseShopProduct request, long playerId)
        {
            if (playerId <= 0 || GM_AccountEntityMgr.Instance.GetPlayerById(playerId) == null)
                return PurchaseError(Respones.AccountIsNotLogin, "Player is not logged in.", request?.operationId);
            if (request == null || request.productId <= 0 || !IsValidPurchaseCount(request.purchaseCount) ||
                !OperationIdValidator.IsValid(request.operationId))
                return PurchaseError(Respones.InvalidParams, "Invalid shop purchase request.", request?.operationId);
            if (!purchaseLimiter.TryAcquire(session, playerId))
                return PurchaseError(Respones.RequestRateLimited, "Shop requests are too frequent.", request.operationId);
            if (!catalog.Products.TryGetValue(request.productId, out ShopProductDefinition product))
                return PurchaseError(Respones.ShopProductNotFound, "Shop product does not exist.", request.operationId);
            ShopPurchaseResult result = GM_ShopMgr.Instance.Purchase(new ShopPurchaseCommand
            {
                PlayerId = playerId, Product = product, PurchaseCount = request.purchaseCount,
                OperationId = request.operationId
            });
            if (result.Status != ShopStatus.Success)
                return PurchaseError(MapStatus(result.Status), ErrorText(result.Status), request.operationId);
            return new ResPurchaseShopProduct
            {
                status = (int)Respones.OK, operationId = result.OperationId, purchaseId = result.PurchaseId,
                product = MapProduct(result.Product),
                inventory = ItemModule.OptionalUpdate(playerId, request.inventoryVersion),
                rewards = result.Rewards.Select(p => new ShopRewardMessage { itemId = p.Key, quantity = p.Value }).ToList(),
                itemBalances = result.ItemBalances.Select(p => new ShopItemBalanceMessage { itemId = p.Key, quantity = p.Value }).ToList()
            };
        }

        internal static ShopProductDefinition BuildDefinition(Shop row, IReadOnlySet<int> itemIds)
        {
            if (row == null || row.ID <= 0 || row.ShopType < 1 || row.ShopType > 4)
                throw new InvalidOperationException("Invalid shop identity.");
            int? towerSeasonId = null;
            if (row.ShopType == ShopPurchaseRules.TowerShopType && !string.IsNullOrWhiteSpace(row.Season))
            {
                if (!int.TryParse(row.Season, NumberStyles.Integer, CultureInfo.InvariantCulture, out int seasonId) ||
                    seasonId <= 0)
                    throw new InvalidOperationException($"Shop product {row.ID} has an invalid tower season.");
                towerSeasonId = seasonId;
            }

            if (row.PayType < 1 || row.PayType > 5 || row.Task_Type is < 0 or > 1)
                throw new InvalidOperationException($"Shop product {row.ID} has an unsupported type.");
            if (row.is_show is < 0 or > 1 || row.Item_status is < 0 or > 1 || row.is_limit is < 0 or > 1)
                throw new InvalidOperationException($"Shop product {row.ID} has an invalid switch value.");
            if (row.SecondShop is < 1 or > 3 || row.RefreshTime <= 0 ||
                row.SecondShop == 1 && row.RefreshTime != 1 || row.SecondShop == 2 && row.RefreshTime != 7)
                throw new InvalidOperationException($"Shop product {row.ID} has an invalid refresh rule.");
            if (row.discount_basis_points <= 0 || row.discount_basis_points > 10000 ||
                row.original_cost_quantity < 0 || row.limit_count < 0 || row.lifetime_limit_count < 0)
                throw new InvalidOperationException($"Shop product {row.ID} has invalid price or limit values.");
            if (row.is_limit == 0 && (row.limit_count != 0 || row.lifetime_limit_count != 0) ||
                row.Task_Type == 0 && row.task_value != 0 || row.Task_Type == 1 && row.task_value <= 0)
                throw new InvalidOperationException($"Shop product {row.ID} has inconsistent limit or unlock values.");
            DateTime open = ParseChinaTime(row.open_time, row.ID, false).Value;
            DateTime? close = ParseChinaTime(row.close_time, row.ID, true);
            if (close.HasValue && close <= open)
                throw new InvalidOperationException($"Shop product {row.ID} closes before it opens.");
            if (row.ShowCurrencyIdInvalid(itemIds))
                throw new InvalidOperationException($"Shop product {row.ID} references an unknown display currency.");
            if (row.PayType is 3 or 4 && (row.cost_item_id <= 0 || !itemIds.Contains(row.cost_item_id)))
                throw new InvalidOperationException($"Shop product {row.ID} references an unknown payment item.");
            if (row.PayType is 1 or 2 or 5 && row.cost_item_id != 0 ||
                row.PayType == 5 && string.IsNullOrWhiteSpace(row.payment_product_key) ||
                row.PayType != 5 && !string.IsNullOrWhiteSpace(row.payment_product_key))
                throw new InvalidOperationException($"Shop product {row.ID} has inconsistent payment configuration.");
            List<ShopRewardDefinition> rewards = ParseRewards(row.Item, row.ID, itemIds);
            long actual = row.PayType is 3 or 4
                ? checked((row.original_cost_quantity * row.discount_basis_points + 9999) / 10000)
                : 0;
            if (row.PayType is 3 or 4 && actual <= 0)
                throw new InvalidOperationException($"Shop product {row.ID} has a zero payment price.");
            if (actual > long.MaxValue / ShopPurchaseRules.MaxPurchaseCount ||
                rewards.Any(reward => reward.Quantity > long.MaxValue / ShopPurchaseRules.MaxPurchaseCount))
                throw new InvalidOperationException($"Shop product {row.ID} exceeds the batch purchase limit.");
            return new ShopProductDefinition
            {
                ProductId = row.ID, ShopType = row.ShopType, TowerSeasonId = towerSeasonId,
                ShowCurrencyItemId = row.show_currency_id,
                OpenUtc = open, CloseUtc = close, RefreshType = row.SecondShop, RefreshDays = row.RefreshTime,
                Name = row.Product_name ?? string.Empty, Picture = row.Product_picture ?? string.Empty,
                Description = row.product_desc ?? string.Empty, PayType = row.PayType, CostItemId = row.cost_item_id,
                OriginalCost = row.original_cost_quantity, ActualCost = actual,
                DiscountBasisPoints = row.discount_basis_points, PeriodLimit = row.is_limit == 1 ? row.limit_count : 0,
                LifetimeLimit = row.is_limit == 1 ? row.lifetime_limit_count : 0, Sort = row.product_sort,
                TaskType = row.Task_Type, TaskValue = row.task_value, LockText = row.Text_CN ?? string.Empty,
                Rewards = rewards
            };
        }

        private static List<ShopRewardDefinition> ParseRewards(string value, int productId, IReadOnlySet<int> itemIds)
        {
            if (string.IsNullOrWhiteSpace(value)) throw new InvalidOperationException($"Shop product {productId} has no rewards.");
            var result = new List<ShopRewardDefinition>();
            foreach (string entry in value.Split('|'))
            {
                string[] parts = entry.Split(',');
                if (parts.Length != 2 || !int.TryParse(parts[0].Trim(), out int itemId) ||
                    !long.TryParse(parts[1].Trim(), out long quantity) || itemId <= 0 || quantity <= 0 ||
                    !itemIds.Contains(itemId) || result.Any(r => r.ItemId == itemId))
                    throw new InvalidOperationException($"Shop product {productId} has an invalid reward entry.");
                result.Add(new ShopRewardDefinition { ItemId = itemId, Quantity = quantity });
            }
            return result;
        }

        private static DateTime? ParseChinaTime(string value, int productId, bool optional)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                if (optional) return null;
                throw new InvalidOperationException($"Shop product {productId} has no open time.");
            }
            if (!DateTime.TryParseExact(value.Trim(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateTime local))
                throw new InvalidOperationException($"Shop product {productId} has an invalid time.");
            return TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(local, DateTimeKind.Unspecified),
                ShopPeriodCalculator.ChinaTimeZone);
        }

        internal static ShopProductState MapState(ShopProductSnapshot snapshot) => new()
        {
            productId = snapshot.Definition.ProductId, actualCost = snapshot.Definition.ActualCost,
            discountBasisPoints = snapshot.Definition.DiscountBasisPoints,
            availability = (int)snapshot.Availability, availabilityText = snapshot.AvailabilityText,
            periodPurchased = snapshot.PeriodPurchased, lifetimePurchased = snapshot.LifetimePurchased,
            remainingCount = snapshot.RemainingCount == -1 ? null : snapshot.RemainingCount,
            availableAtUnix = ToUnix(snapshot.Definition.OpenUtc),
            nextRefreshUnix = snapshot.NextRefreshUtc.HasValue ? ToUnix(snapshot.NextRefreshUtc.Value) : 0
        };

        internal static ShopProductMessage MapProduct(ShopProductSnapshot snapshot) => new()
        {
            productId = snapshot.Definition.ProductId, shopType = snapshot.Definition.ShopType,
            productName = snapshot.Definition.Name, productPicture = snapshot.Definition.Picture,
            productDesc = snapshot.Definition.Description, payType = snapshot.Definition.PayType,
            costItemId = snapshot.Definition.CostItemId, originalCost = snapshot.Definition.OriginalCost,
            actualCost = snapshot.Definition.ActualCost, discountBasisPoints = snapshot.Definition.DiscountBasisPoints,
            availability = (int)snapshot.Availability, availabilityText = snapshot.AvailabilityText,
            periodLimit = snapshot.Definition.PeriodLimit, periodPurchased = snapshot.PeriodPurchased,
            lifetimeLimit = snapshot.Definition.LifetimeLimit, lifetimePurchased = snapshot.LifetimePurchased,
            remainingCount = snapshot.RemainingCount,
            availableAtUnix = ToUnix(snapshot.Definition.OpenUtc),
            nextRefreshUnix = snapshot.NextRefreshUtc.HasValue ? ToUnix(snapshot.NextRefreshUtc.Value) : 0,
            refreshType = snapshot.Definition.RefreshType,
            rewards = snapshot.Definition.Rewards.Select(r => new ShopRewardMessage { itemId = r.ItemId, quantity = r.Quantity }).ToList()
        };

        private static long ToUnix(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();
        internal static bool IsValidPurchaseCount(int purchaseCount) =>
            purchaseCount >= 1 && purchaseCount <= ShopPurchaseRules.MaxPurchaseCount;
        private static long Balance(IReadOnlyDictionary<int, long> balances, int itemId) => itemId > 0 && balances.TryGetValue(itemId, out long value) ? value : 0;
        private static ResGetShopList ListError(Respones status, string message) => new() { status = (int)status, errorMessage = message };
        private static ResPurchaseShopProduct PurchaseError(Respones status, string message, string operationId) =>
            new() { status = (int)status, errorMessage = message, operationId = operationId };
        private static Respones MapStatus(ShopStatus status) => status switch
        {
            ShopStatus.ProductNotFound => Respones.ShopProductNotFound, ShopStatus.Unavailable => Respones.ShopUnavailable,
            ShopStatus.Locked => Respones.ShopLocked, ShopStatus.LimitReached => Respones.ShopLimitReached,
            ShopStatus.PaymentUnsupported => Respones.ShopPaymentUnsupported,
            ShopStatus.CurrencyNotEnough => Respones.ShopCurrencyNotEnough, ShopStatus.ConfigError => Respones.ShopConfigError,
            ShopStatus.Conflict => Respones.EconomicOperationConflict, _ => Respones.ShopPurchaseFailed
        };
        private static string ErrorText(ShopStatus status) => status switch
        {
            ShopStatus.Unavailable => "商品尚未开放或已关闭。", ShopStatus.Locked => "商品尚未解锁。",
            ShopStatus.LimitReached => "商品已达到限购次数。", ShopStatus.PaymentUnsupported => "该支付方式暂未开放。",
            ShopStatus.CurrencyNotEnough => "货币不足。", ShopStatus.Conflict => "操作编号已用于其他请求。",
            _ => "购买失败，请稍后重试。"
        };
    }

    internal static class ShopConfigValidationExtensions
    {
        public static bool ShowCurrencyIdInvalid(this Shop row, IReadOnlySet<int> itemIds) =>
            row.show_currency_id < 0 || row.show_currency_id > 0 && !itemIds.Contains(row.show_currency_id);
    }
}
