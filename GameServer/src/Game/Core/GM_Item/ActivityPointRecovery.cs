using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.Db;
using Game.Core.EntityMgr;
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

        // Caller owns the player lock, player row lock and transaction.
        internal long SettleActivityPointQuantityLocked(SqlSugarClient db, long playerId, int itemId, DateTime? settlementUtc = null) =>
            activityPointCycles.TryGetValue(itemId, out int cycle)
                ? SettleActivityPointLocked(db, playerId, itemId, cycle, settlementUtc).Quantity
                : LockRewardQuantities(db, playerId, new[] { itemId })[itemId];

        internal long ReadEffectiveActivityPoints(SqlSugarClient db, long playerId, int itemId, DateTime utc)
        {
            var row = ReadStoredItem(db, playerId, itemId);
            if (row == null) return 0;
            if (activityPointCycles.TryGetValue(itemId, out int cycle) && row.stamina_settled_at.HasValue &&
                DateTime.SpecifyKind(row.stamina_settled_at.Value, DateTimeKind.Utc) <
                    DateTimeOffset.FromUnixTimeSeconds(TaskConfiguration.CycleStart(cycle, utc)).UtcDateTime)
                return 0;
            return checked((long)row.quantity);
        }

        private (long Quantity, long Cycle) SettleActivityPointLocked(
            SqlSugarClient db, long playerId, int itemId, int cycle, DateTime? settlementUtc = null)
        {
            LockRewardQuantities(db, playerId, new[] { itemId });
            var row = db.Ado.SqlQuery<Player_item>(
                "SELECT * FROM player_item WHERE player_id=@playerId AND item_id=@itemId AND affix_id IS NULL FOR UPDATE",
                new { playerId, itemId }).Single();
            DateTime now = DateTime.SpecifyKind(settlementUtc ?? db.Ado.SqlQuery<DateTime>("SELECT UTC_TIMESTAMP(6)").Single(), DateTimeKind.Utc);
            long batch = TaskConfiguration.CycleStart(cycle, now);
            long quantity = checked((long)row.quantity);
            // Existing balances without a cursor become the initial current-cycle balance.
            if (row.stamina_settled_at.HasValue &&
                DateTime.SpecifyKind(row.stamina_settled_at.Value, DateTimeKind.Utc) <
                    DateTimeOffset.FromUnixTimeSeconds(batch).UtcDateTime)
                quantity = 0;
            db.Ado.ExecuteCommand(
                "UPDATE player_item SET quantity=@quantity,stamina_settled_at=@now WHERE player_id=@playerId AND item_id=@itemId AND affix_id IS NULL",
                new { quantity, now, playerId, itemId });
            return (quantity, batch);
        }

        private void SettleActivityPointsForRead(long playerId, IEnumerable<int> itemIds)
        {
            var entity = GM_EntityMgr.Instance.Get(playerId);
            DateTime now = DateTime.UtcNow;
            var due = itemIds.Distinct().Where(id => activityPointCycles.ContainsKey(id) &&
                (entity?.uItem.activityPointCycles == null ||
                 !entity.uItem.activityPointCycles.TryGetValue(id, out long batch) ||
                 batch != TaskConfiguration.CycleStart(activityPointCycles[id], now))).ToArray();
            if (due.Length == 0) return;
            using var db = DBService.Instance.GetGameInstance();
            var quantities = new Dictionary<int, long>();
            var batches = new Dictionary<int, long>();
            try
            {
                db.Ado.BeginTran();
                LockItemPlayer(db, playerId);
                foreach (int id in due)
                {
                    var settled = SettleActivityPointLocked(db, playerId, id, activityPointCycles[id]);
                    quantities[id] = settled.Quantity;
                    batches[id] = settled.Cycle;
                }
                db.Ado.CommitTran();
                SyncCommittedQuantities(playerId, quantities);
                if (entity != null)
                {
                    entity.uItem.activityPointCycles ??= new Dictionary<int, long>();
                    foreach (var pair in batches) entity.uItem.activityPointCycles[pair.Key] = pair.Value;
                }
            }
            catch
            {
                db.Ado.RollbackTran();
                InvalidateItemComponent(playerId);
                throw;
            }
        }
    }
}
