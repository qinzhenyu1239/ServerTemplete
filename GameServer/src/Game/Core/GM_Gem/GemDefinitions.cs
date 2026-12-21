using System;
using System.Collections.Generic;

namespace Game.Core.GM_Gem
{
    public enum GemStatus
    {
        Success,
        Invalid,
        NotOwned,
        InUse,
        RuleMismatch,
        MaxRarity,
        DuplicateEffect,
        Conflict,
        ConfigError,
        Failed
    }

    public enum GemOperationType : byte
    {
        Synthesize = 1,
        SetSlot = 2
    }

    public sealed class GemAffixDefinition
    {
        public int AffixId { get; init; }
        public int EquipType { get; init; }
        public int Rarity { get; init; }
        public string Description { get; init; }
        public string Type { get; init; }
        public string RateValue { get; init; }
        public string EffectKey { get; init; }
    }

    public sealed class GemInstanceSnapshot
    {
        public long InstanceUid { get; init; }
        public int ItemId { get; init; }
        public int AffixId { get; init; }
        public int EquipType { get; init; }
        public int Rarity { get; init; }
        public bool IsOnUse { get; init; }
    }

    public sealed class GemSlotSnapshot
    {
        public int EquipType { get; init; }
        public int SlotIndex { get; init; }
        public long InstanceUid { get; init; }
    }

    public sealed class GemStateResult
    {
        public long BaseVersion { get; init; }
        public long Version { get; init; }
        public GemStatus Status { get; init; }
        public IReadOnlyList<GemInstanceSnapshot> Instances { get; init; } =
            Array.Empty<GemInstanceSnapshot>();
        public IReadOnlyList<GemSlotSnapshot> Slots { get; init; } =
            Array.Empty<GemSlotSnapshot>();
    }

    public sealed class GemSynthesisCommand
    {
        public long PlayerId { get; init; }
        public IReadOnlyList<long> InstanceUids { get; init; }
        public string OperationId { get; init; }
    }

    public sealed class GemSlotCommand
    {
        public long PlayerId { get; init; }
        public int EquipType { get; init; }
        public int SlotIndex { get; init; }
        public long InstanceUid { get; init; }
        public string OperationId { get; init; }
    }

    public sealed class GemOperationResult
    {
        public GemStatus Status { get; init; }
        public string OperationId { get; init; }
        public GemInstanceSnapshot ResultGem { get; init; }
    }

    public sealed class GemConfigurationException : Exception
    {
        public GemConfigurationException(string message) : base(message) { }
    }
}
