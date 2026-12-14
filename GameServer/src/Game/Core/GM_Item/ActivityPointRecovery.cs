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

        // Only a write transaction may create a balance or advance its cycle.
        internal long SettleActivityPointQuantityLocked(SqlSugarClient db, long playerId, int itemId,
            DateTime? settlementUtc = null, ItemGrantResult grant = null)
        {
            if (!activityPointCycles.TryGetValue(itemId, out int cycle))
                return LockRewardQuantities(db, playerId, new[] { itemId })[itemId];
            var settled = SettleActivityPointLocked(db, playerId, itemId, cycle, settlementUtc);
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
            SqlSugarClient db, long playerId, int itemId, int cycle, DateTime? settlementUtc = null)
        {
            var row = GetOrCreateRecoveryItemLocked(db, playerId, itemId);
            DateTime now = DateTime.SpecifyKind(settlementUtc ?? db.Ado.SqlQuery<DateTime>("SELECT UTC_TIMESTAMP(6)").Single(), DateTimeKind.Utc);
            long batch = TaskConfiguration.CycleStart(cycle, now);
            long quantity = EffectiveQuantity(row, now);
            SaveRecoveryItem(db, row.id, quantity, now);
            return (quantity, batch);
        }
    }
}
