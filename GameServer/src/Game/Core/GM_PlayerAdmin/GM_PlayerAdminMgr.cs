using Game.Core.GM_Config;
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
    private static int Number(string value) => int.TryParse(value, out int n) ? n : 0;

    private static object Page<T>(IEnumerable<T> source, int skip = 0)
    {
        var rows = source.Skip(skip).Take(Size + 1).ToArray();
        return new { rows = rows.Take(Size).ToArray(), more = rows.Length > Size };
    }

    // Materialize the result while the player lock is held. No entity crosses the HTTP boundary.
    private static object Inspect(long id, Func<Player, object> read)
    {
        using var lease = PlayerOperationLock.Acquire(id);
        using (lease.Enter())
        {
            var player = GM_AccountEntityMgr.Instance.ReadForAdmin(id);
            return player == null ? null : read(player);
        }
    }

    public object SearchPlayer(int mode, string keyword, int page) =>
        Page(GM_AccountEntityMgr.Instance.SearchForAdmin(mode, keyword, Offset(page), Size + 1)
            .Select(p => new { playerId = p.id, p.accountId, p.name, p.baseLevel }));

    public object GetPlayerBasicInfo(long id) => Inspect(id, p => new
    {
        playerId = id, p.accountId, p.name, p.createTime, p.baseLevel, p.mainStage,
        guide = p.last_completed_guide_step, playerStatus = p.status,
        online = SessionMgr.Instance.IsPlayerOnline(p.accountId, id)
    });

    public object GetPlayerSkills(long id, int page) => Inspect(id, _ =>
    {
        var saved = GM_SkillUpgradeMgr.Instance.ReadForAdmin(id);
        var skills = GM_ConfigMgr.Instance.Current.SkillUpgrades.RowsById;
        return Page(skills.Keys.Union(saved.Keys).OrderBy(k => k).Select(key =>
        {
            var config = skills.GetValueOrDefault(key);
            var (level, updated) = saved.GetValueOrDefault(key, (1, null));
            return new { id = key, name = config?.First().Name_CN, level, maxLevel = config?.Count, updated = Unix(updated) };
        }), Offset(page));
    });

    public object GetPlayerTraps(long id, int page) => Inspect(id, _ =>
    {
        var saved = GM_TrapMgr.Instance.ReadForAdmin(id);
        var traps = GM_ConfigMgr.Instance.Current.Traps.RowsById;
        return Page(traps.Keys.Union(saved.Keys).OrderBy(k => k).Select(key =>
        {
            var config = traps.GetValueOrDefault(key);
            var row = saved.GetValueOrDefault(key);
            var level = row?.level ?? 0;
            var def = config?.FirstOrDefault(x => Number(x.Level) == level) ?? config?.First();
            return new { id = key, name = def?.Name_CN ?? def?.TrapName, level, maxLevel = config?.Count,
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
            return new { slot, level = row?.SlotLevel ?? 0, itemId, name = item?.name_cn, rarity = item?.rarity };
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
            name = GM_ConfigMgr.Instance.Current.Talents.GetSeason(t.season_id)?.GetValueOrDefault(t.talent_id)?.Name
        })));

    public object GetPlayerAtlas(long id, int filter, int page) => Inspect(id, _ =>
    {
        var result = GM_MonsterAtlasMgr.Instance.Get(id);
        if (result.Status != (int)Respones.OK) throw new InvalidOperationException("Atlas query failed");
        var saved = result.Entries.ToDictionary(x => x.AtlasId);
        var atlas = GM_ConfigMgr.Instance.Current.MonsterAtlas.Names;
        var all = atlas.Keys.Union(saved.Keys).OrderBy(k => k).ToArray();
        var rows = all.Where(k => filter == 0 || saved.ContainsKey(k) == (filter == 1))
            .Skip(Offset(page)).Take(Size + 1).ToArray();
        return new { total = all.Length, unlocked = saved.Count, more = rows.Length > Size,
            rows = rows.Take(Size).Select(k => new { id = k, name = atlas.GetValueOrDefault(k),
                unlocked = saved.GetValueOrDefault(k)?.UnlockedAtUnix }).ToArray() };
    });

    internal static Item FindItem(int id) => GM_ConfigMgr.Instance.Get<Item>(id.ToString()) as Item;
    internal static bool HasItem(int id) => FindItem(id) != null;
    internal static IReadOnlyList<ItemOption> GetItemOptions() =>
        GM_ConfigMgr.Instance.GetAll<Item>().Select(x => new ItemOption(x.id, x.name_cn ?? x.name)).ToArray();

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
        string Snapshot, string Where = "1=1")
    {
        internal string Select()
        {
            string range = Source == 1 ? $"{Time}>=@beginSeconds AND {Time}<@endSeconds" : $"{Time}>=@start AND {Time}<@end";
            string stamp = Source == 1 ? $"TIMESTAMPADD(SECOND,{Time},CAST('1970-01-01' AS DATETIME))" : Time;
            string gems = Source == 5 ? "gem_instances_json" : "NULL";
            // The older tables mix ASCII, utf8 and utf8mb4. Normalize before UNION ALL.
            static string Text(string value) => $"CONVERT({value} USING utf8mb4) COLLATE utf8mb4_bin";
            return $"SELECT {Source} FlowSource,{Text(Key)} RecordId,{stamp} EventTime,{Text(Detail)} Detail," +
                   $"{Text(Snapshot)} Snapshot,{gems} Gems FROM {Table} WHERE player_id=@id AND {range} AND ({Where})";
        }
    }

    // Only constant SQL identifiers and expressions from this list enter the query.
    private static readonly Feed[] Feeds =
    {
        new(1,"player_initial_items_snapshot","create_time","player_id","'创建角色'","initial_items_json"),
        new(2,"player_battle","settled_at","battle_id","CONCAT('关卡 ',stage_id)","reward_json","battle_type=1 AND status=1"),
        new(3,"player_chapter_sweep_operation","created_at","operation_id","CONCAT('关卡 ',stage_id)","response_json","result_status=1"),
        new(4,"player_battle","settled_at","battle_id","CONCAT('赛季 ',season_id,' · 层数 ',stage_id)","reward_json","battle_type=2 AND status=1"),
        new(5,"player_shop_purchase_record","purchased_at","id","CONCAT('商品 ',product_id,' × ',purchase_count)","reward_json"),
        new(6,"player_gacha_record","created_at","id","CONCAT('卡池 ',pool_id,' · 角色 ',character_id)",
            "JSON_OBJECT(CAST(fragment_item_id AS CHAR),fragment_num)","fragment_num>0 AND fragment_item_id>0"),
        new(7,"player_equipment_decompose_operation","created_at","operation_id","IF(item_id=0,'批量分解装备',CONCAT('装备 ',item_id))","response_json","result_status=0"),
        new(8,"player_item_use_operation","created_at","operation_id","CONCAT('使用道具 ',item_id)","response_json"),
        new(9,"player_gem_operation","created_at","operation_id","'合成宝石'","response_json","operation_type=1 AND result_status=0"),
        new(10,"player_sign_in_record","created_at","id","CAST(sign_date AS CHAR)","reward_snapshot_json","record_type=1 AND is_makeup=0"),
        new(11,"player_sign_in_record","created_at","id","CAST(sign_date AS CHAR)","reward_snapshot_json","record_type=1 AND is_makeup=1"),
        new(12,"player_sign_in_operation","completed_at","operation_id","CONCAT('里程碑 ',CONVERT(target_value USING utf8mb4))","response_json","operation_type=2 AND result_status=0"),
        new(13,"player_task_reward_claim","claimed_at","operation_id","CONCAT('任务目标 ',target_id)","reward_snapshot_json"),
        new(14,"player_activity_point_reward_claim","claimed_at","operation_id","CONCAT('活动 ',activity_period_id,' · 奖励 ',reward_id)","reward_snapshot_json"),
        new(16,"player_talent_operation","created_at","operation_id","CONCAT('赛季 ',season_id)","item_changes_json","result_status=0 AND item_changes_json IS NOT NULL"),
        new(17,"player_item_recovery_record","created_at","id","'自然恢复'","item_changes_json","recovery_type=1"),
        new(18,"player_item_recovery_record","created_at","id","'每日补充'","item_changes_json","recovery_type=2"),
        new(19,"player_afk_claim_operation","completed_at","operation_id","CONCAT('关卡 ',stage_id)","response_json","result_status=1"),
        new(20,"player_return","claimed_at","return_id","CONCAT('回归第 ',version,' 版')","reward_json","is_claimed=1 AND return_id>0"),

        // Prefer changes with balances. Older rows sometimes contain only the actual cost.
        new(21,"player_battle","started_at","battle_id","CONCAT('关卡 ',stage_id)",
            "COALESCE(item_changes_json,JSON_ARRAY(JSON_OBJECT('ItemId',stamina_item_id,'Quantity',stamina_cost)))",
            "battle_type=1 AND (stamina_cost>0 OR item_changes_json IS NOT NULL)"),
        new(22,"player_chapter_sweep_operation","created_at","operation_id","CONCAT('关卡 ',stage_id)","item_changes_json","result_status=1"),
        new(23,"player_shop_purchase_record","purchased_at","id","CONCAT('商品 ',product_id,' × ',purchase_count)",
            "COALESCE(item_changes_json,JSON_ARRAY(JSON_OBJECT('ItemId',cost_item_id,'Quantity',cost_quantity)))",
            "cost_quantity>0 OR item_changes_json IS NOT NULL"),
        new(24,"player_gacha_operation","created_at","operation_id","CONCAT('卡池 ',pool_id,' × ',draw_count)","response_json","result_status=0"),
        new(25,"player_character_starup_operation","created_at","operation_id","CONCAT('角色 ',character_id,' · ',previous_star,' → ',current_star,' 星')",
            "response_json","result_status=0 AND did_upgrade=1"),
        new(26,"player_equipment_upgrade_record","created_at","CONCAT(slot_type,'-',target_level)",
            "CONCAT('装备槽 ',slot_type,' · ',previous_level,' → ',target_level,' 级')","item_changes_json"),
        new(27,"player_equipment_decompose_operation","created_at","operation_id","IF(item_id=0,'批量分解装备',CONCAT('装备 ',item_id))",
            "item_changes_json","result_status=0"),
        new(28,"player_item_use_operation","created_at","operation_id","CONCAT('使用道具 ',item_id)","item_changes_json",
            "COALESCE(IF(JSON_VALID(response_json),JSON_EXTRACT(response_json,'$.Status')=0,NULL),item_changes_json IS NOT NULL)"),
        new(29,"player_gem_operation","created_at","operation_id","'合成材料'","item_changes_json","operation_type=1 AND result_status=0"),
        new(30,"player_sign_in_operation","completed_at","operation_id","CONCAT('补签 ',CONVERT(target_value USING utf8mb4))",
            "item_changes_json","operation_type=1 AND result_status=0"),
        new(31,"player_talent_operation","created_at","operation_id","CONCAT('赛季 ',season_id)","item_changes_json","result_status=0 AND item_changes_json IS NOT NULL"),
        new(32,"player_skill_upgrade_operation","created_at","operation_id","CONCAT('技能 ',skill_id,' · ',expected_level,' → ',expected_level+1,' 级')",
            "COALESCE(item_changes_json,cost_snapshot_json)","result_status=1"),
        new(33,"player_trap_operation","created_at","operation_id","CONCAT('陷阱 ',trap_id)",
            "COALESCE(item_changes_json,cost_snapshot_json)","operation_type=1 AND result_status=1"),
        new(34,"player_trap_operation","created_at","operation_id","CONCAT('陷阱 ',trap_id,' · ',expected_level,' → ',expected_level+1,' 级')",
            "COALESCE(item_changes_json,cost_snapshot_json)","operation_type=2 AND result_status=1"),
        new(35,"player_trap_operation","created_at","operation_id","CONCAT('上阵格子 ',trap_id)",
            "COALESCE(item_changes_json,cost_snapshot_json)","operation_type=3 AND result_status=1 AND (item_changes_json IS NOT NULL OR cost_snapshot_json IS NOT NULL)"),
        new(36,"player_item_recovery_record","created_at","id","'每日活跃度清零'","item_changes_json","recovery_type=3"),
        new(37,"player_item_recovery_record","created_at","id","'每周活跃度清零'","item_changes_json","recovery_type=4"),
        new(38,"player_item_recovery_record","created_at","id","'每月活跃度清零'","item_changes_json","recovery_type=5")
    };

    private sealed class Entry
    {
        public int FlowSource { get; set; }
        public string RecordId { get; set; }
        public DateTime EventTime { get; set; }
        public string Detail { get; set; }
        public string Snapshot { get; set; }
        public string Gems { get; set; }
    }

    private sealed record ResourceChange(int Source, string RecordId, string Detail, DateTime Time,
        int ItemId, long Quantity, string Snapshot, long? Before = null, long? After = null);

    private static List<Entry> ReadEntries(long id, ResourceFilter filter, DateTime start, DateTime end,
        long beginSeconds, long endSeconds)
    {
        if (start >= end) return new();
        string sql = string.Join(" UNION ALL ", Feeds.Where(feed => filter.Includes(feed.Source)).Select(feed => feed.Select()));
        using var dbLease = DBService.Instance.RentGame();
        var db = dbLease.Client;
        // Read both sides of each trade and the mail receipts from the same snapshot.
        // Release the transaction before parsing, sorting or paginating any JSON.
        db.Ado.BeginTran(System.Data.IsolationLevel.RepeatableRead);
        try
        {
            var rows = sql.Length == 0 ? new List<Entry>() :
                db.Ado.SqlQuery<Entry>(sql, new { id, start, end, beginSeconds, endSeconds });
            if (filter.Includes(15))
                foreach (var receipt in GM_MailAdminMgr.Instance.ReadClaimHistory(db, id, beginSeconds, endSeconds))
                    rows.Add(new Entry { FlowSource = 15, RecordId = receipt.RecordId, Detail = receipt.Detail, Snapshot = receipt.Snapshot });
            db.Ado.CommitTran();
            return rows;
        }
        catch
        {
            if (db.Ado.Transaction != null) db.Ado.RollbackTran();
            throw;
        }
    }

    internal object GetPlayerIncome(long id, ResourceFilter filter, int page, DateTime? asOfUtc = null)
    {
        // No player lock while scanning historical records. They are immutable after commit.
        if (Inspect(id, player => player.createTime) is not long createdAt) return null;
        var start = ResourceFilter.Utc(filter.Start);
        var end = ResourceFilter.Utc(filter.End.AddDays(1));
        var cutoff = (asOfUtc ?? DateTime.UtcNow).AddDays(-EconomicOperationPersistence.StandardRetentionDays);
        if (start <= cutoff) start = cutoff.AddTicks(10);
        long beginSeconds = Unix(start).Value, endSeconds = Unix(end).Value;
        if (start.Ticks % TimeSpan.TicksPerSecond != 0) beginSeconds++;
        var events = new List<ResourceChange>();
        int missing = 0;
        var entries = ReadEntries(id, filter, start, end, beginSeconds, endSeconds);
        // A legacy NULL initial snapshot has no standalone row.
        if (filter.Includes(1) && createdAt >= beginSeconds && createdAt < endSeconds && !entries.Any(x => x.FlowSource == 1))
            missing++;
        foreach (var row in entries) ReadSnapshot(row.FlowSource, row);

        void ReadSnapshot(int source, Entry row)
        {
            if (string.IsNullOrWhiteSpace(row.Snapshot)) { missing++; return; }
            int first = events.Count;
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
                // Never count a partially decoded receipt.
                events.RemoveRange(first, events.Count - first);
                missing++;
            }
        }

        var slice = events.OrderByDescending(x => x.Time).ThenBy(x => x.Source)
            .ThenByDescending(x => x.RecordId, StringComparer.Ordinal).ThenBy(x => x.ItemId)
            .Skip((page - 1) * ResourceSize).Take(ResourceSize).ToArray();
        var snapshots = slice.Select(x => x.Snapshot).Distinct().ToArray();
        return new
        {
            playerId = id, ledger = true, total = events.Count, more = page * ResourceSize < events.Count, missing, snapshots,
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
        ResourceFilter filter, List<ResourceChange> events)
    {
        string snapshot = source switch
        {
            15 => root.GetRawText(),
            5 when row.Gems != null => "{\"Rewards\":" + row.Snapshot + ",\"GemInstances\":" + row.Gems + "}",
            _ => row.Snapshot
        };
        void Add(int item, long quantity, long? before = null, long? after = null, string detail = null)
        {
            // Talent refunds and purchases share a table, and must be counted only on their own side.
            if (quantity == 0 || (quantity > 0) != (ResourceFilter.DirectionOf(source) == 1)) return;
            if (item <= 0) throw new JsonException("Missing resource item id.");
            if (filter.Matches(item, ItemName(item)))
                events.Add(new ResourceChange(source, row.RecordId, detail ?? row.Detail, time, item, quantity, snapshot, before, after));
        }

        void AddSpent(string itemKey, string costKey, string remainingKey)
        {
            long cost = Field(root, costKey).GetInt64();
            if (cost == 0) return;
            if (cost < 0) throw new JsonException("Negative cost.");
            int item = Field(root, itemKey).GetInt32();
            long after = Field(root, remainingKey).GetInt64();
            Add(item, -cost, checked(after + cost), after);
        }

        if (source == 24)
        {
            // Old draw receipts do not identify the currencies. Never infer them from today's pool.
            AddSpent("TicketItemId", "UsedTicketCount", "TicketQuantity");
            AddSpent("DiamondItemId", "UsedDiamondCount", "DiamondQuantity");
            return;
        }
        if (source == 25)
        {
            AddSpent("PieceItemId", "ConsumedPieceCount", "RemainingPieceQuantity");
            return;
        }
        if (source is 16 or 17 or 18 or >= 21)
        {
            foreach (var change in root.EnumerateArray())
            {
                int item = Field(change, "ItemId").GetInt32();
                if (source is 21 or 23 or 32 or 33 or 34 or 35 &&
                    Field(change, "BeforeQuantity").ValueKind == JsonValueKind.Undefined)
                {
                    Add(item, checked(-Field(change, "Quantity").GetInt64()));
                    continue;
                }
                long before = Field(change, "BeforeQuantity").GetInt64();
                long after = Field(change, "AfterQuantity").GetInt64();
                // A gem's 1 → 0 describes that instance, not the total number of gems in the bag.
                string detail = source == 29 && Field(change, "InstanceUid") is { ValueKind: JsonValueKind.Number } uid
                    ? $"宝石实例 {uid.GetInt64()}" : null;
                Add(item, checked(after - before), before, after, detail);
            }
            return;
        }
        if (source == 8 && Field(root, "Status") is { ValueKind: JsonValueKind.Number } status &&
            status.GetInt32() != (int)ItemUseStatus.Success) return;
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
            20 => Field(Field(root, "Receipt"), "Rewards"),
            _ => Field(root, "Rewards")
        };
        if (source is 19 or 20 && rewards.ValueKind != JsonValueKind.Object)
            throw new JsonException("Reward receipt missing.");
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
