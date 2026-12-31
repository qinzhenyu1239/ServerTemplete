using System;
using System.Collections.Generic;
using Game.Core.GM_Item;

namespace Game.Core.GM_Equipment
{
    public enum EquipmentStatus
    {
        Success,
        Invalid,
        ItemNotOwned,
        TypeMismatch,
        Failed,
        InsufficientItems,
        LevelChanged
    }

    internal sealed record EquipmentUpgradeDefinition(int SlotType, int MaxLevel, IReadOnlyDictionary<int, long> BaseCosts);

    public enum EquipmentDecomposeStatus
    {
        Success,
        Invalid,
        NotAllowed,
        NotEnough,
        Conflict,
        ConfigError,
        Failed
    }

    public sealed class EquipmentDefinition
    {
        public int ItemId { get; init; }
        public int SlotType { get; init; }
    }

    public sealed class EquipmentDecomposeDefinition
    {
        public int ItemId { get; init; }
        public IReadOnlyDictionary<int, long> Rewards { get; init; } =
            new Dictionary<int, long>();
    }

    public sealed record EquipmentDecomposeLine(int ItemId, long Quantity, EquipmentDecomposeDefinition Definition);

    public sealed class EquipmentDecomposeCommand
    {
        public const int MaxLines = 512;
        public long PlayerId { get; init; }
        public int ItemId { get; init; }
        public string OperationId { get; init; }
        public EquipmentDecomposeDefinition Definition { get; init; }
        public IReadOnlyList<EquipmentDecomposeLine> Items { get; init; } = Array.Empty<EquipmentDecomposeLine>();
    }

    public sealed record EquipmentDecomposeResult
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<Game.Core.GM_Gem.GemInstanceSnapshot> GemInstances { get; init; }
        public EquipmentDecomposeStatus Status { get; init; }
        public string OperationId { get; init; }
        public int ItemId { get; init; }
        // The normalized request is also kept for failed operations so a retry can be matched.
        public IReadOnlyList<ItemReward> Items { get; init; } = Array.Empty<ItemReward>();
        public IReadOnlyList<ItemReward> Rewards { get; init; } =
            Array.Empty<ItemReward>();
    }

    public sealed class EquipmentSlotSnapshot
    {
        public int SlotType { get; init; }
        public int SlotLevel { get; init; }
        public int EquippedItemId { get; init; }
    }

    public sealed class EquipmentOverviewResult
    {
        public EquipmentStatus Status { get; init; }
        public IReadOnlyList<EquipmentSlotSnapshot> Slots { get; init; } =
            Array.Empty<EquipmentSlotSnapshot>();
    }

    public sealed class EquipmentChangeResult
    {
        public EquipmentStatus Status { get; init; }
        public IReadOnlyList<EquipmentSlotSnapshot> Slots { get; init; } =
            Array.Empty<EquipmentSlotSnapshot>();
    }
}
