using System;
using System.Collections.Generic;
using Game.Core.GM_Gem;

namespace Game.Core.GM_AFK;

internal sealed record AFKInfoResult(Respones Status, AFKState State = null, DateTime Now = default,
    bool StartedNow = false);

// Only the outcome of this claim is replayed. Inventory versions and the running timer
// are obtained from the current session, even when the claim was made before a reconnect.
internal sealed record AFKClaimResult(Respones Status, IReadOnlyDictionary<int, long> Rewards = null,
    IReadOnlyDictionary<int, long> Overflow = null, IReadOnlyList<GemInstanceSnapshot> GemInstances = null);
