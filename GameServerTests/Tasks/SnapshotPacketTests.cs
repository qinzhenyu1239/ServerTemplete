using Framework.Core.Serializer;
using Game.Core.GM_Config;
using Game.Core.GM_Gem;
using Game.Core.GM_Shop;
using Game.Core.GM_Task;
using Game.Core.GM_Trap;
using Game.Datas.Messages;
using Game.Entries.Modules;
using Xunit.Abstractions;

namespace GameServerTests.Tasks;

public sealed class SnapshotPacketTests(ITestOutputHelper output)
{
    private static byte[] Pack(Message message)
    {
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(message, stream, out var error), error);
        return stream.ToArray();
    }

    private static T Read<T>(byte[] bytes) where T : Message
    {
        using var stream = new MemoryStream(bytes);
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(T), stream, out var result, out var error), error);
        return Assert.IsType<T>(result);
    }

    [Fact]
    public void LegacyClientsDoNotOptIn()
    {
        Assert.False(Read<ReqGetActivityProgress>([]).compact);
        Assert.False(Read<ReqGetShopList>([]).compact);
        Assert.False(Read<ReqGetTraps>([]).compact);
        Assert.Equal(0, Read<ReqGetGemState>([]).gemStamp);
        Assert.True(Read<ReqGetTaskProgress>([24, 1]).compact);
        Assert.True(Read<ReqGetTraps>([8, 1]).compact);
        Assert.True(Read<ReqGetShopList>([16, 1]).compact);
        Assert.True(Read<ReqGetActivityProgress>([24, 1]).compact);
    }

    [Fact]
    public void ActivityReusesOnlyMatchingProgressAndKeepsClaims()
    {
        var config = GM_ConfigMgr.Instance.Build(TaskModule.Instance.Init, null, false, null).Tasks;
        var utc = new DateTime(2026, 12, 21, 3, 0, 0, DateTimeKind.Utc);
        var active = config.SelectActivities(utc, utc.AddDays(-3), 100)
            .Select(a => new GM_TaskMgr.ActiveActivity(a, 4, TaskConfiguration.CycleStart(a.Cycle, utc))).ToArray();
        var tasks = active.SelectMany(a => config.Tasks.Where(t => a.Activity.Days.ContainsKey(t.Id))
            .Select(t => new TaskProgressView(t, a.Activity.Id, a.Cycle, a.Activity.Days[t.Id], 0,
                a.Activity.Days[t.Id] > 4 ? 1 : 2))).ToArray();
        Assert.NotEmpty(tasks);
        var balances = active.SelectMany(a => a.Activity.Rewards).Select(r => r.ItemId).Distinct().ToDictionary(id => id, _ => 50L);
        var first = active.First(a => a.Activity.Rewards.Count > 0);
        var claim = (first.Activity.Type, (long)first.Activity.Id, first.Cycle, first.Activity.Rewards[0].Id);
        var original = GM_TaskMgr.MapActivities(active, tasks, balances, new() { claim }, false, 0);
        var other = GM_TaskMgr.MapActivities(active, tasks, balances, new() { claim }, false, 0);
        foreach (var (a, b) in original.Zip(other))
        {
            var configured = active.Single(v => v.Activity.Id == a.activityId).Activity;
            Assert.Equal(configured.Rewards.Count, a.rewards.Count);
            foreach (var (reward, copy) in a.rewards.Zip(b.rewards))
            {
                var expected = configured.Rewards.Single(r => r.Id == reward.rewardId).Rewards.OrderBy(x => x.Key);
                Assert.Equal(expected.Select(x => (x.Key, x.Value)), reward.rewards.Select(x => (x.itemId, x.quantity)));
                Assert.NotSame(reward.rewards, copy.rewards);
                foreach (var (item, otherItem) in reward.rewards.Zip(copy.rewards)) Assert.NotSame(item, otherItem);
            }
        }
        byte[] Query(bool compact, long stamp) => Pack(new ResGetActivityProgress
        {
            status = 1, activities = GM_TaskMgr.MapActivities(active, tasks, balances, [claim], compact, stamp)
        });
        long stamp = GM_TaskMgr.ActivityTaskStamp(tasks);
        var legacy = Query(false, stamp);
        var hit = Query(true, stamp);
        var miss = Query(true, 0);
        var full = Read<ResGetActivityProgress>(legacy).activities;
        var cached = Read<ResGetActivityProgress>(hit).activities;
        Assert.All(cached, a => { Assert.True(a.reuseTasks && a.localRewards); Assert.Empty(a.tasks); Assert.Empty(a.groups); });
        Assert.Equal(full.SelectMany(a => a.rewards).Select(r => (r.rewardId, r.points, r.state)),
            cached.SelectMany(a => a.rewards).Select(r => (r.rewardId, r.points, r.state)));
        Assert.Equal(tasks.Length, Read<ResGetActivityProgress>(miss).activities.SelectMany(a => a.groups).Sum(g => g.entries.Count));
        tasks[0] = tasks[0] with { Progress = 1 };
        Assert.DoesNotContain(Read<ResGetActivityProgress>(Query(true, stamp)).activities, a => a.reuseTasks);
        Assert.True(hit.Length < miss.Length && miss.Length < legacy.Length);
        output.WriteLine($"173 ({tasks.Length} tasks): {legacy.Length} -> {hit.Length}, miss {miss.Length}");
    }

    [Fact]
    public void StampChangesOnClaimCycleOrSlotChange()
    {
        var stamp = SnapshotStamp.Tasks([(1, 2, 3, 4, 5, 2)]);
        Assert.NotEqual(stamp, SnapshotStamp.Tasks([(1, 2, 3, 4, 5, 3)]));
        Assert.NotEqual(stamp, SnapshotStamp.Tasks([(1, 3, 3, 4, 5, 2)]));
        Assert.NotEqual(SnapshotStamp.Gems([(1, 2, 3, 4, 5, true)]), SnapshotStamp.Gems([(1, 2, 3, 4, 5, false)]));
    }

    [Fact]
    public void GemBaselineMismatchAndDeltasNeverDropInstances()
    {
        var gems = Enumerable.Range(1, 160).Select(i => new GemInstanceSnapshot
            { InstanceUid = 1800000000000L + i, ItemId = 30001, AffixId = i, EquipType = 1, Rarity = 2, IsOnUse = i == 1 }).ToArray();
        var state = new GemStateResult { Status = GemStatus.Success, Version = 25, Instances = gems,
            Slots = [new GemSlotSnapshot { EquipType = 1, SlotIndex = 0, InstanceUid = gems[0].InstanceUid }] };
        long stamp = SnapshotStamp.Gems(gems.Select(g => (g.InstanceUid, g.ItemId, g.AffixId, g.EquipType, g.Rarity, g.IsOnUse)));
        var full = Pack(GemModule.MapState(state));
        var hit = Pack(GemModule.MapState(state, stamp));
        var response = Read<ResGetGemState>(hit);
        Assert.True(response.reuseGems);
        Assert.Empty(response.gems);
        Assert.Equal(gems[0].InstanceUid, Assert.Single(response.slots).instanceUid);
        Assert.Equal(25, response.version);
        Assert.Equal(full, Pack(GemModule.MapState(state, stamp ^ 2)));
        Assert.False(GemModule.MapState(new GemStateResult { Status = GemStatus.Success, BaseVersion = 24,
            Version = 25, Instances = gems }, stamp).reuseGems);
        Assert.True(hit.Length < full.Length);
        output.WriteLine($"143 ({gems.Length} gems): {full.Length} -> {hit.Length}");
    }

    [Fact]
    public void SharedTableSnapshotsKeepDynamicFields()
    {
        var config = GM_ConfigMgr.Instance.Build(() => { ShopModule.Instance.Init(); TrapModule.Instance.Init(); }, null, false, null);
        var traps = new TrapQueryResult(TrapStatus.Success, config.Traps.TrapIds
            .Select(id => config.Traps.Describe(id, 0, (_, _) => false)).ToArray());
        var full = Pack(TrapModule.MapTraps(traps, false));
        var compact = Pack(TrapModule.MapTraps(traps, true));
        Assert.Equal(traps.Traps.Select(t => (t.TrapId, t.Level, t.ChapterMet)),
            Read<ResGetTraps>(compact).states.SelectMany(t => t.trapIds.Select(id => (id, t.level, t.chapterMet))).OrderBy(t => t.id));
        Assert.True(compact.Length < full.Length);
        output.WriteLine($"183 ({traps.Traps.Length} traps): {full.Length} -> {compact.Length}");
        var products = config.Products.Values.Select(d => new ShopProductSnapshot
            { Definition = d, PeriodPurchased = 1, LifetimePurchased = 2, RemainingCount = d.ProductId % 2 == 0 ? -1 : 0 }).ToArray();
        byte[] Shop(bool small) => Pack(new ResGetShopList { status = 1,
            shops = products.GroupBy(x => x.Definition.ShopType).Select(g => new ShopSectionMessage
            {
                shopType = g.Key, products = small ? new() : g.Select(ShopModule.MapProduct).ToList(),
                states = small ? g.Select(ShopModule.MapState).ToList() : new()
            }).ToList() });
        full = Shop(false);
        compact = Shop(true);
        Assert.Equal(Read<ResGetShopList>(full).shops.SelectMany(s => s.products)
                .Select(x => (x.productId, x.actualCost, x.periodPurchased, x.lifetimePurchased, x.remainingCount)),
            Read<ResGetShopList>(compact).shops.SelectMany(s => s.states)
                .Select(x => (x.productId, x.actualCost, x.periodPurchased, x.lifetimePurchased, x.remainingCount ?? -1)));
        Assert.True(compact.Length < full.Length);
        output.WriteLine($"139 ({products.Length} products): {full.Length} -> {compact.Length}");
    }
}
