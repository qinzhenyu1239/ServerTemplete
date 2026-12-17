using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Equipment;
using Game.Core.GM_Gem;
using Game.Core.GM_Item;
using Game.Core.GM_MailAdmin;
using Game.Core.GM_MonsterAtlas;
using Game.Core.GM_SkillUpgrade;
using Game.Core.GM_Talent;
using Game.Core.GM_Tower;
using Game.Core.GM_Trap;
using Game.Datas.DBEntities;
using Game.Datas.Excels;

namespace Game.Core.GM_PlayerAdmin;

internal sealed class GM_PlayerAdminMgr
{
    private const int Size = 20;
    private static int Offset(int page) => (page - 1) * Size;
    private static long? Unix(DateTime? value) => value.HasValue
        ? new DateTimeOffset(DateTime.SpecifyKind(value.Value, DateTimeKind.Utc)).ToUnixTimeSeconds() : null;
    private static List<T> Config<T>() => ExcelUtils.GetConfigDatas<T>(typeof(T).Name);
    private static int Number(string value) => int.TryParse(value, out int n) ? n : 0;
    private static readonly Lazy<Dictionary<int, SkillUpgrade[]>> Skills = new(() =>
        Config<SkillUpgrade>().GroupBy(x => Number(x.SkillID)).ToDictionary(g => g.Key, g => g.ToArray()));
    private static readonly Lazy<Dictionary<int, Trap[]>> Traps = new(() =>
        Config<Trap>().GroupBy(x => Number(x.TrapID)).ToDictionary(g => g.Key, g => g.ToArray()));
    private static readonly Lazy<Dictionary<(int, int), string>> Talents = new(() =>
        Config<TalentTree>().ToDictionary(t => (Number(t.Season), Number(t.TalentID)), t => t.Name));
    private static readonly Lazy<Dictionary<int, string>> Atlas = new(() =>
        Config<MonsterAtlas>().ToDictionary(a => Number(a.ID), a => a.Name_cn));

    private static object Page<T>(IEnumerable<T> source, int skip = 0)
    {
        var rows = source.Skip(skip).Take(Size + 1).ToArray();
        return new { rows = rows.Take(Size).ToArray(), more = rows.Length > Size };
    }

    // Materialize the result while the player lock is held. No entity crosses the HTTP boundary.
    private static object Inspect(long id, Func<Player, object> read)
    {
        using var lease = PlayerOperationLock.Acquire(id);
        lock (lease.SyncRoot)
        {
            var player = GM_AccountEntityMgr.Instance.ReadForAdmin(id);
            return player == null ? null : read(player);
        }
    }

    public object SearchPlayer(int mode, string keyword, int page) =>
        Page(GM_AccountEntityMgr.Instance.SearchForAdmin(mode, keyword, Offset(page), Size + 1)
            .Select(p => new { playerId = p.id, p.accountId, p.name, p.baseLevel }));

    public object GetPlayerBasicInfo(long id) => Inspect(id, p =>
    {
        var a = GM_AccountEntityMgr.Instance.ReadAccountForAdmin(p.accountId);
        return new
        {
            playerId = id, p.accountId, p.name, p.createTime, p.baseLevel, p.mainStage,
            guide = p.last_completed_guide_step, playerStatus = p.status, accountStatus = a?.status,
            accountName = a?.uname, guest = a?.is_guest == 1, online = SessionMgr.Instance.IsPlayerOnline(p.accountId, id)
        };
    });

    public object GetPlayerSkills(long id, int page) => Inspect(id, _ =>
    {
        var saved = GM_SkillUpgradeMgr.Instance.ReadForAdmin(id);
        return Page(Skills.Value.Keys.Union(saved.Keys).OrderBy(k => k).Select(key =>
        {
            var config = Skills.Value.GetValueOrDefault(key);
            var (level, updated) = saved.GetValueOrDefault(key, (1, null));
            return new { id = key, name = config?.First().Name_CN, level, maxLevel = config?.Length, updated = Unix(updated) };
        }), Offset(page));
    });

