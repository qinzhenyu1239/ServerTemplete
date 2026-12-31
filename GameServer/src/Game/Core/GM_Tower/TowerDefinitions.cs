using System;
using System.Collections.Generic;

namespace Game.Core.GM_Tower
{
    public sealed class TowerSeasonDefinition
    {
        public int SeasonId { get; init; }
        public string Name { get; init; }
        public int OpenLevel { get; init; }
        public DateTime StartUtc { get; init; }
        public DateTime EndUtc { get; init; }
        public int PointItemId { get; init; }
        public long PointItemMaximum { get; init; }
    }

    public sealed class TowerStageDefinition
    {
        public int Floor { get; init; }
        public IReadOnlyList<int> ClearDropIds { get; init; } = Array.Empty<int>();
    }

    public sealed class TowerRankRewardDefinition
    {
        public int SeasonId { get; init; }
        public int MinRank { get; init; }
        public int? MaxRankExclusive { get; init; }
        public IReadOnlyDictionary<int, long> Rewards { get; init; } =
            new Dictionary<int, long>();

        public bool Contains(long rank) => rank >= MinRank &&
            (!MaxRankExclusive.HasValue || rank < MaxRankExclusive.Value);
    }

    public sealed class TowerProgressSnapshot
    {
        public int SeasonId { get; init; }
        public string SeasonName { get; init; }
        public DateTime SeasonStartUtc { get; init; }
        public DateTime SeasonEndUtc { get; init; }
        public int HighestFloor { get; init; }
        public int NextFloor { get; init; }
        public int MaxFloor { get; init; }
        public DateTime? HighestFloorReachedAt { get; init; }
    }

    public sealed class TowerSnapshotResult
    {
        public int Status { get; init; }
        public TowerProgressSnapshot Progress { get; init; }
    }

    public sealed class TowerStartResult
    {
        public int Status { get; init; }
        public string OperationId { get; init; }
        public long BattleId { get; init; }
        public int Floor { get; init; }
        public int SeasonId { get; init; }
        public DateTime ExpiresAt { get; init; }
    }

    public sealed class TowerSettleResult
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<Game.Core.GM_Gem.GemInstanceSnapshot> GemInstances { get; init; }
        public IReadOnlyList<int> NewlyUnlockedAtlasIds { get; init; } = Array.Empty<int>();
        public IReadOnlyList<int> NewlyUnlockedReactionIds { get; init; } = Array.Empty<int>();
        public int Status { get; init; }
        public string OperationId { get; init; }
        public long BattleId { get; init; }
        public int BattleResult { get; init; }
        public int HighestWave { get; init; }
        public IReadOnlyDictionary<int, long> Rewards { get; init; } = new Dictionary<int, long>();
        public IReadOnlyDictionary<int, long> InventoryChanges { get; init; } = new Dictionary<int, long>();
        public TowerProgressSnapshot Progress { get; init; }
    }

    public sealed class TowerRankEntry
    {
        public long PlayerId { get; init; }
        public string Name { get; init; }
        public int AvatarId { get; init; }
        public int HighestFloor { get; init; }
        public DateTime ReachedAtUtc { get; init; }
        public long Rank { get; init; }
    }

    public sealed class TowerRankResult
    {
        public int Status { get; init; }
        public TowerSeasonDefinition Season { get; init; }
        public long TotalCount { get; init; }
        public TowerRankEntry Self { get; init; }
        public IReadOnlyList<TowerRankEntry> Top { get; init; } = Array.Empty<TowerRankEntry>();
    }
}
