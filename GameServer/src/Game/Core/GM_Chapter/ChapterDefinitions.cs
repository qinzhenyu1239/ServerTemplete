using System;
using System.Collections.Generic;

namespace Game.Core.GM_Chapter
{
    public sealed class ChapterStageDefinition
    {
        public int StageId { get; init; }
        public int NormalStageId { get; init; }
        public bool IsNightmare { get; init; }
        public int StaminaItemId { get; init; }
        public int StaminaCost { get; init; }
        public int MaxWave { get; init; }
        public IReadOnlyDictionary<int, IReadOnlyList<int>> DropsByWave { get; init; }
    }

    public sealed class ChapterProgressSnapshot
    {
        public int StageId { get; init; }
        public int HighestWave { get; init; }
        public DateTime? ClearedAt { get; init; }
    }

    public sealed class ChapterSnapshotResult
    {
        public int Status { get; init; }
        public int MainStage { get; init; }
        public IReadOnlyList<ChapterProgressSnapshot> Progress { get; init; } =
            Array.Empty<ChapterProgressSnapshot>();
        public IReadOnlyList<int> UnlockedStageIds { get; init; } = Array.Empty<int>();
    }

    public sealed class StageStartResult
    {
        public int Status { get; init; }
        public string OperationId { get; init; }
        public long BattleId { get; init; }
        public int StageId { get; init; }
        public int StaminaItemId { get; init; }
        public int StaminaCost { get; init; }
        public long RemainingStamina { get; init; }
        public DateTime ExpiresAt { get; init; }
    }

    public sealed class StageSettleResult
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
        public IReadOnlyDictionary<int, long> Rewards { get; init; } =
            new Dictionary<int, long>();
        public IReadOnlyDictionary<int, long> InventoryChanges { get; init; } =
            new Dictionary<int, long>();
        public ChapterProgressSnapshot Progress { get; init; }
        public IReadOnlyList<int> UnlockedStageIds { get; init; } = Array.Empty<int>();
        public int MainStage { get; init; }
    }

    public sealed class ChapterSweepResult
    {
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public IReadOnlyList<Game.Core.GM_Gem.GemInstanceSnapshot> GemInstances { get; init; }
        public int Status { get; init; }
        public string OperationId { get; init; }
        public int StageId { get; init; }
        public int TicketItemId { get; init; }
        public long RemainingTickets { get; init; }
        public IReadOnlyDictionary<int, long> Rewards { get; init; } =
            new Dictionary<int, long>();
        public IReadOnlyDictionary<int, long> InventoryChanges { get; init; } =
            new Dictionary<int, long>();
    }
}