    public object GetPlayerTraps(long id, int page) => Inspect(id, _ =>
    {
        var saved = GM_TrapMgr.Instance.ReadForAdmin(id);
        return Page(Traps.Value.Keys.Union(saved.Keys).OrderBy(k => k).Select(key =>
        {
            var config = Traps.Value.GetValueOrDefault(key);
            var row = saved.GetValueOrDefault(key);
            var level = row?.level ?? 0;
            var def = config?.FirstOrDefault(x => Number(x.Level) == level) ?? config?.First();
            return new { id = key, name = def?.Name_CN ?? def?.TrapName, level, maxLevel = config?.Length,
                unlocked = Unix(row?.unlocked_at), updated = Unix(row?.updated_at) };
        }), Offset(page));
    });

    public object GetPlayerEquipment(long id) => Inspect(id, _ =>
    {
        var slots = GM_EquipmentMgr.Instance.ReadForAdmin(id).ToDictionary(s => s.SlotType);
        return Page(Enumerable.Range(1, 6).Select(slot =>
        {
            var row = slots.GetValueOrDefault(slot);
            var itemId = row?.EquippedItemId ?? 0;
            var item = FindItem(itemId);
            return new { slot, level = row?.SlotLevel ?? 1, itemId, name = item?.name_cn, rarity = item?.rarity };
        }));
    });

    public object GetPlayerTower(long id, int page) => Inspect(id, _ =>
    {
        var now = DateTime.UtcNow;
        var tower = GM_TowerMgr.Instance;
        var current = tower.Configuration.GetCurrentSeason(now);
        var rows = tower.ReadForAdmin(id, Offset(page), Size + 1);
        return new { currentId = current?.SeasonId, currentName = current?.Name, more = rows.Count > Size,
            rows = rows.Take(Size).Select(r =>
            {
                var season = tower.Configuration.GetSeason(r.season_id);
                return new { seasonId = r.season_id, name = season?.Name, floor = r.highest_floor,
                    reached = Unix(r.highest_floor_reached_at), start = Unix(season?.StartUtc), end = Unix(season?.EndUtc) };
            }).ToArray() };
    });

    public object GetPlayerTowerTransitions(long id, int page) => Inspect(id, _ =>
    {
        var rows = GM_TowerMgr.Instance.ReadTransitionsForAdmin(id, Offset(page), Size + 1);
        var ids = rows.Where(r => r.mail_id.HasValue).Select(r => r.mail_id.Value).ToArray();
        var (mail, items, purged) = GM_MailAdminMgr.Instance.ReadForAdmin(id, ids);
        return Page(rows.Select(r =>
        {
            var mailId = r.mail_id ?? 0;
            var m = mail.GetValueOrDefault(mailId);
            var rewards = items[mailId].GroupBy(a => a.itemId).ToDictionary(g => g.Key, g => g.Sum(a => a.quantity));
            if (rewards.Count == 0 && !string.IsNullOrWhiteSpace(r.reward_snapshot))
                rewards = EconomicOperationPersistence.Deserialize<Dictionary<int, long>>(r.reward_snapshot);
            return new
            {
                source = r.source_season_id, target = r.target_season_id, floor = r.source_highest_floor,
                inherited = r.inherited_floor, status = r.mail_status, mailId = r.mail_id,
                purged = purged.Contains(mailId), sent = m?.sendTime, claimed = m?.claimTime, deleted = m?.deleteTime, expires = m?.expireTime,
                reason = m?.deleteReason, rewards = rewards.Select(pair => new
                    { id = pair.Key, name = FindItem(pair.Key)?.name_cn, count = pair.Value }).ToArray()
            };
        }));
    });

    public object GetPlayerTalents(long id, int page) => Inspect(id, _ =>
        Page(GM_TalentMgr.Instance.ReadForAdmin(id, Offset(page), Size + 1).Select(t => new
        {
            seasonId = t.season_id, season = GM_TowerMgr.Instance.Configuration.GetSeason(t.season_id)?.Name,
            treeType = t.tree_type, treeId = t.tree_id, id = t.talent_id, t.level, selected = Unix(t.created_at),
            name = Talents.Value.GetValueOrDefault((t.season_id, t.talent_id))
        })));

