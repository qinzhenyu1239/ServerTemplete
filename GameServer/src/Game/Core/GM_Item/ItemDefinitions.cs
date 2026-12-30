using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Game.Core.GM_Gem;

namespace Game.Core.GM_Item
{
    internal enum RecoveryType : byte
    {
        Natural = 1, DailyRefill = 2, DailyReset = 3, WeeklyReset = 4, MonthlyReset = 5
    }

    // Balances describe the cost/refund step only, before any rewards are granted.
    internal sealed record ItemChangeSnapshot(int ItemId, long BeforeQuantity, long AfterQuantity,
        long? InstanceUid = null, int? AffixId = null, int? EquipType = null, int? Rarity = null)
    {
        public long Delta => checked(AfterQuantity - BeforeQuantity);

        public static string Cost(int itemId, long amount, long remaining) =>
            amount == 0 ? null : JsonSerializer.Serialize(new[]
            {
                new ItemChangeSnapshot(itemId, checked(remaining + amount), remaining)
            });

        public static string Costs(IEnumerable<(int ItemId, long Amount)> costs,
            IEnumerable<(int ItemId, long Quantity)> balances)
        {
            var after = balances.ToDictionary(item => item.ItemId, item => item.Quantity);
            var changes = costs.Where(cost => cost.Amount > 0).Select(cost =>
                new ItemChangeSnapshot(cost.ItemId, checked(after[cost.ItemId] + cost.Amount), after[cost.ItemId])).ToArray();
            return changes.Length == 0 ? null : JsonSerializer.Serialize(changes);
        }
    }

    internal enum BaseSkinChangeStatus { Success, NotOwned, Failed }

    public enum ItemInventoryStatus
    {
        Success,
        Failed
    }

    public enum ItemUseStatus
    {
        Success,
        NotAllowed,
        NotEnough,
        ConfigError,
        Conflict,
        Failed
    }

    public sealed class PlayerItemSnapshot
    {
        public long NextRecoveryTime { get; init; }
        public long InstanceUid { get; init; }
        public int ItemId { get; init; }
        public int AffixId { get; init; }
        public long Quantity { get; init; }
        public bool IsOnUse { get; init; }
    }

    public sealed class ItemInventoryResult
    {
        public long BaseVersion { get; init; }
        public long Version { get; init; }
        public long ServerTime { get; init; }
        public long NextResetTime { get; init; }
        public ItemInventoryStatus Status { get; init; }
        public IReadOnlyList<PlayerItemSnapshot> Items { get; init; } =
            Array.Empty<PlayerItemSnapshot>();
    }

    public sealed class ItemReward
    {
        public int ItemId { get; init; }
        public long Quantity { get; init; }
    }

    public sealed class ItemUseResult
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<Game.Core.GM_Gem.GemInstanceSnapshot> GemInstances { get; init; }
        public ItemUseStatus Status { get; init; }
        public string OperationId { get; init; }
        public int ItemId { get; init; }
        public IReadOnlyList<ItemReward> Rewards { get; init; } =
            Array.Empty<ItemReward>();
    }

    public sealed class ItemGrantResult
    {
        internal static readonly JsonSerializerOptions SnapshotOptions = new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };
        internal List<GemInstanceSnapshot> GemInstances => Gems.Count == 0 ? null : Gems;
        internal string RewardSnapshot() => JsonSerializer.Serialize(new
        {
            Rewards, GemInstances, Overflow = Overflow.Count == 0 ? null : Overflow
        }, SnapshotOptions);

        internal Game.Core.GM_BaseProgress.BaseProgress BaseProgress { get; set; }
        internal bool TasksChanged { get; set; }
        internal Dictionary<int, long> ActivityCycles { get; set; }
        internal Dictionary<int, DateTime> StaminaCursors { get; set; }
        public Dictionary<int, long> Quantities { get; } = new();
        public Dictionary<int, long> Rewards { get; } = new();
        public List<GemInstanceSnapshot> Gems { get; } = new();
        internal Dictionary<int, long> Overflow { get; } = new();
    }

    public sealed class ItemDropEntry
    {
        public int ItemId { get; init; }
        public int Min { get; init; }
        public int Max { get; init; }
        public int Probability { get; init; }
    }

    public sealed class ItemDropBase
    {
        public int Mode { get; init; }
        public IReadOnlyList<ItemDropEntry> Entries { get; init; }
    }

    public sealed class ItemDropGroup
    {
        public int Probability { get; init; }
        public IReadOnlyList<ItemDropBase> Bases { get; init; }
    }

    public sealed class ItemUseConfiguration
    {
        public IReadOnlyDictionary<int, IReadOnlyList<ItemDropGroup>> Drops { get; init; }
        public IReadOnlyDictionary<int, IReadOnlyList<ItemDropGroup>> AllDrops { get; init; }
    }

    public sealed class ItemRewardConfigurationException : Exception
    {
        public ItemRewardConfigurationException(string message) : base(message) { }
    }
}
