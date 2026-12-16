using System;
using System.Collections.Generic;
using System.Linq;
using Game.Datas.GMEntities;
using Game.Core.GM_Task;
using Game.Datas.DBEntities;
using SqlSugar;

namespace Game.Core.GM_Item
{
    public sealed partial class GM_ItemMgr
    {
        private IReadOnlyDictionary<int, int> activityPointCycles = new Dictionary<int, int>();

        public void ConfigureActivityPoints(IReadOnlyDictionary<int, int> cycles)
        {
            if (cycles.Any(pair => pair.Key <= 0 || pair.Value is < 1 or > 3 ||
                staminaConfigurations.ContainsKey(pair.Key)))
                throw new InvalidOperationException("Invalid or conflicting activity point configuration.");
            activityPointCycles = new Dictionary<int, int>(cycles);
        }

        private Dictionary<int, long> ReadActivityPointCycles(IEnumerable<Player_item> rows)
        {
            var batches = new Dictionary<int, long>();
            foreach (var row in rows)
            {
                if (activityPointCycles.TryGetValue(row.item_id, out int cycle))
                {
                    // Legacy balances with no cursor start in the current cycle.
                    batches[row.item_id] = TaskConfiguration.CycleStart(cycle,
                        DateTime.SpecifyKind(row.stamina_settled_at ?? DateTime.UtcNow, DateTimeKind.Utc));
                }
            }
            return batches;
        }

        // An invalidated positive balance needs its committed cursor. A missing item is already zero.
        private bool HasUntrackedActivityBalance(GM_PlayerEntity entity)
        {
            foreach (int id in activityPointCycles.Keys)
                if (entity.uItem.quantities.TryGetValue(id, out long value) && value > 0 &&
                    entity.uItem.activityPointCycles?.ContainsKey(id) != true)
                    return true;
            return false;
        }

        private long EffectiveQuantity(GM_PlayerEntity entity, int itemId, DateTime utc)
        {
            if (!entity.uItem.quantities.TryGetValue(itemId, out long value) || value == 0) return 0;
            if (activityPointCycles.TryGetValue(itemId, out int cycle) &&
                entity.uItem.activityPointCycles[itemId] < TaskConfiguration.CycleStart(cycle, utc))
                return 0;
            return value;
        }

        // A preview (e.g. red dots) stays read-only. Only an expired positive balance needs a write.
        private void ResetExpiredPoints(long playerId, IEnumerable<int> expired, DateTime utc,
            Action<int, long> updateReadResult = null)
        {
            int[] ids = expired.OrderBy(id => id).ToArray();
            if (ids.Length == 0) return;
            using var db = Db.DBService.Instance.GetGameInstance();
            var quantities = new Dictionary<int, long>();
            var cycles = new Dictionary<int, long>();
            var recovery = new ItemRecoveryBatch();
            db.Ado.BeginTran();
            try
            {
                if (db.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@playerId FOR UPDATE",
                    new { playerId }).Count != 1)
                    throw new InvalidOperationException("Player not found.");
                foreach (int id in ids)
                {
                    // Recheck under the player lock in case a concurrent grant already advanced the cycle.
                    var settled = SettleActivityPointLocked(db, playerId, id, activityPointCycles[id], utc, recovery);
                    quantities[id] = settled.Quantity;
                    cycles[id] = settled.Cycle;
                }
                recovery.Save(db, playerId);
                db.Ado.CommitTran();
            }
            catch
            {
                db.Ado.RollbackTran();
                throw;
            }
            SyncCommittedQuantities(playerId, quantities, activityCycles: cycles);
            if (updateReadResult != null)
                foreach (var pair in quantities) updateReadResult(pair.Key, pair.Value);
        }

        private void ResetExpiredPoints(long playerId, GM_PlayerEntity entity, IEnumerable<int> ids, DateTime utc)
        {
            if (activityPointCycles.Count == 0) return;
            ResetExpiredPoints(playerId, ids.Where(id => activityPointCycles.ContainsKey(id) &&
                entity.uItem.quantities.GetValueOrDefault(id) > 0 && EffectiveQuantity(entity, id, utc) == 0), utc);
        }

        private void ResetExpiredPoints(long playerId, List<Player_item> rows, DateTime utc)
        {
            if (activityPointCycles.Count == 0) return;
            ResetExpiredPoints(playerId, rows.Where(row => row.quantity > 0 && EffectiveQuantity(row, utc) == 0)
                .Select(row => row.item_id), utc, (id, quantity) =>
                {
                    var row = rows.Single(item => item.item_id == id);
                    row.quantity = checked((ulong)quantity);
                    row.stamina_settled_at = utc;
                });
        }

        internal long SettleActivityPointQuantityLocked(SqlSugarClient db, long playerId, int itemId,
            DateTime? settlementUtc = null, ItemGrantResult grant = null, ItemRecoveryBatch recovery = null)
        {
            if (!activityPointCycles.TryGetValue(itemId, out int cycle))
                return LockRewardQuantities(db, playerId, new[] { itemId })[itemId];
            var settled = SettleActivityPointLocked(db, playerId, itemId, cycle, settlementUtc, recovery);
            if (grant != null) (grant.ActivityCycles ??= new())[itemId] = settled.Cycle;
            return settled.Quantity;
        }

        internal long ReadEffectiveActivityPoints(SqlSugarClient db, long playerId, int itemId, DateTime utc) =>
            EffectiveQuantity(ReadStoredItem(db, playerId, itemId), utc);

        private long EffectiveQuantity(Player_item row, DateTime utc)
        {
            if (row == null) return 0;
            if (activityPointCycles.TryGetValue(row.item_id, out int cycle) && row.stamina_settled_at.HasValue &&
                DateTime.SpecifyKind(row.stamina_settled_at.Value, DateTimeKind.Utc) <
                    DateTimeOffset.FromUnixTimeSeconds(TaskConfiguration.CycleStart(cycle, utc)).UtcDateTime)
                return 0;
            return checked((long)row.quantity);
        }

        private (long Quantity, long Cycle) SettleActivityPointLocked(
            SqlSugarClient db, long playerId, int itemId, int cycle, DateTime? settlementUtc, ItemRecoveryBatch recovery)
        {
            var row = GetOrCreateRecoveryItemLocked(db, playerId, itemId);
            DateTime now = DateTime.SpecifyKind(settlementUtc ?? db.Ado.SqlQuery<DateTime>("SELECT UTC_TIMESTAMP(6)").Single(), DateTimeKind.Utc);
            long batch = TaskConfiguration.CycleStart(cycle, now);
            long quantity = EffectiveQuantity(row, now);
            if (row.stamina_settled_at == null || row.stamina_settled_at < DateTimeOffset.FromUnixTimeSeconds(batch).UtcDateTime)
                SaveRecoveryItem(db, row.id, quantity, now);
            if (quantity != checked((long)row.quantity))
            {
                var records = recovery ?? new ItemRecoveryBatch();
                records.Add(cycle switch
                {
                    1 => RecoveryType.DailyReset,
                    2 => RecoveryType.WeeklyReset,
                    3 => RecoveryType.MonthlyReset,
                    _ => throw new InvalidOperationException("Unexpected activity cycle.")
                }, itemId, checked((long)row.quantity), quantity);
                if (recovery == null) records.Save(db, playerId);
            }
            return (quantity, batch);
        }
    }
}