    public object GetPlayerAtlas(long id, int filter, int page) => Inspect(id, _ =>
    {
        var result = GM_MonsterAtlasMgr.Instance.Get(id);
        if (result.Status != (int)Respones.OK) throw new InvalidOperationException("Atlas query failed");
        var saved = result.Entries.ToDictionary(x => x.AtlasId);
        var all = Atlas.Value.Keys.Union(saved.Keys).OrderBy(k => k).ToArray();
        var rows = all.Where(k => filter == 0 || saved.ContainsKey(k) == (filter == 1))
            .Skip(Offset(page)).Take(Size + 1).ToArray();
        return new { total = all.Length, unlocked = saved.Count, more = rows.Length > Size,
            rows = rows.Take(Size).Select(k => new { id = k, name = Atlas.Value.GetValueOrDefault(k),
                unlocked = saved.GetValueOrDefault(k)?.UnlockedAtUnix }).ToArray() };
    });

    internal static Item FindItem(int id) => ExcelUtils.GetConfigData<Item>(id.ToString()) as Item;
    internal static bool HasItem(int id) => FindItem(id) != null;
    internal static IReadOnlyList<ItemOption> GetItemOptions() =>
        ExcelUtils.GetConfigDatas<Item>(nameof(Item)).ConvertAll(x => new ItemOption(x.id, x.name_cn ?? x.name));

    private static IEnumerable<PlayerItemSnapshot> PreviewInventoryLocked(long playerId, DateTime now)
    {
        foreach (var balance in GM_ItemMgr.Instance.PreviewBalancesLocked(playerId, now))
            yield return balance;
        foreach (var gem in GM_GemMgr.Instance.GetInstancesForInventory(playerId))
            yield return new PlayerItemSnapshot { ItemId = gem.ItemId, Quantity = 1, IsOnUse = gem.IsOnUse,
                InstanceUid = gem.InstanceUid, AffixId = gem.AffixId };
    }

    private const int ResourceSize = 50;
    private static string ItemName(int id) => FindItem(id)?.name_cn is { Length: > 0 } name
        ? name : $"未知道具 #{id}";

    internal object GetPlayerResources(long id, ResourceFilter filter, int page) => Inspect(id, _ =>
    {
        var rows = PreviewInventoryLocked(id, DateTime.UtcNow)
            .Where(x => x.Quantity > 0)
            .GroupBy(x => x.ItemId)
            .Where(g => filter.Matches(g.Key, ItemName(g.Key)) &&
                (filter.Type == 0 || FindItem(g.Key)?.type == filter.Type))
            .OrderBy(g => g.Key).ToArray();
        return new
        {
            playerId = id, total = rows.Length, more = page * ResourceSize < rows.Length,
            rows = rows.Skip((page - 1) * ResourceSize).Take(ResourceSize).Select(g => new
            {
                itemId = g.Key, name = ItemName(g.Key), type = FindItem(g.Key)?.type ?? 0,
                quantity = g.Sum(x => x.Quantity), inUse = g.Any(x => x.IsOnUse),
                gems = g.Where(x => x.InstanceUid > 0).OrderBy(x => x.InstanceUid)
                    .Select(x => new { x.InstanceUid, x.AffixId, x.IsOnUse }).ToArray()
            }).ToArray()
        };
    });

    private sealed record Feed(int Source, string Table, string Time, string Key, string Detail,
        string Snapshot, string Where = "1=1");

