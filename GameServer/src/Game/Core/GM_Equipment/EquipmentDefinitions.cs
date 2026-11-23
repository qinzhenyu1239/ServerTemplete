using System;
using System.Collections.Generic;

namespace Game.Core.GM_Equipment
{
    public enum EquipmentStatus
    {
        Success,
        Invalid,
        ItemNotOwned,
        TypeMismatch,
        Failed
    }

    public sealed class EquipmentDefinition
    {
        public int ItemId { get; init; }
        public int SlotType { get; init; }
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
