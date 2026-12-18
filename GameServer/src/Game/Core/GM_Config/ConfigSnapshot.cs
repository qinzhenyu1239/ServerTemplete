using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Framework.Core.Utils;
using Game.Datas.Excels;
using Game.Core.GM_Chapter;
using Game.Core.GM_CharacterStarUp;
using Game.Core.GM_Equipment;
using Game.Core.GM_Gacha;
using Game.Core.GM_Gem;
using Game.Core.GM_Item;
using Game.Core.GM_MonsterAtlas;
using Game.Core.GM_Resonance;
using Game.Core.GM_Shop;
using Game.Core.GM_SignIn;
using Game.Core.GM_SkillUpgrade;
using Game.Core.GM_Talent;
using Game.Core.GM_Task;
using Game.Core.GM_Tower;
using Game.Core.GM_Trap;

namespace Game.Core.GM_Config;

/// <summary>Rows, indexes and validated definitions owned by one configuration generation.</summary>
public sealed class ConfigSnapshot
{
    private readonly ConcurrentDictionary<Type, Lazy<Dictionary<string, object>>> tables = new();
    private readonly ConcurrentDictionary<Type, object> lists = new();
    private Func<Type, string> readCsv;

    internal ConfigSnapshot(long version, Func<Type, string> readCsv = null)
    {
        Version = version;
        this.readCsv = readCsv ?? (type => File.ReadAllText(Path.Combine("Configs", "Csvs", type.Name + ".csv")));
        ResonanceThresholds = new(() => GM_ResonanceMgr.LoadThresholds(GetAll<ResonanceLv>()));
        SkillsById = new(() => Group(GetAll<SkillUpgrade>(), row => row.SkillID, row => row.Level));
        TrapsById = new(() => Group(GetAll<Trap>(), row => row.TrapID, row => row.Level));
        TalentNames = new(() => GetAll<TalentTree>().ToDictionary(row => (int.Parse(row.Season), int.Parse(row.TalentID)), row => row.Name));
        AtlasNames = new(() => GetAll<MonsterAtlas>().ToDictionary(row => int.Parse(row.ID), row => row.Name_cn));
    }

    internal ConfigSnapshot(Type type, Dictionary<string, object> rows) : this(0)
    {
        tables[type] = new Lazy<Dictionary<string, object>>(() => rows);
    }

    internal void Seal()
    {
        // Validate secondary keys before publication and release any captured upload buffers.
        _ = SkillsById.Value;
        _ = TrapsById.Value;
        _ = TalentNames.Value;
        _ = AtlasNames.Value;
        readCsv = type => throw new InvalidOperationException($"Table {type.Name} was not loaded during the configuration build.");
    }

    internal bool HasTable<T>() => tables.ContainsKey(typeof(T));
    public long Version { get; }
    private Dictionary<string, object> Table(Type type) =>
        tables.GetOrAdd(type, static (key, snapshot) =>
            new Lazy<Dictionary<string, object>>(() => ExcelUtils.Parse(key, snapshot.readCsv(key))), this).Value;

    public object Get(Type type, string id) => Table(type).GetValueOrDefault(id);
    public T Get<T>(string id) => (T)Get(typeof(T), id);
    public T Get<T>(int id) => Get<T>(id.ToString(CultureInfo.InvariantCulture));
    public IReadOnlyList<T> GetAll<T>() => (IReadOnlyList<T>)lists.GetOrAdd(typeof(T),
        static (type, snapshot) => Array.AsReadOnly(snapshot.Table(type).Values.Cast<T>().ToArray()), this);

    private static IReadOnlyDictionary<int, IReadOnlyList<T>> Group<T>(IEnumerable<T> rows, Func<T, string> key, Func<T, string> level) =>
        rows.GroupBy(row => int.Parse(key(row), CultureInfo.InvariantCulture))
            .ToDictionary(g => g.Key, g => (IReadOnlyList<T>)Array.AsReadOnly(g.OrderBy(row => int.Parse(level(row), CultureInfo.InvariantCulture)).ToArray()));

