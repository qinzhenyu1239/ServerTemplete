using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Framework.Core.Utils;
using Game.Datas.Excels;
using Game.Core.GM_Chapter;
using Game.Core.GM_AFK;
using Game.Core.GM_CharacterStarUp;
using Game.Core.GM_Equipment;
using Game.Core.GM_Gacha;
using Game.Core.GM_Gem;
using Game.Core.GM_Item;
using Game.Core.GM_MonsterAtlas;
using Game.Core.GM_Return;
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
    private readonly Dictionary<Type, object> groups = new();
    internal SharedPackage Shared { get; }
    public string SharedVersion => Shared?.Version;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        IncludeFields = true, PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
        Converters = { new LubanIntConverter() }
    };

    // Existing Item fields represent Luban booleans as 0/1.
    private sealed class LubanIntConverter : JsonConverter<int>
    {
        public override int Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType switch
            {
                JsonTokenType.True => 1,
                JsonTokenType.False => 0,
                JsonTokenType.String => reader.GetString() is { Length: > 0 } text ? int.Parse(text, CultureInfo.InvariantCulture) : 0,
                _ => reader.GetInt32()
            };
        public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) =>
            writer.WriteNumberValue(value);
    }

    internal void LoadServer<T>(ConfigSnapshot previous)
    {
        if (previous != null && previous.tables.TryGetValue(typeof(T), out var table))
        {
            tables[typeof(T)] = table;
            if (previous.lists.TryGetValue(typeof(T), out var list)) lists[typeof(T)] = list;
        }
        _ = GetAll<T>();
    }

    internal void LoadShared<T>(ConfigSnapshot previous)
    {
        var type = typeof(T);
        string name = type.Name.ToLowerInvariant() + ".json";
        if (!Shared.Files.TryGetValue(name, out var data)) throw new InvalidDataException($"缺少公共配置 {name}");
        if (previous.Shared?.Hashes.GetValueOrDefault(name) == Shared.Hashes[name] &&
            previous.tables.TryGetValue(type, out var cached))
        {
            tables[type] = cached;
            if (previous.lists.TryGetValue(type, out var list)) lists[type] = list;
            return;
        }
        try
        {
            var members = type.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                .Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // Keep previously populated server columns mandatory when a client adds new ones.
            if (Shared.Counts[name] > 0 && previous.Shared?.CommonColumns.TryGetValue(name, out var prior) == true)
                foreach (var field in prior)
                    if (members.Contains(field) && !Shared.CommonColumns[name].Contains(field))
                        throw new InvalidDataException($"{name} 缺少已有字段 {field}");
            var extra = Shared.Columns[name].Where(field => !members.Contains(field)).ToArray();
            if (extra.Length > 0)
                NLog.LogManager.GetCurrentClassLogger().Warn($"{name} 未映射字段已忽略: {string.Join(", ", extra)}");
            var rows = JsonSerializer.Deserialize<Dictionary<string,T>>(data, JsonOptions);
            var id = type.GetField("ID") ?? type.GetField("id") ?? throw new InvalidDataException($"{name} 缺少 ID 字段");
            var result = new Dictionary<string,object>(rows.Count);
            foreach (var pair in rows)
            {
                if (Convert.ToString(id.GetValue(pair.Value), CultureInfo.InvariantCulture) != pair.Key)
                    throw new InvalidDataException($"{name} 主键与 ID 不一致 {pair.Key}");
                result.Add(pair.Key, pair.Value);
            }
            tables[type] = new Lazy<Dictionary<string, object>>(() => result);
            _ = GetAll<T>();
        }
        catch (Exception error) when (error is JsonException or FormatException or OverflowException)
        {
            throw new InvalidDataException($"{name}: {error.Message}", error);
        }
    }

    private Func<Type, string> readCsv;
    private Dictionary<string, object> ParseTable(Type type)
    {
        string text = readCsv(type);
        return ExcelUtils.Parse(type, text);
    }

    internal ConfigSnapshot(long version, Func<Type, string> readCsv = null, SharedPackage shared = null)
    {
        Version = version;
        Shared = shared;
        this.readCsv = readCsv ?? (type => File.ReadAllText(Path.Combine("Configs", "Csvs", type.Name + ".csv")));
    }

    internal ConfigSnapshot(Type type, Dictionary<string, object> rows) : this(0)
    {
        tables[type] = new Lazy<Dictionary<string, object>>(() => rows);
    }

    // Release captured upload buffers before modules start building from cached rows.
    internal void FinishTableLoading() =>
        readCsv = static type => throw new InvalidOperationException(
            $"Table {type.Name} was not preloaded. Register it in GM_ConfigMgr.LoadTables().");

    internal bool HasTable<T>() => tables.ContainsKey(typeof(T));
    public long Version { get; }
    private IReadOnlyDictionary<string, object> Table(Type type) =>
        tables.GetOrAdd(type, static (key, snapshot) =>
            new Lazy<Dictionary<string, object>>(() => snapshot.ParseTable(key)), this).Value;

    public object Get(Type type, string id) => Table(type).GetValueOrDefault(id);
    public T Get<T>(string id) => (T)Get(typeof(T), id);
    public T Get<T>(int id) => Get<T>(id.ToString(CultureInfo.InvariantCulture));
    public IReadOnlyList<T> GetAll<T>() => (IReadOnlyList<T>)lists.GetOrAdd(typeof(T),
        static (type, snapshot) => Array.AsReadOnly(snapshot.Table(type).Values.Cast<T>().ToArray()), this);

    internal void RegisterGroups<T>(IReadOnlyDictionary<int, IReadOnlyList<T>> index) =>
        groups[typeof(T)] = index;

    public IReadOnlyList<T> GetGroup<T>(int id)
    {
        if (!groups.TryGetValue(typeof(T), out var index))
            throw new NotSupportedException($"No group index registered for {typeof(T).Name}.");
        return ((IReadOnlyDictionary<int, IReadOnlyList<T>>)index).GetValueOrDefault(id) ?? Array.Empty<T>();
    }

    public T Get<T>(int id, int level)
    {
        // Modules validate consecutive levels starting at one before registering groups.
        var group = GetGroup<T>(id);
        return level > 0 && level <= group.Count ? group[level - 1] : default;
    }

    internal TaskConfiguration Tasks { get; set; }
    internal ItemUseConfiguration ItemUse { get; set; }
    internal IReadOnlyList<Game.Core.EntityMgr.GM_AccountEntityMgr.InitialPlayerItem> InitialInventory { get; set; }
    internal IReadOnlyDictionary<int, StaminaRecoveryConfiguration> Stamina { get; set; } = new Dictionary<int, StaminaRecoveryConfiguration>();
    internal IReadOnlyDictionary<int, int> ActivityPointCycles { get; set; } = new Dictionary<int, int>();
    internal ChapterConfiguration Chapters { get; set; }
    internal AFKConfiguration AFK { get; set; }
    internal IReadOnlyList<ReturnItem> ReturnRewards { get; set; }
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
    internal long[] ResonanceThresholds { get; set; } = Array.Empty<long>();
    internal long[] BaseThresholds { get; set; } = Array.Empty<long>();
    internal ShopCatalog Shops { get; set; } = new(Array.Empty<ShopProductDefinition>());
    internal IReadOnlyDictionary<int, ShopProductDefinition> Products => Shops.Products;
    internal IReadOnlyDictionary<int, GachaPoolDefinition> GachaPools { get; set; }
    internal IReadOnlyDictionary<int, EquipmentUpgradeDefinition> EquipmentUpgrades { get; set; } = new Dictionary<int, EquipmentUpgradeDefinition>();
    internal IReadOnlyDictionary<int, EquipmentDecomposeDefinition> Decomposition { get; set; } = new Dictionary<int, EquipmentDecomposeDefinition>();
    internal IReadOnlyDictionary<int, CharacterStarUpDefinition> StarUp { get; set; }
    internal string ServerZones { get; set; }
    internal string DirectConnections { get; set; }
    internal IReadOnlyDictionary<int, string> NotificationUrls { get; set; } = new Dictionary<int, string>();
}
