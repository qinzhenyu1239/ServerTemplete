using System;
using System.Collections.Generic;

namespace Game.Core.GM_Talent
{
    public enum TalentStatus
    {
        Success,
        Invalid,
        SeasonClosed,
        ConfigError,
        RuleMismatch,
        PointNotEnough,
        VersionConflict,
        Conflict,
        Failed
    }

    public sealed class TalentNodeDefinition
    {
        public int SeasonId { get; init; }
        internal string Name { get; init; }
        public int TreeType { get; init; }
        public int TreeId { get; init; }
        public int TalentType { get; init; }
        public int Floor { get; init; }
        public int TalentId { get; init; }
        public int PointCost { get; init; }
        public int MaxLevel { get; init; }
        public IReadOnlyList<int> Children { get; init; } = Array.Empty<int>();
        public IReadOnlyList<int> Parents { get; init; } = Array.Empty<int>();
        public bool IsMajor => TalentType == 2;
    }

    public sealed class TalentNodeSnapshot
    {
        public int TreeType { get; init; }
        public int TreeId { get; init; }
        public int TalentId { get; init; }
        public int Level { get; init; }
    }

    public sealed class TalentSnapshot
    {
        public int SeasonId { get; init; }
        public long Revision { get; init; }
        public int TalentPointItemId { get; init; }
        public long TalentPointBalance { get; init; }
        public IReadOnlyList<TalentNodeSnapshot> Nodes { get; init; } = Array.Empty<TalentNodeSnapshot>();
    }

    public sealed class TalentQueryResult
    {
        public TalentStatus Status { get; init; }
        public TalentSnapshot Snapshot { get; init; }
    }

    public sealed class TalentSaveCommand
    {
        public long PlayerId { get; init; }
        public string OperationId { get; init; }
        public int SeasonId { get; init; }
        public long ExpectedRevision { get; init; }
        public IReadOnlyList<TalentNodeSnapshot> Nodes { get; init; } = Array.Empty<TalentNodeSnapshot>();
    }

    public sealed class TalentSaveResult
    {
        public TalentStatus Status { get; init; }
        public string OperationId { get; init; }
        public TalentSnapshot Snapshot { get; init; }
    }
}
