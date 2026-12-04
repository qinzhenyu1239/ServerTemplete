using System.Collections.Generic;

namespace Game.Datas.GMEntities
{
    internal sealed class TaskComponent
    {
        internal long[] Periods { get; init; }
        internal long[] ActivityPeriods { get; init; }
        internal Dictionary<(int, long, int), long> Progress { get; init; }
        internal HashSet<(int, long, int)> TaskClaims { get; init; }
        internal HashSet<(int, long, int)> ActivityClaims { get; init; }
    }
}
