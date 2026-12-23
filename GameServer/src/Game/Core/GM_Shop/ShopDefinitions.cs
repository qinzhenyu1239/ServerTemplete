using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Core.GM_Shop
{
    public static class ShopPurchaseRules
    {
        public const int MaxPurchaseCount = 99;
        public const int TowerShopType = 3;
    }

    public enum ShopStatus { Success, ProductNotFound, Unavailable, Locked, LimitReached, PaymentUnsupported, CurrencyNotEnough, ConfigError, Conflict, Failed, PlayerNotFound }
    public enum ShopAvailability { Available, NotOpen, Locked, SoldOut, PaymentUnsupported }

    public sealed class ShopRewardDefinition { public int ItemId { get; init; } public long Quantity { get; init; } }
    public sealed class ShopProductDefinition
    {
        public int ProductId { get; init; }
        public int ShopType { get; init; }
        public int? TowerSeasonId { get; init; }
        public int ShowCurrencyItemId { get; init; }
        public DateTime OpenUtc { get; init; }
        public DateTime? CloseUtc { get; init; }
        public int RefreshType { get; init; }
        public int RefreshDays { get; init; }
        public string Name { get; init; }
        public string Picture { get; init; }
        public string Description { get; init; }
        public int PayType { get; init; }
        public int CostItemId { get; init; }
        public long OriginalCost { get; init; }
        public long ActualCost { get; init; }
        public int DiscountBasisPoints { get; init; }
        public int PeriodLimit { get; init; }
        public int LifetimeLimit { get; init; }
        public int Sort { get; init; }
        public int TaskType { get; init; }
        public int TaskValue { get; init; }
        public string LockText { get; init; }
        public IReadOnlyList<ShopRewardDefinition> Rewards { get; init; } = Array.Empty<ShopRewardDefinition>();

        internal bool IsInSeason(int? currentSeasonId) =>
            ShopType != ShopPurchaseRules.TowerShopType ||
            currentSeasonId.HasValue && TowerSeasonId == currentSeasonId;
    }

    internal sealed class ShopCatalog
    {
        private readonly IReadOnlyList<ShopProductDefinition> sorted;
        private readonly Dictionary<int, IReadOnlyList<ShopProductDefinition>> byType;
        internal IReadOnlyDictionary<int, ShopProductDefinition> Products { get; }

        internal ShopCatalog(IEnumerable<ShopProductDefinition> products)
        {
            sorted = Sort(products);
            Products = sorted.ToDictionary(p => p.ProductId);
            byType = sorted.GroupBy(p => p.ShopType).ToDictionary(group => group.Key,
                group => (IReadOnlyList<ShopProductDefinition>)Array.AsReadOnly(group.ToArray()));
        }

        internal static IReadOnlyList<ShopProductDefinition> Sort(IEnumerable<ShopProductDefinition> products) =>
            Array.AsReadOnly(products.OrderBy(p => p.ShopType).ThenBy(p => p.Sort).ThenBy(p => p.ProductId).ToArray());

        internal IReadOnlyList<ShopProductDefinition> Select(int type) =>
            type == 0 ? sorted : byType.GetValueOrDefault(type) ?? Array.Empty<ShopProductDefinition>();
    }

    public sealed class ShopProductSnapshot
    {
        public ShopProductDefinition Definition { get; init; }
        public ShopAvailability Availability { get; init; }
        public string AvailabilityText { get; init; }
        public long PeriodPurchased { get; init; }
        public long LifetimePurchased { get; init; }
        public long RemainingCount { get; init; }
        public DateTime? NextRefreshUtc { get; init; }
    }

    public sealed class ShopSnapshotResult
    {
        public ShopStatus Status { get; init; }
        public DateTime ServerUtc { get; init; }
        public IReadOnlyList<ShopProductSnapshot> Products { get; init; } = Array.Empty<ShopProductSnapshot>();
        public IReadOnlyDictionary<int, int> DisplayCurrencyByShopType { get; init; } = new Dictionary<int, int>();
        public IReadOnlyDictionary<int, long> ItemBalances { get; init; } = new Dictionary<int, long>();
    }

    public sealed class ShopPurchaseCommand
    {
        public long PlayerId { get; init; }
        public ShopProductDefinition Product { get; init; }
        public int PurchaseCount { get; init; }
        public string OperationId { get; init; }
    }

    public sealed class ShopPurchaseResult
    {
        public ShopStatus Status { get; init; }
        public string OperationId { get; init; }
        public long PurchaseId { get; init; }
        public ShopProductSnapshot Product { get; init; }
        public IReadOnlyDictionary<int, long> Rewards { get; init; } = new Dictionary<int, long>();
        public IReadOnlyDictionary<int, long> ItemBalances { get; init; } = new Dictionary<int, long>();
    }
}