    // Only constant SQL identifiers and expressions from this list enter the query.
    private static readonly Feed[] Feeds =
    {
        new(1,"player","createTime","id","'创建角色'","initial_items_json"),
        new(2,"player_battle","settled_at","battle_id","CONCAT('关卡 ',stage_id)","reward_json","battle_type=1 AND status=1"),
        new(3,"player_chapter_sweep_operation","created_at","operation_id","CONCAT('关卡 ',stage_id)","response_json"),
        new(4,"player_battle","settled_at","battle_id","CONCAT('赛季 ',season_id,' · 层数 ',stage_id)","reward_json","battle_type=2 AND status=1"),
        new(5,"player_shop_purchase_record","purchased_at","id","CONCAT('商品 ',product_id,' × ',purchase_count)","reward_json"),
        new(6,"player_gacha_record","created_at","id","CONCAT('卡池 ',pool_id,' · 角色 ',character_id)",
            "JSON_OBJECT(CAST(fragment_item_id AS CHAR),fragment_num)","fragment_num>0 AND fragment_item_id>0"),
        new(7,"player_equipment_decompose_operation","created_at","operation_id","CONCAT('装备 ',item_id)","response_json"),
        new(8,"player_item_use_operation","created_at","operation_id","CONCAT('使用道具 ',item_id)","response_json"),
        new(9,"player_gem_operation","created_at","operation_id","'合成宝石'","response_json","operation_type=1"),
        new(10,"player_sign_in_record","created_at","id","CAST(sign_date AS CHAR)","reward_snapshot_json","record_type=1 AND is_makeup=0"),
        new(11,"player_sign_in_record","created_at","id","CAST(sign_date AS CHAR)","reward_snapshot_json","record_type=1 AND is_makeup=1"),
        new(12,"player_sign_in_operation","completed_at","operation_id","CONCAT('里程碑 ',CONVERT(target_value USING utf8mb4))","response_json","operation_type=2"),
        new(13,"player_task_reward_claim","claimed_at","operation_id","CONCAT('任务目标 ',target_id)","reward_snapshot_json"),
        new(14,"player_activity_point_reward_claim","claimed_at","operation_id","CONCAT('活动 ',activity_period_id,' · 奖励 ',reward_id)","reward_snapshot_json"),
        new(16,"player_talent_operation","created_at","operation_id","CONCAT('赛季 ',season_id)","item_changes_json","item_changes_json IS NOT NULL"),
        new(17,"player_item_recovery_record","created_at","id","'自然恢复'","item_changes_json","recovery_type=1"),
        new(18,"player_item_recovery_record","created_at","id","'每日补充'","item_changes_json","recovery_type=2")
    };

    private sealed class Entry
    {
        public string RecordId { get; set; }
        public DateTime EventTime { get; set; }
        public string Detail { get; set; }
        public string Snapshot { get; set; }
        public string Gems { get; set; }
    }

    private sealed record Income(int Source, string RecordId, string Detail, DateTime Time,
        int ItemId, long Quantity, string Snapshot, long? Before = null, long? After = null);

    internal object GetPlayerIncome(long id, ResourceFilter filter, int page, DateTime? asOfUtc = null)
    {
        // No player lock while scanning historical records. They are immutable after commit.
        if (Inspect(id, _ => true) == null) return null;
        using var db = DBService.Instance.GetGameInstance();
        var start = ResourceFilter.Utc(filter.Start);
        var end = ResourceFilter.Utc(filter.End.AddDays(1));
        var cutoff = (asOfUtc ?? DateTime.UtcNow).AddDays(-EconomicOperationPersistence.StandardRetentionDays);
        if (start <= cutoff) start = cutoff.AddTicks(10);
        long beginSeconds = Unix(start).Value, endSeconds = Unix(end).Value;
        if (start.Ticks % TimeSpan.TicksPerSecond != 0) beginSeconds++;
        var events = new List<Income>();
        int missing = 0;
        foreach (var feed in Feeds.Where(x => filter.Source == 0 || x.Source == filter.Source))
        {
            if (start >= end) break;
            string owner = feed.Source == 1 ? "id" : "player_id";
            string range = feed.Source switch
            {
                1 => "createTime>=@beginSeconds AND createTime<@endSeconds",
                _ => $"{feed.Time}>=@start AND {feed.Time}<@end"
            };
            string stamp = feed.Source == 1 ? $"TIMESTAMPADD(SECOND,{feed.Time},CAST('1970-01-01 00:00:00' AS DATETIME))" : feed.Time;
            string gems = feed.Source == 5 ? "gem_instances_json" : "NULL";
            var sql = $"SELECT CAST({feed.Key} AS CHAR) RecordId,{stamp} EventTime,{feed.Detail} Detail," +
                $"{feed.Snapshot} Snapshot,{gems} Gems FROM {feed.Table} WHERE {owner}=@id AND {range} AND {feed.Where}";
            foreach (var row in db.Ado.SqlQuery<Entry>(sql, new { id, start, end, beginSeconds, endSeconds }))
                ReadSnapshot(feed.Source, row);
        }
        if (start < end && filter.Source is 0 or 15)
        {
            foreach (var receipt in GM_MailAdminMgr.Instance.ReadClaimHistory(db, id, beginSeconds, endSeconds))
                ReadSnapshot(15, new Entry { RecordId = receipt.RecordId, Detail = receipt.Detail, Snapshot = receipt.Snapshot });
        }

