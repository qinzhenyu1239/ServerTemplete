using System;
using System.Collections.Generic;
using System.Configuration;
using System.Threading;
using Game.Datas.Excels;

namespace Game.Core.GM_Config;

public sealed class GM_ConfigMgr
{
    public static GM_ConfigMgr Instance { get; } = new();
    private GM_ConfigMgr() { }

    private readonly object publication = new();
    private readonly AsyncLocal<ConfigSnapshot> pinned = new();
    private ConfigSnapshot current = new(0);
    public ConfigSnapshot Current => pinned.Value ?? Volatile.Read(ref current);
    internal ConfigSnapshot Writable
    {
        get
        {
            var snapshot = Current;
            return snapshot.Version == 0 || building == snapshot
                ? snapshot : throw new InvalidOperationException("Published configuration cannot be changed.");
        }
    }
    [ThreadStatic] private static ConfigSnapshot building;

    public bool UseRedis { get; private set; }
    public T Get<T>(string id) => Current.Get<T>(id);
    public T Get<T>(int id) => Current.Get<T>(id);
    public object Get(Type type, string id) => Current.Get(type, id);
    public IReadOnlyList<T> GetAll<T>() => Current.GetAll<T>();
    public IReadOnlyList<T> GetGroup<T>(int id) => Current.GetGroup<T>(id);
    public T Get<T>(int id, int level) => Current.Get<T>(id, level);

    internal IDisposable Pin() => Use(Current);

    internal IDisposable Use(ConfigSnapshot snapshot)
    {
        var scope = new Scope(pinned, pinned.Value);
        pinned.Value = snapshot;
        return scope;
    }

    private sealed class Scope(AsyncLocal<ConfigSnapshot> slot, ConfigSnapshot previous) : IDisposable
    {
        public void Dispose() => slot.Value = previous;
    }

    internal void Init()
    {
        UseRedis = bool.Parse(ConfigurationManager.AppSettings["useRedis"]);
    }

    // Construct the full candidate off the live read path. No DB writes, network calls or timers here.
    internal void Reload(Action buildModuleConfigurations, Func<Type, string> readCsv = null)
    {
        ArgumentNullException.ThrowIfNull(buildModuleConfigurations);
        lock (publication)
        {
            if (building != null) throw new InvalidOperationException("Nested configuration build.");
            var next = new ConfigSnapshot(current.Version + 1, readCsv);
            using (Use(next))
            {
                building = next;
                try
                {
                    LoadTables();
                    buildModuleConfigurations();
                    next.Seal();
                }
                finally { building = null; }
            }
            Interlocked.Exchange(ref current, next);
        }
    }

    private void LoadTables()
    {
        _ = GetAll<BonuesRuleA>();
        _ = GetAll<ExchangeTrading>();
        _ = GetAll<OrderTrading>();
        _ = GetAll<LogicServerInst>();
        if (current.HasTable<GatewayConfig>()) _ = GetAll<GatewayConfig>();
        _ = GetAll<BuffAConfig>();
        _ = GetAll<BaseInventory>();
        _ = GetAll<CharactorConfig>();
        _ = GetAll<Character>();
        _ = GetAll<GachaPoolConfig>();
        _ = GetAll<GachaPoolRewardConfig>();
        _ = GetAll<Item>();
        _ = GetAll<Mission>();
        _ = GetAll<AchievementConfig>();
        _ = GetAll<GemID>();
        _ = GetAll<Shop>();
        _ = GetAll<ChapterOverall>();
        _ = GetAll<Stagedrop>();
        _ = GetAll<Sweepdrop>();
        _ = GetAll<Dropgroup>();
        _ = GetAll<Dropbase>();
        _ = GetAll<StarLevel>();
        _ = GetAll<MapConfig>();
        _ = GetAll<MedicineGoods>();
        _ = GetAll<SkillAConfig>();
        _ = GetAll<SkillBConfig>();
        _ = GetAll<SkillUpgrade>();
        _ = GetAll<WeaponGoods>();
        _ = GetAll<WearGoods>();
        _ = GetAll<ZoneConfig>();
        _ = GetAll<RedDotConfig>();
        _ = GetAll<SignReward>();
        _ = GetAll<TotalSignIn>();
        _ = GetAll<RankReward>();
    }
}
