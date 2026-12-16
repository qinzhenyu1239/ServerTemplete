using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Framework.Core.Idempotency;
using Game.Core.Db;
using Game.Core.GM_Item;

namespace Game.Core.GM_PlayerAdmin;

internal sealed class InvalidResourceFilterException : Exception { }

internal sealed record ResourceFilter(int ItemId, string Name, int Type, int Source, DateOnly Start, DateOnly End)
{
    internal static ResourceFilter Parse(string json, bool income)
    {
        ResourceFilter f;
        try { f = JsonSerializer.Deserialize<ResourceFilter>(json); }
        catch (JsonException) { throw new InvalidResourceFilterException(); }
        if (f == null || f.ItemId < 0 || f.Name?.Length > 64 || f.Type is < 0 or > 9 ||
            f.Source is < 0 or > 18 || (income && (f.Start.Year < 1970 || f.End.Year > 9998 || f.End < f.Start)))
            throw new InvalidResourceFilterException();
        return f with { Name = f.Name?.Trim() ?? "" };
    }

    internal bool Matches(int id, string name) => (ItemId == 0 || ItemId == id) &&
        (string.IsNullOrEmpty(Name) || name.Contains(Name, StringComparison.OrdinalIgnoreCase));

    internal static DateTime Utc(DateOnly day) => day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-8);
}

internal sealed partial class GM_PlayerAdminMgr
{
    private const int ResourceSize = 50;
    private static string ItemName(int id) => Items.Value.GetValueOrDefault(id)?.name_cn is { Length: > 0 } name
        ? name : $"未知道具 #{id}";

    internal object GetPlayerResources(long id, ResourceFilter filter, int page) => Inspect(id, _ =>
    {
        var rows = GM_ItemMgr.Instance.ReadForAdmin(id, DateTime.UtcNow)
            .Where(x => x.Quantity > 0)
            .GroupBy(x => x.ItemId)
            .Where(g => filter.Matches(g.Key, ItemName(g.Key)) &&
                (filter.Type == 0 || Items.Value.GetValueOrDefault(g.Key)?.type == filter.Type))
            .OrderBy(g => g.Key).ToArray();
        return new
        {
            playerId = id, total = rows.Length, more = page * ResourceSize < rows.Length,
            rows = rows.Skip((page - 1) * ResourceSize).Take(ResourceSize).Select(g => new
            {
                itemId = g.Key, name = ItemName(g.Key), type = Items.Value.GetValueOrDefault(g.Key)?.type ?? 0,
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
        new(15,"mailmessage","sendTime","id","title","claim_snapshot_json"),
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
            string owner = feed.Source switch { 1 => "id", 15 => "toPlayerId", _ => "player_id" };
            string range = feed.Source switch
            {
                1 => "createTime>=@beginSeconds AND createTime<@endSeconds",
                15 => "sendTime<@endSeconds AND (claimTime>=@beginSeconds OR claimTime=0) AND (claim_snapshot_json IS NOT NULL OR claimTime>0)",
                _ => $"{feed.Time}>=@start AND {feed.Time}<@end"
            };
            string stamp = feed.Source is 1 or 15 ? $"TIMESTAMPADD(SECOND,{feed.Time},CAST('1970-01-01 00:00:00' AS DATETIME))" : feed.Time;
            string gems = feed.Source == 5 ? "gem_instances_json" : "NULL";
            var sql = $"SELECT CAST({feed.Key} AS CHAR) RecordId,{stamp} EventTime,{feed.Detail} Detail," +
                $"{feed.Snapshot} Snapshot,{gems} Gems FROM {feed.Table} WHERE {owner}=@id AND {range} AND {feed.Where}";
            foreach (var row in db.Ado.SqlQuery<Entry>(sql, new { id, start, end, beginSeconds, endSeconds }))
            {
                if (string.IsNullOrWhiteSpace(row.Snapshot)) { missing++; continue; }
                try
                {
                    using var doc = JsonDocument.Parse(row.Snapshot);
                    var root = doc.RootElement;
                    if (feed.Source == 15)
                    {
                        foreach (var claim in root.EnumerateArray())
                        {
                            long time = Field(claim, "ClaimedAt").GetInt64();
                            if (time >= beginSeconds && time < endSeconds)
                                Collect(feed.Source, row, claim, DateTimeOffset.FromUnixTimeSeconds(time).UtcDateTime, filter, events);
                        }
                    }
                    else Collect(feed.Source, row, root, row.EventTime, filter, events);
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or OverflowException or ArgumentOutOfRangeException)
                {
                    missing++;
                }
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