        void ReadSnapshot(int source, Entry row)
        {
            if (string.IsNullOrWhiteSpace(row.Snapshot)) { missing++; return; }
            try
            {
                using var doc = JsonDocument.Parse(row.Snapshot);
                var root = doc.RootElement;
                if (source == 15)
                {
                    foreach (var claim in root.EnumerateArray())
                    {
                        long time = Field(claim, "ClaimedAt").GetInt64();
                        if (time >= beginSeconds && time < endSeconds)
                            Collect(source, row, claim, DateTimeOffset.FromUnixTimeSeconds(time).UtcDateTime, filter, events);
                    }
                }
                else Collect(source, row, root, row.EventTime, filter, events);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException or ArgumentOutOfRangeException)
            {
                missing++;
            }
        }

        var slice = events.OrderByDescending(x => x.Time).ThenBy(x => x.Source)
            .ThenByDescending(x => x.RecordId, StringComparer.Ordinal).ThenBy(x => x.ItemId)
            .Skip((page - 1) * ResourceSize).Take(ResourceSize).ToArray();
        var snapshots = slice.Select(x => x.Snapshot).Distinct().ToArray();
        return new
        {
            playerId = id, total = events.Count, more = page * ResourceSize < events.Count, missing, snapshots,
            rows = slice.Select(x => new
            {
                x.Source, x.RecordId, x.Detail, time = Unix(x.Time), x.ItemId, name = ItemName(x.ItemId),
                x.Quantity, x.Before, x.After, snapshot = Array.IndexOf(snapshots, x.Snapshot)
            }).ToArray(),
            totals = events.GroupBy(x => (x.ItemId, x.Source)).Select(g => new
            {
                g.Key.ItemId, name = ItemName(g.Key.ItemId), g.Key.Source, count = g.Count(), quantity = g.Sum(x => x.Quantity)
            }).OrderBy(x => x.ItemId).ThenByDescending(x => x.quantity).ToArray()
        };
    }

    private static JsonElement Field(JsonElement obj, string key)
    {
        if (obj.ValueKind == JsonValueKind.Object)
            foreach (var property in obj.EnumerateObject())
                if (property.Name.Equals(key, StringComparison.OrdinalIgnoreCase)) return property.Value;
        return default;
    }

    private static void Collect(int source, Entry row, JsonElement root, DateTime time,
        ResourceFilter filter, List<Income> events)
    {
        string snapshot = source switch
        {
            15 => root.GetRawText(),
            5 when row.Gems != null => "{\"Rewards\":" + row.Snapshot + ",\"GemInstances\":" + row.Gems + "}",
            _ => row.Snapshot
        };
        void Add(int item, long quantity, long? before = null, long? after = null)
        {
            if (quantity > 0 && item > 0 && filter.Matches(item, ItemName(item)))
                events.Add(new Income(source, row.RecordId, row.Detail, time, item, quantity, snapshot, before, after));
        }

        if (source is 16 or 17 or 18)
        {
            foreach (var change in root.EnumerateArray())
            {
                long before = Field(change, "BeforeQuantity").GetInt64();
                long after = Field(change, "AfterQuantity").GetInt64();
                Add(Field(change, "ItemId").GetInt32(), checked(after - before), before, after);
            }
            return;
        }
        if (source == 9)
        {
            var gem = Field(root, "ResultGem");
            if (gem.ValueKind == JsonValueKind.Object) Add(Field(gem, "ItemId").GetInt32(), 1);
            return;
        }
        // Only initial inventory stores gems separately. All other reward counts already include gems.
        if (source == 1 && Field(root, "GemInstances") is { ValueKind: JsonValueKind.Array } gems)
            foreach (var group in gems.EnumerateArray().GroupBy(g => Field(g, "ItemId").GetInt32()))
                Add(group.Key, group.Count());

        var rewards = source switch
        {
            1 => Field(root, "Items"),
            5 or 6 or 13 or 14 => root,
            _ => Field(root, "Rewards")
        };
        if (rewards.ValueKind == JsonValueKind.Object)
        {
            foreach (var pair in rewards.EnumerateObject())
                if (int.TryParse(pair.Name, out var item)) Add(item, pair.Value.GetInt64());
        }
        else if (rewards.ValueKind == JsonValueKind.Array)
        {
            foreach (var reward in rewards.EnumerateArray())
                Add(Field(reward, "ItemId").GetInt32(), Field(reward, "Quantity").GetInt64());
        }
    }
}
