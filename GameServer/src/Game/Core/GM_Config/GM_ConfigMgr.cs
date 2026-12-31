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

    internal ConfigSnapshot Live => Volatile.Read(ref current);
    internal object Publication => publication;

    internal void Reload(Action buildModuleConfigurations, Func<Type, string> readCsv = null, long minimumVersion = 1) =>
        Build(buildModuleConfigurations, readCsv, true, null, minimumVersion);

    // Build and validate off the live read path. Only the commit callback may change disk.
    internal ConfigSnapshot Build(Action buildModuleConfigurations, Func<Type, string> readCsv,
        bool publish, Action<ConfigSnapshot> beforeCommit, long minimumVersion = 1, SharedPackage package = null)
    {
        ArgumentNullException.ThrowIfNull(buildModuleConfigurations);
        lock (publication)
        {
            if (building != null) throw new InvalidOperationException("Nested configuration build.");
            var next = new ConfigSnapshot(Math.Max(current.Version + 1, minimumVersion), readCsv,
                package ?? SharedPackage.FromDisk(current.Shared));
            using (Use(next))
            {
                building = next;
                try
                {
                    LoadTables(package == null ? null : current);
                    next.FinishTableLoading();
                    buildModuleConfigurations();
                }
                finally { building = null; }
            }
            beforeCommit?.Invoke(next);
            if (publish) Interlocked.Exchange(ref current, next);
            return next;
        }
    }

    private void LoadTables(ConfigSnapshot serverSource)
    {
        building.LoadServer<BonuesRuleA>(serverSource);
        building.LoadServer<ExchangeTrading>(serverSource);
        building.LoadServer<OrderTrading>(serverSource);
        building.LoadServer<LogicServerInst>(serverSource);
        if (current.HasTable<GatewayConfig>()) building.LoadServer<GatewayConfig>(serverSource);
        building.LoadServer<BuffAConfig>(serverSource);
        building.LoadShared<BaseInventory>(current);
        building.LoadShared<LevelRole>(current);
        building.LoadShared<ResonanceLv>(current);
        building.LoadServer<CharactorConfig>(serverSource);
        building.LoadShared<Character>(current);
        building.LoadServer<GachaPoolConfig>(serverSource);
        building.LoadServer<GachaPoolRewardConfig>(serverSource);
        building.LoadShared<Item>(current);
        building.LoadShared<Equip>(current);
        building.LoadShared<PhysicalPower>(current);
        building.LoadShared<Activity>(current);
        building.LoadShared<Activity_Data>(current);
        building.LoadShared<SevenIntegral>(current);
        building.LoadShared<Mission>(current);
        building.LoadShared<AchievementConfig>(current);
        building.LoadShared<GemID>(current);
        building.LoadShared<Shop>(current);
        building.LoadShared<ChapterOverall>(current);
        building.LoadShared<FeatureUnlock>(current);
        building.LoadShared<Stagedrop>(current);
        building.LoadShared<Sweepdrop>(current);
        building.LoadShared<Dropgroup>(current);
        building.LoadShared<Dropbase>(current);
        building.LoadServer<StarLevel>(serverSource);
        building.LoadServer<MapConfig>(serverSource);
        building.LoadServer<MedicineGoods>(serverSource);
        building.LoadServer<SkillAConfig>(serverSource);
        building.LoadServer<SkillBConfig>(serverSource);
        building.LoadShared<SkillUpgrade>(current);
        building.LoadServer<WeaponGoods>(serverSource);
        building.LoadServer<WearGoods>(serverSource);
        building.LoadServer<ZoneConfig>(serverSource);
        building.LoadShared<SignReward>(current);
        building.LoadShared<TotalSignIn>(current);
        building.LoadShared<ReturnReward>(current);
        building.LoadShared<RankReward>(current);
        building.LoadShared<TowerSeason>(current);
        building.LoadShared<TalentTree>(current);
        building.LoadShared<MonsterAtlas>(current);
        building.LoadShared<ElementalReaction>(current);
        building.LoadServer<EnemyStageData>(serverSource);
        building.LoadShared<Monster>(current);
        building.LoadShared<Trap>(current);
        building.LoadShared<TrapGrid>(current);
        building.LoadServer<HttpServerZone>(serverSource);
        building.LoadServer<ServerDirectConnConfig>(serverSource);
    }
}
