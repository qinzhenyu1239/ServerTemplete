using Framework.Core.Serializer;
using Game.Core.GM_Item;
using Game.Core.GM_Config;
using Game.Core.EntityMgr;
using GameServerTests.Gacha;
using Game.Core.GM_Gem;
using Game.Datas.GMEntities;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace GameServerTests.Inventory;

public sealed class InventoryDeltaTests
{
    [Fact]
    public void UnchangedInventoryReusesRowsButStillDetectsUseFlagsAndGemReplacement()
    {
        using var scope = GM_ConfigMgr.Instance.Use(new ConfigSnapshot(0));
        const long id = -992183;
        GM_EntityMgr.Instance.Init();
        var player = GachaMySqlTestEnvironment.AddOnlinePlayer(id, new Dictionary<int,long> { [1] = 5, [2] = 0 });
        try
        {
            player.uGem.isLoaded = true;
            player.uGem.instances = new() { [8] = new() { InstanceUid = 8, ItemId = 10, AffixId = 1 } };
            var manager = GM_ItemMgr.Instance;
            var first = manager.GetInventoryUpdate(id, 0);
            var unchanged = manager.GetInventoryUpdate(id, first.Version);
            Assert.Empty(unchanged.Items);
            Assert.NotEqual(first.Version, unchanged.Version);
            Assert.Same(first.Items, player.InventoryBaseline.Items);
            player.uItem.usedItemIds.Add(1);
            var equipped = manager.GetInventoryUpdate(id, unchanged.Version);
            Assert.True(Assert.Single(equipped.Items).IsOnUse);
            player.uGem.instances[8] = new() { InstanceUid = 8, ItemId = 10, AffixId = 2 };
            var updated = manager.GetInventoryUpdate(id, equipped.Version);
            Assert.Equal(2, Assert.Single(updated.Items).AffixId);
            player.uItem.quantities[2] = 1;
            Assert.Equal(2, Assert.Single(manager.GetInventoryUpdate(id, updated.Version).Items).ItemId);
        }
        finally { GM_EntityMgr.Instance.RemovePlayer(id); }
    }

    private static ResGetPlayerItems Update(GM_PlayerEntity player, long known, params PlayerItemSnapshot[] rows) =>
        ItemModule.MapInventoryResponse(GM_ItemMgr.PublishInventory(player, rows, known, 100, 500));

