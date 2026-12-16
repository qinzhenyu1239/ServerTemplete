using System;
using System.Collections.Generic;
using System.Linq;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Core.EntityMgr;
using Game.Core.GM_Equipment;
using Game.Core.GM_MailMessage;
using Game.Core.GM_MonsterAtlas;
using Game.Core.GM_SkillUpgrade;
using Game.Core.GM_Talent;
using Game.Core.GM_Tower;
using Game.Core.GM_Trap;
using Game.Datas.DBEntities;
using Game.Datas.Excels;

namespace Game.Core.GM_PlayerAdmin;

internal sealed partial class GM_PlayerAdminMgr
{
    private const int Size = 20;
    private static int Offset(int page) => (page - 1) * Size;
    private static long? Unix(DateTime? value) => value.HasValue
        ? new DateTimeOffset(DateTime.SpecifyKind(value.Value, DateTimeKind.Utc)).ToUnixTimeSeconds() : null;
    private static List<T> Config<T>() => ExcelUtils.GetConfigDatas<T>(typeof(T).Name);
    private static int Number(string value) => int.TryParse(value, out int n) ? n : 0;
    private static readonly Lazy<Dictionary<int, Item>> Items = new(() => Config<Item>().ToDictionary(i => i.id));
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
            var item = Items.Value.GetValueOrDefault(itemId);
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
        var (mail, items, purged) = GM_MailMsgMgr.Instance.ReadForAdmin(id, ids);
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
                    { id = pair.Key, name = Items.Value.GetValueOrDefault(pair.Key)?.name_cn, count = pair.Value }).ToArray()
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
}
