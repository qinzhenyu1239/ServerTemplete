using System;
using System.Collections.Generic;
using Framework.Core.Idempotency;

namespace Game.Core.GM_Return;

internal sealed record ReturnItem(int ItemId, long Quantity);
internal sealed record ReturnLoginResult(long ReturnId, bool StartedNow, IReadOnlyList<ReturnItem> Rewards = null)
{
    internal bool Pending => Rewards is { Count: > 0 };
}

// Keep the ordered preview and the actual grant together for the lifetime of this return.
internal sealed record ReturnReceipt(string OperationId, IReadOnlyDictionary<int, long> Rewards,
    IReadOnlyDictionary<int, long> Overflow);
internal sealed record ReturnSnapshot(IReadOnlyList<ReturnItem> Items, ReturnReceipt Receipt = null);
internal sealed record ReturnClaimResult(Respones Status, ReturnReceipt Receipt = null);

// Projection of the row locked by both login and claim. No mutable online copy is needed.
internal sealed class ReturnRow
{
    public uint Version { get; set; }
    public DateTime LastLoginAt { get; set; }
    public long ReturnId { get; set; }
    public bool IsClaimed { get; set; }
    public string RewardJson { get; set; }

    internal ReturnSnapshot ReadSnapshot()
    {
        var snapshot = EconomicOperationPersistence.Deserialize<ReturnSnapshot>(RewardJson);
        if (snapshot.Items is not { Count: > 0 } || IsClaimed != (snapshot.Receipt != null))
            throw new InvalidOperationException("Inconsistent return reward snapshot.");
        return snapshot;
    }
}
