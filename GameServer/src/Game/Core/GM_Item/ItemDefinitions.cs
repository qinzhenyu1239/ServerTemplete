using System;
using System.Collections.Generic;
using Game.Core.GM_Gem;

namespace Game.Core.GM_Item
{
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
        public long InstanceUid { get; init; }
        public int ItemId { get; init; }
        public int AffixId { get; init; }
        public long Quantity { get; init; }
        public bool IsOnUse { get; init; }
    }

    public sealed class ItemInventoryResult
    {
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
        public ItemUseStatus Status { get; init; }
        public string OperationId { get; init; }
        public int ItemId { get; init; }
        public IReadOnlyList<ItemReward> Rewards { get; init; } =
            Array.Empty<ItemReward>();
    }

    public sealed class ItemGrantResult
    {
        internal Dictionary<int, long> ActivityCycles { get; set; }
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
