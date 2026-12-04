using System.Collections.Generic;

namespace Game.Datas.GMEntities
{
    internal sealed class TaskComponent
    {
        internal (long Period, long Cycle)[] Periods { get; init; }
        internal (long Period, long Cycle)[] ActivityPeriods { get; init; }
        internal Dictionary<(int, long, long, int), long> Progress { get; init; }
        internal HashSet<(int, long, long, int)> TaskClaims { get; init; }
        internal HashSet<(int, long, long, int)> ActivityClaims { get; init; }
    }
}