    internal Lazy<long[]> ResonanceThresholds { get; }
    internal Lazy<IReadOnlyDictionary<int, IReadOnlyList<SkillUpgrade>>> SkillsById { get; }
    internal Lazy<IReadOnlyDictionary<int, IReadOnlyList<Trap>>> TrapsById { get; }
    internal Lazy<Dictionary<(int, int), string>> TalentNames { get; }
    internal Lazy<Dictionary<int, string>> AtlasNames { get; }

    public IReadOnlyList<T> GetGroup<T>(int id)
    {
        object rows = typeof(T) == typeof(SkillUpgrade) ? SkillsById.Value.GetValueOrDefault(id)
            : typeof(T) == typeof(Trap) ? TrapsById.Value.GetValueOrDefault(id)
            : throw new NotSupportedException($"No group index for {typeof(T).Name}.");
        return (IReadOnlyList<T>)rows ?? Array.Empty<T>();
    }

    public T Get<T>(int id, int level)
    {
        // SkillUpgradeConfiguration and TrapConfiguration validate consecutive levels starting at one.
        var group = GetGroup<T>(id);
        return level > 0 && level <= group.Count ? group[level - 1] : default;
    }

    internal TaskConfiguration Tasks { get; set; }
    internal ItemUseConfiguration ItemUse { get; set; }
    internal IReadOnlyDictionary<int, StaminaRecoveryConfiguration> Stamina { get; set; } = new Dictionary<int, StaminaRecoveryConfiguration>();
    internal IReadOnlyDictionary<int, int> ActivityPointCycles { get; set; } = new Dictionary<int, int>();
    internal ChapterConfiguration Chapters { get; set; }
    internal TowerConfiguration Tower { get; set; }
    internal TalentConfiguration Talents { get; set; }
    internal Func<DateTime, int?> CurrentSeason { get; set; }
    internal TrapConfiguration Traps { get; set; }
    internal TrapLayoutConfiguration TrapLayout { get; set; }
    internal SkillUpgradeConfiguration SkillUpgrades { get; set; }
    internal MonsterAtlasConfiguration MonsterAtlas { get; set; }
    internal IReadOnlyDictionary<int, GemAffixDefinition> Affixes { get; set; } = new Dictionary<int, GemAffixDefinition>();
    internal IReadOnlyDictionary<(int EquipType, int Rarity), GemAffixDefinition[]> AffixPools { get; set; } = new Dictionary<(int, int), GemAffixDefinition[]>();
    internal IReadOnlyDictionary<(int EquipType, int Rarity), Item> GemItems { get; set; } = new Dictionary<(int, int), Item>();
    internal IReadOnlyDictionary<int, IReadOnlyDictionary<int, DailySignInDefinition>> SignDays { get; set; } = new Dictionary<int, IReadOnlyDictionary<int, DailySignInDefinition>>();
    internal IReadOnlyDictionary<int, TotalSignInDefinition> SignMilestones { get; set; } = new Dictionary<int, TotalSignInDefinition>();
    internal bool LegacySignTemplates { get; set; }
    internal long[] BaseThresholds { get; set; } = Array.Empty<long>();
    internal IReadOnlyDictionary<int, ShopProductDefinition> Products { get; set; } = new Dictionary<int, ShopProductDefinition>();
    internal IReadOnlyDictionary<int, GachaPoolDefinition> GachaPools { get; set; }
    internal IReadOnlyDictionary<int, EquipmentDecomposeDefinition> Decomposition { get; set; } = new Dictionary<int, EquipmentDecomposeDefinition>();
    internal IReadOnlyDictionary<int, CharacterStarUpDefinition> StarUp { get; set; }
    internal string ServerZones { get; set; }
    internal string DirectConnections { get; set; }
    internal IReadOnlyDictionary<int, string> NotificationUrls { get; set; } = new Dictionary<int, string>();
}
