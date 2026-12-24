using System;
using System.Collections.Generic;

namespace Game.Core.GM_SignIn
{
    public enum SignInStatus
    {
        Success,
        Invalid,
        DateNotEligible,
        AlreadySigned,
        CostNotEnough,
        MilestoneLocked,
        MilestoneClaimed,
        ConfigError,
        Conflict,
        Failed,
        LevelLocked
    }

    public sealed class SignInRewardDefinition
    {
        public int ItemId { get; init; }
        public long Quantity { get; init; }
    }

    public sealed class DailySignInDefinition
    {
        public int ConfigId { get; init; }
        public int TemplateMonth { get; init; }
        public int Day { get; init; }
        public IReadOnlyDictionary<int, long> Rewards { get; init; } = new Dictionary<int, long>();
        public int MakeUpCostItemId { get; init; }
        public long MakeUpCostQuantity { get; init; }
    }

    public sealed class TotalSignInDefinition
    {
        public int ConfigId { get; init; }
        public int TotalDays { get; init; }
        public int PermanentId { get; init; }
        public string Background { get; init; }
        public IReadOnlyDictionary<int, long> Rewards { get; init; } = new Dictionary<int, long>();
    }

    public sealed class SignInMilestoneSnapshot
    {
        public int ConfigId { get; init; }
        public int TotalDays { get; init; }
        public int ClaimStatus { get; init; }
        public DateTime? UnlockedAtUtc { get; init; }
        public DateTime? ClaimedAtUtc { get; init; }
    }

    public sealed class SignInSnapshotResult
    {
        public SignInStatus Status { get; init; }
        public DateTime BusinessDate { get; init; }
        public IReadOnlyList<int> SignedDays { get; init; } = Array.Empty<int>();
        public long LifetimeTotalDays { get; init; }
        public IReadOnlyList<SignInMilestoneSnapshot> Milestones { get; init; } = Array.Empty<SignInMilestoneSnapshot>();
    }

    public sealed class AutoSignInResult
    {
        public SignInStatus Status { get; init; }
        public bool Created { get; init; }
        public DateTime BusinessDate { get; init; }
        public IReadOnlyDictionary<int, long> Rewards { get; init; } = new Dictionary<int, long>();
    }

    public sealed class MakeUpSignInCommand
    {
        public long PlayerId { get; init; }
        public DateTime TargetDate { get; init; }
        public string OperationId { get; init; }
    }

    public sealed class ClaimTotalSignInCommand
    {
        public long PlayerId { get; init; }
        public int MilestoneId { get; init; }
        public string OperationId { get; init; }
    }

    public sealed class SignInOperationResult
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<Game.Core.GM_Gem.GemInstanceSnapshot> GemInstances { get; init; }
        public SignInStatus Status { get; init; }
        public int MissingItemId { get; init; }
        public string OperationId { get; init; }
        public IReadOnlyDictionary<int, long> Rewards { get; init; } = new Dictionary<int, long>();
        public IReadOnlyDictionary<int, long> ItemBalances { get; init; } = new Dictionary<int, long>();
    }
}
