using System;
using System.Collections.Generic;
using System.Linq;
using Framework.Core.Idempotency;

namespace Game.Core.GM_ElementalReaction;

public sealed record ElementalReactionQueryResult(int Status, IReadOnlyList<int> UnlockedReactionIds);

// Only NewIds belongs in the persisted battle response. The full list is for the online cache.
internal readonly record struct ReactionUnlocks(int[] NewIds, int[] AllIds)
{
    internal static ReactionUnlocks Unchanged => new(Array.Empty<int>(), null);
}

internal static class ElementalReactionSettlement
{
    internal const int MaxReportedIds = 256;

    // Normalize the report before consulting live configuration so retries survive a config reload.
    internal static int[] Normalize(IReadOnlyList<int> ids) =>
        ids == null || ids.Count is 0 or > MaxReportedIds
            ? Array.Empty<int>()
            : ids.Distinct().OrderBy(id => id).ToArray();

    internal static string AddToHash(string originalHash, IReadOnlyList<int> normalizedIds) =>
        normalizedIds == null || normalizedIds.Count == 0
            ? originalHash
            : OperationRequestHasher.Compute(originalHash, "reactions", string.Join(",", normalizedIds));
}
