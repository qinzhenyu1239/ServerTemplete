using Framework.Core.Concurrency;
using Game.Core.EntityMgr;
using Game.Datas.GMEntities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Game.Core.GM_Item;

public sealed partial class GM_ItemMgr
{
    // A version identifies a published view, not a DB transaction or a config version.
    private static long revision;

    internal ItemInventoryResult GetInventoryUpdate(long playerId, long knownVersion)
    {
        using var lease = PlayerOperationLock.Acquire(playerId);
        using (lease.Enter()) return GetInventoryUpdateLocked(playerId, knownVersion);
    }

    internal bool InventoryMatches(long playerId, long version)
    {
        using var lease = PlayerOperationLock.Acquire(playerId);
        using (lease.Enter())
        {
            var baseline = GM_EntityMgr.Instance.Get(playerId)?.InventoryBaseline;
            if (version <= 0 || baseline?.Version != version) return false;
            var delta = GetInventoryUpdateLocked(playerId, version, probe: true);
            return delta.Status == ItemInventoryStatus.Success && delta.BaseVersion == version &&
                delta.Items.Count == 0 && delta.NextResetTime == baseline.NextResetTime;
        }
    }

    private ItemInventoryResult GetInventoryUpdateLocked(long playerId, long knownVersion, bool probe = false)
    {
        var current = GetAllItemsLocked(playerId, includeTimers: true);
        var player = GM_EntityMgr.Instance.Get(playerId);
        if (current.Status != ItemInventoryStatus.Success || player == null) return current;
        var now = DateTime.UtcNow;
        long reset = 0;
        foreach (var config in staminaConfigurations.Values)
        {
            var time = (now + config.BusinessUtcOffset).Date + config.DailyResetTime - config.BusinessUtcOffset;
            if (time <= now) time = time.AddDays(1);
            if (reset == 0 || Unix(time) < reset) reset = Unix(time);
        }
        return PublishInventory(player, current.Items, knownVersion, Unix(now), reset, probe);
    }

    internal static long RecoveryDeadline(StaminaRecoveryConfiguration config, StaminaSettlementState state)
    {
        if (config.RecoverySeconds <= 0 || state.Quantity >= config.NaturalCap ||
            state.SettledAtUtc is not DateTime cursor) return 0;
        return Unix(cursor.AddSeconds(config.RecoverySeconds));
    }

    private static long Unix(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeSeconds();

    internal static ItemInventoryResult PublishInventory(GM_PlayerEntity player,
        IReadOnlyList<PlayerItemSnapshot> items, long knownVersion, long now, long reset, bool probe = false)
    {
        var previous = player.InventoryBaseline;
        long version = probe ? knownVersion : Interlocked.Increment(ref revision);
        ItemInventoryResult View(long from, IReadOnlyList<PlayerItemSnapshot> rows) => new()
        {
            Status = ItemInventoryStatus.Success, Items = rows, BaseVersion = from, Version = version,
            ServerTime = now, NextResetTime = reset
        };
        var full = View(0, items);
        if (!probe) player.InventoryBaseline = full;
        if (knownVersion <= 0 || previous?.Version != knownVersion) return full;

        if (ReferenceEquals(previous.Items, items)) return View(knownVersion, Array.Empty<PlayerItemSnapshot>());
        static long Key(PlayerItemSnapshot row) => row.InstanceUid > 0 ? row.InstanceUid : -(long)row.ItemId;
        static bool Same(PlayerItemSnapshot a, PlayerItemSnapshot b) =>
            a.InstanceUid == b.InstanceUid && a.ItemId == b.ItemId && a.AffixId == b.AffixId &&
            a.Quantity == b.Quantity && a.IsOnUse == b.IsOnUse && a.NextRecoveryTime == b.NextRecoveryTime;
        if (previous.Items.Count == items.Count)
        {
            int index = 0;
            while (index < items.Count && Same(previous.Items[index], items[index])) index++;
            if (index == items.Count) return View(knownVersion, Array.Empty<PlayerItemSnapshot>());
        }
        var remaining = previous.Items.ToDictionary(Key);
        var changes = new List<PlayerItemSnapshot>();
        foreach (var row in items)
            if (!remaining.Remove(Key(row), out var old) || !Same(old, row))
                changes.Add(row);
        foreach (var old in remaining.Values)
            changes.Add(new PlayerItemSnapshot { ItemId = old.ItemId, InstanceUid = old.InstanceUid,
                AffixId = old.AffixId, Quantity = 0 });
        return View(knownVersion, changes);
    }
}