    private static byte[] Encode(Message message)
    {
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(message, stream, out var error), error);
        return stream.ToArray();
    }

    [Fact]
    public void QueryReadsCommittedOnlineBalancesAndRecoversMissingBaseline()
    {
        const long id = -992181;
        GM_EntityMgr.Instance.Init();
        var player = GachaMySqlTestEnvironment.AddOnlinePlayer(id, new Dictionary<int, long> { [2001] = 8, [2002] = 4 });
        try
        {
            player.uGem.isLoaded = true;
            player.uGem.instances = new();
            player.uGem.slots = new();
            var manager = GM_ItemMgr.Instance;
            var first = manager.GetInventoryUpdate(id, 0);
            Assert.Equal(2, first.Items.Count);
            manager.SyncCommittedQuantities(id, new Dictionary<int, long> { [2001] = 6 });
            var update = manager.GetInventoryUpdate(id, first.Version);
            Assert.Equal(first.Version, update.BaseVersion);
            Assert.Equal(6, Assert.Single(update.Items).Quantity);
            var retry = manager.GetInventoryUpdate(id, first.Version);
            Assert.Equal(0, retry.BaseVersion);
            Assert.Equal(2, retry.Items.Count);
        }
        finally { GM_EntityMgr.Instance.RemovePlayer(id); }
    }

    [Fact]
    public void RecoveryIsPerItemAndTimerChangesAreDeltasEvenAtZero()
    {
        using var scope = GM_ConfigMgr.Instance.Use(new ConfigSnapshot(0));
        const long id = -992182;
        var now = DateTime.UtcNow;
        var daily = now.AddHours(1).TimeOfDay;
        StaminaRecoveryConfiguration Rule(int item, int interval, int cap) => new()
        {
            ItemId = item, RecoverySeconds = interval, NaturalCap = cap, InventoryLimit = 9999,
            DailyResetTime = daily, BusinessUtcOffset = TimeSpan.Zero
        };
        var manager = GM_ItemMgr.Instance;
        manager.ConfigureStamina([Rule(10, 720, 60), Rule(11, 300, 100), Rule(12, 0, 3), Rule(13, 60, 8)]);
        GM_EntityMgr.Instance.Init();
        var counts = new Dictionary<int, long> { [10] = 0, [11] = 8, [12] = 1, [13] = 10 };
        var player = GachaMySqlTestEnvironment.AddOnlinePlayer(id, counts);
        try
        {
            player.uGem.isLoaded = true;
            player.uGem.instances = new();
            player.uGem.slots = new();
            player.uItem.staminaStates = counts.ToDictionary(x => x.Key,
                x => new StaminaSettlementState { Quantity = x.Value, SettledAtUtc = now });
            var full = ItemModule.MapInventoryResponse(manager.GetInventoryUpdate(id, 0));
            using var stream = new MemoryStream(Encode(full));
            Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ResGetPlayerItems), stream, out var msg, out var error), error);
            var rows = Assert.IsType<ResGetPlayerItems>(msg).items.ToDictionary(x => x.itemId);
            long unix = new DateTimeOffset(now).ToUnixTimeSeconds();
            Assert.Equal(0, rows[10].quantity);
            Assert.Equal(unix + 720, rows[10].nextRecoveryTime);
            Assert.Equal(unix + 300, rows[11].nextRecoveryTime);
            Assert.Null(rows[12].nextRecoveryTime);
            Assert.Null(rows[13].nextRecoveryTime);
            Assert.Equal(unix + 3600, full.nextResetTime);
            Assert.DoesNotContain(manager.GetAllItems(id).Items, x => x.ItemId == 10);
            player.uItem.staminaStates[10] = new StaminaSettlementState { Quantity = 0, SettledAtUtc = now.AddSeconds(-5) };
            var change = Assert.Single(manager.GetInventoryUpdate(id, full.version).Items);
            Assert.Equal(10, change.ItemId);
            Assert.Equal(unix + 715, change.NextRecoveryTime);
        }
        finally { GM_EntityMgr.Instance.RemovePlayer(id); }
    }

    [Fact]
    public void ChangedBalancesAndGemDeletionSurviveWireRoundTrip()
    {
        var player = new GM_PlayerEntity();
        var rows = Enumerable.Range(1, 400).Select(id => new PlayerItemSnapshot { ItemId = id, Quantity = 3 }).ToList();
        rows.Add(new PlayerItemSnapshot { ItemId = 7000, InstanceUid = 1, AffixId = 31, Quantity = 1 });
        var full = Update(player, 0, rows.ToArray());
        rows.RemoveAt(400);
        rows[0] = new PlayerItemSnapshot { ItemId = 1, Quantity = 2, IsOnUse = true };
        var delta = Update(player, full.version, rows.ToArray());
        Assert.True(Encode(delta).Length * 10 < Encode(full).Length);
        using var stream = new MemoryStream(Encode(new ResSetEquipment { inventory = delta }));
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ResSetEquipment), stream, out var msg, out var err), err);
        var result = Assert.IsType<ResSetEquipment>(msg).inventory;
        Assert.Equal(full.version, result.baseVersion);
        Assert.True(result.version > result.baseVersion);
        Assert.Equal(500, result.nextResetTime);
        Assert.Equal(2, result.items.Count);
        Assert.Equal(2, result.items.Single(x => x.isOnUse).quantity);
        Assert.Equal(0, result.items.Single(x => x.instanceUid == 1).quantity);
        Assert.Empty(Update(player, result.version, rows.ToArray()).items);
        var missed = Update(player, result.version, rows.ToArray());
        Assert.Equal(0, missed.baseVersion);
        Assert.Equal(400, missed.items.Count);
        Assert.Equal(0, Update(new GM_PlayerEntity(), missed.version, rows.ToArray()).baseVersion);
        Assert.Equal(0, Update(player, 0, rows.ToArray()).baseVersion);
    }

    [Fact]
    public void GemDiffClearsRemovedSlotAndOnlySendsChangedInstances()
    {
        var player = new GM_PlayerEntity();
        var gem = new GemInstanceSnapshot { InstanceUid = 42, ItemId = 7000, AffixId = 33 };
        var state = new GemStateResult { Instances = [gem], Slots = [new GemSlotSnapshot
            { EquipType = 2, SlotIndex = 3, InstanceUid = 42 }] };
        var first = GM_GemMgr.PublishState(player, state, 0);
        var next = GM_GemMgr.PublishState(player, new GemStateResult { Instances = [gem] }, first.Version);
        Assert.Empty(next.Instances);
        Assert.Equal(0, Assert.Single(next.Slots).InstanceUid);
        var removed = GM_GemMgr.PublishState(player, new GemStateResult(), next.Version);
        Assert.Equal(42, Assert.Single(removed.Instances).InstanceUid);
        Assert.Equal(0, removed.Instances[0].ItemId);
        Assert.Equal(0, GM_GemMgr.PublishState(player, state, next.Version).BaseVersion);
    }
}
