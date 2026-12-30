using Game.Core.GM_Config;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Gem;
using Game.Core.GM_MailMessage;
using Game.Core.GM_Task;
using Game.Datas.DBEntities;
using Game.Datas.Excels;
using Game.Datas.GMEntities;
using SqlSugar;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System;

namespace Game.Core.GM_Item
{
    /// <summary>
    /// Owns shared inventory loading, item-use transactions and reward application.
    /// Other gameplay managers may apply rewards inside their own player transaction.
    /// </summary>
    public sealed partial class GM_ItemMgr
    {
        public static readonly GM_ItemMgr Instance = new GM_ItemMgr();
        internal const int DiamondItemId = 10092;
        internal const int StaminaItemId = 10027;
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        private ItemUseConfiguration useConfiguration
        { get => GM_ConfigMgr.Instance.Current.ItemUse; set => GM_ConfigMgr.Instance.Writable.ItemUse = value; }
        private IReadOnlyDictionary<int, StaminaRecoveryConfiguration> staminaConfigurations
        { get => GM_ConfigMgr.Instance.Current.Stamina; set => GM_ConfigMgr.Instance.Writable.Stamina = value; }

        private GM_ItemMgr() { }

        public void ConfigureUse(ItemUseConfiguration configuration) => useConfiguration = configuration;
        public void ConfigureStamina(IEnumerable<StaminaRecoveryConfiguration> configurations) =>
            staminaConfigurations = configurations == null
                ? new Dictionary<int, StaminaRecoveryConfiguration>()
                : configurations.ToDictionary(configuration => configuration.ItemId);

        // Keep the configured grant separate from the daily refill for the inventory audit.
        internal static List<Player_item> BuildInitialBalances(long playerId,
            IReadOnlyDictionary<int, long> grants, IEnumerable<StaminaRecoveryConfiguration> rules,
            DateTime utcNow, ItemRecoveryBatch recovery)
        {
            var rows = grants.ToDictionary(pair => pair.Key, pair => new Player_item
            {
                player_id = playerId, item_id = pair.Key, quantity = checked((ulong)pair.Value)
            });
            foreach (var rule in rules)
            {
                long before = grants.GetValueOrDefault(rule.ItemId);
                // Natural recovery below the cap still starts on first use.
                if (rule.RecoverySeconds > 0 && before < rule.NaturalCap) continue;

                if (!rows.TryGetValue(rule.ItemId, out var row))
                    rows.Add(rule.ItemId, row = new Player_item { player_id = playerId, item_id = rule.ItemId });
                if (before < rule.NaturalCap)
                {
                    var result = StaminaRecoveryCalculator.SettleForSnapshot(rule,
                        new StaminaSettlementState { Quantity = before }, utcNow);
                    row.quantity = checked((ulong)result.Quantity);
                    recovery.Add(RecoveryType.DailyRefill, rule.ItemId, before, result.Quantity);
                }
                row.stamina_settled_at = utcNow;
            }
            return rows.Values.ToList();
        }

        public void EnsureLoaded(GM_PlayerEntity entity)
        {
            if (entity.uItem.quantities == null || HasUntrackedActivityBalance(entity))
                ReloadItemComponent(entity);
            entity.uItem.usedItemIds ??= new HashSet<int>();
        }

        // Called once under the player lock when binding an existing player.
        internal void LoadBindingInventory(GM_PlayerEntity entity)
        {
            using var dbLease = DBService.Instance.RentGame();
            long playerId = entity.uPlayer.playerInfo.id;
            var rows = dbLease.Client.Queryable<Player_item>().Where(item => item.player_id == playerId).ToList();
            var gems = rows.Where(row => row.affix_id != null && row.quantity > 0).ToArray();
            rows.RemoveAll(row => row.affix_id != null);
            PopulateItems(entity, rows);
            entity.uGem.bindingRows = gems;
        }

        public void ReloadItemComponent(GM_PlayerEntity entity)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            var rows = db.Queryable<Player_item>()
                .Where(item => item.player_id == entity.uPlayer.playerInfo.id && item.affix_id == null)
                .ToList();
            PopulateItems(entity, rows);
        }

        internal void PopulateItems(GM_PlayerEntity entity, List<Player_item> rows)
        {
            entity.uItem.quantities = rows.ToDictionary(
                item => item.item_id, item => checked((long)item.quantity));
            entity.uItem.usedItemIds = rows.Where(item => item.quantity > 0 && item.is_on_use)
                .Select(item => item.item_id).ToHashSet();
            entity.uItem.staminaStates = rows.Where(item => staminaConfigurations.ContainsKey(item.item_id))
                .ToDictionary(item => item.item_id, ReadStaminaState);
            entity.uItem.activityPointCycles = ReadActivityPointCycles(rows);
        }

        public Dictionary<int, long> GetQuantities(long playerId, params int[] itemIds)
        {
            using var lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter()) return GetQuantitiesLocked(playerId, itemIds, DateTime.UtcNow, settleExpired: true);
        }

        // The activity manager already holds the player lock and has selected a cycle at utc.
        internal Dictionary<int, long> GetQuantitiesLocked(long playerId, int[] itemIds, DateTime utc, bool settleExpired = false)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null)
            {
                EnsureLoaded(entity);
                if (settleExpired) ResetExpiredPoints(playerId, entity, itemIds, utc);
                return itemIds.ToDictionary(
                    itemId => itemId,
                    itemId => EffectiveQuantity(entity, itemId, utc));
            }

            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            var rows = db.Queryable<Player_item>()
                .Where(item => item.player_id == playerId && item.affix_id == null && itemIds.Contains(item.item_id))
                .ToList();
            if (settleExpired) ResetExpiredPoints(playerId, rows, utc);
            var stored = rows.ToDictionary(item => item.item_id, item => EffectiveQuantity(item, utc));
            return itemIds.ToDictionary(
                itemId => itemId,
                itemId => stored.TryGetValue(itemId, out long value) ? value : 0);
        }

        internal BaseSkinChangeStatus SetBaseSkin(long playerId, int targetItemId, int[] skinItemIds)
        {
            using var lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter())
            {
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                try
                {
                    db.Ado.BeginTran();
                    if (db.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@id FOR UPDATE",
                            new SugarParameter("@id", playerId)).Count != 1)
                        throw new InvalidOperationException("Player not found.");

                    if (targetItemId != 0 && ReadStoredItem(db, playerId, targetItemId)?.quantity is not > 0)
                    {
                        db.Ado.RollbackTran();
                        return BaseSkinChangeStatus.NotOwned;
                    }

                    if (skinItemIds.Length != 0)
                    {
                        // The same player row lock serializes shop grants and skin changes.
                        db.Updateable<Player_item>()
                            .SetColumns(row => row.is_on_use == false)
                            .Where(row => row.player_id == playerId && row.affix_id == null &&
                                row.is_on_use && row.item_id != targetItemId && skinItemIds.Contains(row.item_id))
                            .ExecuteCommand();
                    }
                    if (targetItemId != 0)
                        db.Updateable<Player_item>()
                            .SetColumns(row => row.is_on_use == true)
                            .Where(row => row.player_id == playerId && row.affix_id == null &&
                                row.item_id == targetItemId && row.quantity > 0 && !row.is_on_use)
                            .ExecuteCommand();

                    db.Ado.CommitTran();
                    var used = GM_EntityMgr.Instance.Get(playerId)?.uItem.usedItemIds;
                    if (used != null)
                    {
                        used.ExceptWith(skinItemIds);
                        if (targetItemId != 0) used.Add(targetItemId);
                    }
                    return BaseSkinChangeStatus.Success;
                }
                catch (Exception exception)
                {
                    try { db.Ado.RollbackTran(); }
                    catch (Exception rollbackException) { logger.Error(rollbackException); }
                    InvalidateItemComponent(playerId);
                    logger.Error(exception, $"Failed to set base skin for player {playerId}.");
                    return BaseSkinChangeStatus.Failed;
                }
            }
        }

        public long GetQuantity(long playerId, int itemId) =>
            GetQuantities(playerId, itemId)[itemId];

        internal Player_item ReadStoredItem(SqlSugarClient db, long playerId, int itemId) =>
            db.Queryable<Player_item>().Where(row => row.player_id == playerId &&
                row.item_id == itemId && row.affix_id == null).First();

        public ItemInventoryResult GetAllItems(long playerId)
        {
            using PlayerOperationLock.Lease playerLock = PlayerOperationLock.Acquire(playerId);
            using (playerLock.Enter())
            {
                return GetAllItemsLocked(playerId);
            }
        }

        private ItemInventoryResult GetAllItemsLocked(long playerId, bool includeTimers = false)
        {
            try
            {
                SettleStaminaForSnapshot(playerId);
                var entity = GM_EntityMgr.Instance.Get(playerId);
                if (entity != null)
                {
                    EnsureLoaded(entity);
                    var utc = DateTime.UtcNow;
                    ResetExpiredPoints(playerId, entity, activityPointCycles.Keys, utc);
                    if (includeTimers && entity.InventoryBaseline is { } previous &&
                        MatchesInventory(entity, previous.Items, utc))
                        return previous;
                }
                return new ItemInventoryResult
                {
                    Status = ItemInventoryStatus.Success,
                    Items = ReadAllItems(playerId, includeTimers).Where(item => item.Quantity > 0 || item.NextRecoveryTime > 0)
                        .OrderBy(item => item.ItemId).ThenBy(item => item.InstanceUid).ToList()
                };
            }
            catch (Exception exception)
            {
                InvalidateItemComponent(playerId);
                logger.Error(exception, $"Failed to load inventory for player {playerId}.");
                return new ItemInventoryResult { Status = ItemInventoryStatus.Failed };
            }
        }

        // The published list is immutable. Validate against live components, including
        // use flags and recovery cursors, without constructing or sorting a second bag.
        private bool MatchesInventory(GM_PlayerEntity entity, IReadOnlyList<PlayerItemSnapshot> rows, DateTime utc)
        {
            var items = entity.uItem;
            var gems = entity.uGem;
            if (!gems.isLoaded || gems.instances == null) return false;
            int count = items.quantities.Count + gems.instances.Count;
            if (rows.Count != count)
            {
                // Depleted balances without a recovery timer are omitted on the wire.
                foreach (var pair in items.quantities)
                    if (pair.Value <= 0 && Timer(pair.Key) == 0) count--;
                if (rows.Count != count) return false;
            }
            foreach (var row in rows)
            {
                if (row.InstanceUid > 0)
                {
                    if (!gems.instances.TryGetValue(row.InstanceUid, out var gem) ||
                        gem.ItemId != row.ItemId || gem.AffixId != row.AffixId || gem.IsOnUse != row.IsOnUse)
                        return false;
                }
                else if (!items.quantities.ContainsKey(row.ItemId) ||
                    EffectiveQuantity(entity, row.ItemId, utc) != row.Quantity ||
                    items.usedItemIds.Contains(row.ItemId) != row.IsOnUse ||
                    Timer(row.ItemId) != row.NextRecoveryTime) return false;
            }
            return true;

            long Timer(int id) => items.staminaStates != null &&
                items.staminaStates.TryGetValue(id, out var state) &&
                staminaConfigurations.TryGetValue(id, out var rule) ? RecoveryDeadline(rule, state) : 0;
        }

        private IReadOnlyList<PlayerItemSnapshot> ReadAllItems(long playerId, bool includeTimers)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            DateTime utc = DateTime.UtcNow;
            if (entity != null)
            {
                var rules = staminaConfigurations;
                var states = entity.uItem.staminaStates;
                List<PlayerItemSnapshot> items = entity.uItem.quantities.Select(item => new PlayerItemSnapshot
                {
                    ItemId = item.Key, Quantity = EffectiveQuantity(entity, item.Key, utc),
                    NextRecoveryTime = includeTimers && states != null &&
                        rules.TryGetValue(item.Key, out var rule) && states.TryGetValue(item.Key, out var state)
                            ? RecoveryDeadline(rule, state) : 0,
                    IsOnUse = entity.uItem.usedItemIds.Contains(item.Key)
                }).ToList();
                items.AddRange(GM_GemMgr.Instance.GetInstancesForInventory(playerId).Select(gem =>
                    new PlayerItemSnapshot
                    {
                        InstanceUid = gem.InstanceUid,
                        ItemId = gem.ItemId,
                        AffixId = gem.AffixId,
                        Quantity = 1,
                        IsOnUse = gem.IsOnUse
                    }));
                return items;
            }

            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            var rows = db.Queryable<Player_item>()
                .Where(item => item.player_id == playerId && item.affix_id == null).ToList();
            ResetExpiredPoints(playerId, rows, utc);
            List<PlayerItemSnapshot> normalItems = rows
                .Select(item => new PlayerItemSnapshot
                {
                    ItemId = item.item_id,
                    Quantity = EffectiveQuantity(item, utc),
                    IsOnUse = item.is_on_use
                }).ToList();
            normalItems.AddRange(GM_GemMgr.Instance.GetInstancesForInventory(playerId).Select(gem =>
                new PlayerItemSnapshot
                {
                    InstanceUid = gem.InstanceUid,
                    ItemId = gem.ItemId,
                    AffixId = gem.AffixId,
                    Quantity = 1,
                    IsOnUse = gem.IsOnUse
                }));
            return normalItems;
        }

        private static void InvalidateItemComponent(long playerId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null) entity.uItem = default;
        }

        private void SettleStaminaForSnapshot(long playerId)
        {
            if (staminaConfigurations.Count == 0) return;
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null) EnsureLoaded(entity);
            DateTime now = DateTime.UtcNow;
            StaminaRecoveryConfiguration[] configurations = staminaConfigurations.Values
                .Where(configuration => NeedsStaminaSettlement(entity, configuration, now))
                .OrderBy(configuration => configuration.ItemId).ToArray();
            if (configurations.Length == 0) return;

            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            bool transactionStarted = false;
            try
            {
                db.Ado.BeginTran();
                transactionStarted = true;
                if (db.Ado.SqlQuery<long>(
                    "SELECT id FROM player WHERE id=@pid FOR UPDATE",
                    new { pid = playerId }).Count != 1)
                {
                    db.Ado.CommitTran();
                    return;
                }

                DateTime settlementUtc = db.Ado.SqlQuery<DateTime>("SELECT UTC_TIMESTAMP(6)").Single();
                var results = new Dictionary<int, StaminaSettlementResult>();
                var recovery = new ItemRecoveryBatch();
                foreach (StaminaRecoveryConfiguration configuration in configurations)
                {
                    results[configuration.ItemId] = SettleConfiguredStaminaLocked(
                        db, playerId, configuration, recovery, settlementUtc);
                }
                recovery.Save(db, playerId);
                var progress = RecordStaminaGainLocked(db, playerId, recovery.StaminaGained, settlementUtc);
                db.Ado.CommitTran();
                transactionStarted = false;
                progress.Publish(notifyClient: true);
                if (entity == null) return;
                entity.uItem.staminaStates ??= new Dictionary<int, StaminaSettlementState>();
                foreach (var pair in results)
                {
                    SyncItemQuantity(entity, pair.Key, pair.Value.Quantity);
                    entity.uItem.staminaStates[pair.Key] = new StaminaSettlementState
                    {
                        Quantity = pair.Value.Quantity,
                        SettledAtUtc = pair.Value.SettledAtUtc
                    };
                }
            }
            catch
            {
                if (transactionStarted)
                {
                    try { db.Ado.RollbackTran(); }
                    catch (Exception rollbackException) { logger.Error(rollbackException); }
                }
                throw;
            }
        }

        private static bool NeedsStaminaSettlement(
            GM_PlayerEntity entity, StaminaRecoveryConfiguration configuration, DateTime now)
        {
            int itemId = configuration.ItemId;
            if (entity?.uItem.staminaStates == null ||
                !entity.uItem.staminaStates.TryGetValue(itemId, out StaminaSettlementState state) ||
                !entity.uItem.quantities.TryGetValue(itemId, out long quantity) ||
                quantity != state.Quantity)
                return true;

            // Legacy full balances may not have a cursor. There is no recovery
            // to persist or timer to display. The first debit settles under the
            // row lock and starts its own cursor, so no elapsed time is banked.
            if (state.SettledAtUtc == null && quantity >= configuration.NaturalCap)
                return false;

            StaminaSettlementResult next = StaminaRecoveryCalculator.SettleForSnapshot(configuration, state, now);
            return next.Quantity != state.Quantity || next.SettledAtUtc != state.SettledAtUtc;
        }

        // Caller owns the player row lock and transaction. Keep the recovery cursor
        // with the balance so a committed spend doesn't force a second settlement.
        internal readonly record struct StaminaDebit(int ItemId, long Before, long After, DateTime? Cursor,
            GM_TaskMgr.PendingProgress TaskChanges = default);

        internal void SyncCommittedDebit(long playerId, StaminaDebit debit)
        {
            debit.TaskChanges.Publish(notifyClient: true);
            SyncCommittedQuantities(playerId, new Dictionary<int, long> { [debit.ItemId] = debit.After },
                staminaCursors: debit.Cursor is DateTime cursor
                    ? new Dictionary<int, DateTime> { [debit.ItemId] = cursor } : null);
        }

        private static GM_TaskMgr.PendingProgress RecordStaminaGainLocked(
            SqlSugarClient db, long playerId, long gained, DateTime? utc = null)
        {
            if (gained <= 0 || !GM_TaskMgr.Instance.TracksTaskType(21)) return default;
            return GM_TaskMgr.Instance.ApplyTaskProgressLockedForPlayerId(
                db, playerId, utc ?? DateTime.UtcNow, new TaskProgressEvent(21, gained));
        }

        private sealed class DebitBalance
        {
            public int Affected { get; set; }
            public long Remaining { get; set; }
        }

        internal StaminaDebit SpendStaminaLocked(SqlSugarClient db, long playerId, int itemId, long cost)
        {
            if (cost < 0) throw new ArgumentOutOfRangeException(nameof(cost));
            if (staminaConfigurations.TryGetValue(itemId, out var rule))
            {
                var recovery = new ItemRecoveryBatch();
                var settled = SettleConfiguredStaminaLocked(db, playerId, rule, recovery, cost: cost);
                recovery.Save(db, playerId);
                var progress = RecordStaminaGainLocked(db, playerId, recovery.StaminaGained);
                long after = settled.Quantity >= cost ? settled.Quantity - cost : settled.Quantity;
                return new(itemId, settled.Quantity, after, settled.SettledAtUtc, progress);
            }

            return DebitOrdinaryItemLocked(db, playerId, itemId, cost);
        }

        private static StaminaDebit DebitOrdinaryItemLocked(SqlSugarClient db, long playerId, int itemId, long cost)
        {
            // For non-recovering balances the guarded UPDATE locks the row. Read the
            // resulting balance and affected count on this transaction's connection.
            EnsureAggregateItem(db, playerId, itemId);
            var balance = db.Ado.SqlQuery<DebitBalance>(
                "UPDATE player_item SET quantity=quantity-@cost WHERE player_id=@playerId " +
                "AND aggregate_item_id=@itemId AND quantity>=@cost AND @cost>0; " +
                "SELECT ROW_COUNT() AS Affected,quantity AS Remaining FROM player_item " +
                "WHERE player_id=@playerId AND aggregate_item_id=@itemId FOR UPDATE",
                new { playerId, itemId, cost }).Single();
            if (balance.Affected == 0 && (cost == 0 || balance.Remaining < cost))
                return new(itemId, balance.Remaining, balance.Remaining, null);
            if (balance.Affected != 1) throw new InvalidOperationException("Item deduction failed.");
            return new(itemId, checked(balance.Remaining + cost), balance.Remaining, null);
        }

        public long SettleStaminaQuantityLocked(
            SqlSugarClient db, long playerId, int itemId)
        {
            if (!staminaConfigurations.ContainsKey(itemId))
                return LockRewardQuantities(db, playerId, new[] { itemId })[itemId];
            return SpendStaminaLocked(db, playerId, itemId, 0).Before;
        }

        private StaminaSettlementResult SettleConfiguredStaminaLocked(
            SqlSugarClient db,
            long playerId,
            StaminaRecoveryConfiguration configuration,
            ItemRecoveryBatch recovery, DateTime? snapshotUtc = null, long cost = 0)
        {
            var (row, now) = GetOrCreateRecoveryItemLocked(db, playerId, configuration.ItemId, snapshotUtc);
            StaminaSettlementState state = ReadStaminaState(row);
            StaminaSettlementResult result = snapshotUtc.HasValue
                ? StaminaRecoveryCalculator.SettleForSnapshot(configuration, state, snapshotUtc.Value)
                : StaminaRecoveryCalculator.Settle(configuration, state, now);

            if (cost > 0 && result.Quantity >= cost)
            {
                // The locked row contains the pre-recovery balance. Persist both
                // changes in one statement, but audit the full recovery below.
                long final = result.Quantity - cost;
                if (state.Quantity != final || state.SettledAtUtc != result.SettledAtUtc)
                {
                    int changed = db.Ado.ExecuteCommand(
                        "UPDATE player_item SET quantity=@final,stamina_settled_at=@cursor WHERE id=@id AND quantity=@before",
                        new { final, cursor = result.SettledAtUtc, row.id, before = state.Quantity });
                    if (changed != 1) throw new InvalidOperationException("Stamina balance changed during deduction.");
                }
            }
            else if (state.Quantity != result.Quantity || state.SettledAtUtc != result.SettledAtUtc)
                SaveRecoveryItem(db, row.id, result.Quantity, result.SettledAtUtc);
            if (state.Quantity != result.Quantity)
            {
                recovery.Add(result.DailyResetApplied ? RecoveryType.DailyRefill : RecoveryType.Natural,
                    configuration.ItemId, state.Quantity, result.Quantity);
            }
            return result;
        }

        private static StaminaSettlementState ReadStaminaState(Player_item row) => new()
        {
            Quantity = checked((long)row.quantity),
            SettledAtUtc = row.stamina_settled_at
        };

        // The caller locks the player row before any recovery lookup or write.
        private static (Player_item Row, DateTime Utc) GetOrCreateRecoveryItemLocked(
            SqlSugarClient db, long playerId, int itemId, DateTime? snapshotUtc)
        {
            var key = new { playerId, itemId };
            const string select = "SELECT * FROM player_item WHERE player_id=@playerId AND aggregate_item_id=@itemId";
            EnsureAggregateItem(db, playerId, itemId);
            if (snapshotUtc.HasValue)
                return (db.Ado.SqlQuery<Player_item>(select + " FOR UPDATE", key).Single(), snapshotUtc.Value);
            // Sample database time after acquiring the row lock, even if the lock waited.
            var locked = db.Ado.SqlQuery<Player_item, SettlementClock>(
                select + " FOR UPDATE; SELECT UTC_TIMESTAMP(6) AS ClockUtc", key);
            return (locked.Item1.Single(), locked.Item2.Single().ClockUtc);
        }

        private sealed class SettlementClock
        {
            public DateTime ClockUtc { get; set; }
        }

        // Caller holds the player row lock. A locking read of a missing key under
        // REPEATABLE READ would lock the gap before we try to insert into it.
        private static void EnsureAggregateItem(SqlSugarClient db, long playerId, int itemId)
        {
            // Only skip discovery. Locking reads and guarded debits still verify the balance.
            if (GM_EntityMgr.Instance.Get(playerId)?.uItem.quantities?.GetValueOrDefault(itemId) > 0)
                return;
            var key = new { playerId, itemId };
            if (db.Ado.SqlQuery<int>(
                "SELECT 1 FROM player_item WHERE player_id=@playerId AND aggregate_item_id=@itemId", key).Count != 0)
                return;

            InsertMissingAggregate(db, playerId, itemId);
        }

        private static void InsertMissingAggregate(SqlSugarClient db, long playerId, int itemId)
        {
            // A snapshot predating the player lock can miss a committed row.
            // Preserve its quantity and let the caller read the current value FOR UPDATE.
            db.Ado.ExecuteCommand(
                "INSERT INTO player_item(player_id,item_id,quantity) VALUES(@playerId,@itemId,0) " +
                "ON DUPLICATE KEY UPDATE quantity=quantity", new { playerId, itemId });
        }

        private static void SaveRecoveryItem(SqlSugarClient db, ulong id, long quantity, DateTime? settledAt)
        {
            if (db.Ado.ExecuteCommand(
                "UPDATE player_item SET quantity=@quantity,stamina_settled_at=@settledAt WHERE id=@id",
                new { id, quantity, settledAt }) < 0)
                throw new InvalidOperationException("Failed to persist item recovery.");
        }

        // Caller owns the player lock and transaction. Affixed gems are separate instances.
        public Dictionary<int, long> LockRewardQuantities(SqlSugarClient db, long playerId, IEnumerable<int> itemIds)
        {
            var result = new Dictionary<int, long>();
            var ids = itemIds.Distinct().OrderBy(id => id).ToArray();
            if (ids.Length == 1)
            {
                int id = ids[0];
                EnsureAggregateItem(db, playerId, id);
                result[id] = db.Ado.SqlQuery<long>("SELECT quantity FROM player_item WHERE player_id=@pid AND aggregate_item_id=@id FOR UPDATE",
                    new { pid = playerId, id }).Single();
                return result;
            }
            foreach (var batch in ids.Chunk(256))
            {
                // Discover missing keys without taking gap locks. Only the subsequent
                // locking read supplies balances, including earlier writes in this transaction.
                var names = batch.Select((_, index) => $"@id{index}").ToArray();
                var values = batch.Select((id, index) => new SugarParameter(names[index], id))
                    .Append(new SugarParameter("@playerId", playerId)).ToArray();
                string filter = " FROM player_item WHERE player_id=@playerId AND aggregate_item_id IN (" +
                    string.Join(",", names) + ")";
                var cached = GM_EntityMgr.Instance.Get(playerId)?.uItem.quantities;
                if (cached == null || !batch.All(id => cached.GetValueOrDefault(id) > 0))
                {
                    var existing = db.Ado.SqlQuery<int>("SELECT aggregate_item_id" + filter, values).ToHashSet();
                    var missing = batch.Where(id => !existing.Contains(id)).ToArray();
                    if (missing.Length == 1)
                        InsertMissingAggregate(db, playerId, missing[0]);
                    else if (missing.Length > 1)
                    {
                        // The snapshot may predate the player lock. Never overwrite a
                        // concurrent grant, and always re-read balances under lock below.
                        var rowsToInsert = missing.Select((_, i) => $"(@playerId,@missing{i},0)");
                        var args = missing.Select((id, i) => new SugarParameter($"@missing{i}", id))
                            .Append(new SugarParameter("@playerId", playerId)).ToArray();
                        db.Ado.ExecuteCommand("INSERT INTO player_item(player_id,item_id,quantity) VALUES " +
                            string.Join(",", rowsToInsert) + " ON DUPLICATE KEY UPDATE quantity=quantity", args);
                    }
                }
                var rows = db.Ado.SqlQuery<Player_item>("SELECT item_id,quantity" + filter +
                    " ORDER BY aggregate_item_id FOR UPDATE", values);
                foreach (var row in rows) result.Add(row.item_id, checked((long)row.quantity));
                if (rows.Count != batch.Length || batch.Any(id => !result.ContainsKey(id)))
                    throw new InvalidOperationException("Incomplete locked inventory.");
            }
            return result;
        }

        // The caller publishes the pending progress only after the entire purchase or upgrade commits.
        internal long DeductItemLocked(SqlSugarClient db, long playerId, int itemId, long amount,
            ref GM_TaskMgr.PendingProgress spending, DateTime? utc = null)
        {
            long remaining = DeductBalanceLocked(db, playerId, itemId, amount, ref spending);
            if (remaining >= 0 && itemId == DiamondItemId && GM_TaskMgr.Instance.TracksTaskType(34))
            {
                var progress = GM_TaskMgr.Instance.ApplyTaskProgressLockedForPlayerId(
                    db, playerId, utc ?? DateTime.UtcNow, new TaskProgressEvent(34, amount));
                spending = spending.Append(progress);
            }
            return remaining;
        }

        private long DeductBalanceLocked(SqlSugarClient db, long playerId, int itemId, long amount,
            ref GM_TaskMgr.PendingProgress spending)
        {
            if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount));
            if (staminaConfigurations.ContainsKey(itemId))
            {
                var debit = SpendStaminaLocked(db, playerId, itemId, amount);
                spending = spending.Append(debit.TaskChanges);
                return debit.Before >= amount ? debit.After : -1;
            }
            if (!activityPointCycles.ContainsKey(itemId))
            {
                var debit = DebitOrdinaryItemLocked(db, playerId, itemId, amount);
                return debit.Before >= amount ? debit.After : -1;
            }
            long current = SettleActivityPointQuantityLocked(db, playerId, itemId);
            if (current < amount) return -1;
            int affected = db.Ado.ExecuteCommand(
                "UPDATE player_item SET quantity=quantity-@amount WHERE player_id=@pid AND aggregate_item_id=@id AND quantity>=@amount",
                new { amount, pid = playerId, id = itemId });
            if (affected != 1) throw new InvalidOperationException("Item deduction failed.");
            return current - amount;
        }

        // Caller owns the player lock and SQL transaction. No component changes until commit.
        public ItemGrantResult GrantRewardsLocked(SqlSugarClient db, long playerId,
            IReadOnlyDictionary<int, long> additions, DateTime? settlementUtc = null, bool deliverOverflowByMail = true) =>
            GrantBatchLocked(db, playerId, additions.Select(pair => (pair.Key, pair.Value, (ItemGrantResult)null)),
                settlementUtc, deliverOverflowByMail);

        // Keep a single inventory write batch while attributing nested drops to their source mail.
        internal ItemGrantResult GrantBatchLocked(SqlSugarClient db, long playerId,
            IEnumerable<(int ItemId, long Amount, ItemGrantResult Receipt)> additions,
            DateTime? settlementUtc = null, bool deliverOverflowByMail = false)
        {
            var result = new ItemGrantResult();
            var recovery = new ItemRecoveryBatch();
            var gemGrants = new List<(Item Item, long Quantity, ItemGrantResult Receipt)>();
            int expanded = 0;
            var ordered = additions.OrderBy(item => item.ItemId).ToArray();
            // Mixed drops frequently include XP. Pre-lock only the ordinary balances,
            // then apply each grant in its original order, including nested receipts.
            if (ordered.Length > 1 && ordered[0].ItemId != ordered[^1].ItemId)
            {
                var ordinary = ordered.Where(entry => entry.Amount > 0)
                    .Select(entry => entry.ItemId).Distinct()
                    .Where(id => id != Game.Core.GM_BaseProgress.GM_BaseProgressMgr.ExperienceItemId &&
                        !staminaConfigurations.ContainsKey(id) && !activityPointCycles.ContainsKey(id) &&
                        GM_ConfigMgr.Instance.Get<Item>(id.ToString()) is Item { type: not (4 or 7), ItemMAX: >= 0 })
                    .ToArray();
                if (ordinary.Length > 1)
                    foreach (var pair in LockRewardQuantities(db, playerId, ordinary))
                        result.Quantities.Add(pair.Key, pair.Value);
            }
            foreach (var entry in ordered)
                Grant(entry.ItemId, entry.Amount, new HashSet<int>(), entry.Receipt);
            recovery.Save(db, playerId);
            if (result.Rewards.TryGetValue(Game.Core.GM_BaseProgress.GM_BaseProgressMgr.ExperienceItemId, out long exp))
                result.BaseProgress = Game.Core.GM_BaseProgress.GM_BaseProgressMgr.Instance.GrantExperienceLocked(db, playerId, exp);
            foreach (var batch in result.Quantities.OrderBy(item => item.Key).Chunk(1000))
            {
                var parameters = new List<SugarParameter> { new SugarParameter("@playerId", playerId) };
                var itemIds = new string[batch.Length];
                var quantities = new string[batch.Length];
                for (int index = 0; index < batch.Length; index++)
                {
                    itemIds[index] = $"@item{index}";
                    quantities[index] = $"WHEN @item{index} THEN @quantity{index}";
                    parameters.Add(new SugarParameter(itemIds[index], batch[index].Key));
                    parameters.Add(new SugarParameter($"@quantity{index}", batch[index].Value));
                }
                int affected = db.Ado.ExecuteCommand(
                    "UPDATE player_item SET quantity=CASE item_id " + string.Join(" ", quantities) +
                    " END WHERE player_id=@playerId AND aggregate_item_id IN (" + string.Join(",", itemIds) + ")",
                    parameters.ToArray());
                // MySQL affected-row mode can report zero when an existing quantity is unchanged.
                if (affected < 0 || affected > batch.Length) throw new InvalidOperationException("Invalid item update count.");
            }
            if (gemGrants.Count > 0)
            {
                var gemGrant = GM_GemMgr.Instance.GrantRandomGemsLocked(db, playerId,
                    gemGrants.Select(g => (g.Item, g.Quantity)), settlementUtc);
                result.Gems.AddRange(gemGrant.Instances);
                result.TasksChanged = gemGrant.TasksChanged;
                // The instances are in insertion order, including across batches.
                int index = 0;
                foreach (var (item, quantity, receipt) in gemGrants)
                {
                    AddReward(item.id, quantity, receipt);
                    for (long i = 0; i < quantity; i++)
                    {
                        var gem = result.Gems[index++];
                        if (gem.ItemId != item.id) throw new InvalidOperationException("Unexpected gem grant order.");
                        receipt?.Gems.Add(gem);
                    }
                }
            }
            // Count only accepted grants plus recovery settled before the grant. Overflow counts on collection.
            long gained = checked(recovery.StaminaGained + result.Rewards.GetValueOrDefault(StaminaItemId));
            result.TasksChanged |= RecordStaminaGainLocked(db, playerId, gained, settlementUtc).Count > 0;
            if (deliverOverflowByMail && result.Overflow.Count > 0)
                GM_MailMsgMgr.InsertOverflowLocked(db, playerId, result.Overflow);
            return result;

            void AddReward(int id, long amount, ItemGrantResult receipt)
            {
                result.Rewards[id] = checked(result.Rewards.GetValueOrDefault(id) + amount);
                if (receipt != null)
                    receipt.Rewards[id] = checked(receipt.Rewards.GetValueOrDefault(id) + amount);
            }

            void Grant(int id, long amount, HashSet<int> path, ItemGrantResult receipt)
            {
                if (amount <= 0) throw new ItemRewardConfigurationException("Reward quantities must be positive.");
                var item = GM_ConfigMgr.Instance.Get<Item>(id.ToString()) as Item ??
                    throw new ItemRewardConfigurationException($"Unknown item {id}.");
                if (id == Game.Core.GM_BaseProgress.GM_BaseProgressMgr.ExperienceItemId)
                {
                    AddReward(id, amount, receipt);
                    return;
                }
                if (item.ItemMAX < 0) throw new ItemRewardConfigurationException($"Invalid ItemMAX for {id}.");
                if (item.type == 7)
                {
                    gemGrants.Add((item, amount, receipt));
                    return;
                }
                if (!result.Quantities.TryGetValue(id, out long current))
                {
                    if (staminaConfigurations.TryGetValue(id, out var configuration))
                    {
                        var settled = SettleConfiguredStaminaLocked(db, playerId, configuration, recovery: recovery);
                        (result.StaminaCursors ??= new())[id] = settled.SettledAtUtc;
                        current = settled.Quantity;
                    }
                    else current = SettleActivityPointQuantityLocked(db, playerId, id, settlementUtc, result, recovery);
                    if (current < 0) throw new ItemRewardConfigurationException("Negative stored item quantity.");
                    result.Quantities[id] = current;
                }
                long limit = item.ItemMAX;
                if (staminaConfigurations.TryGetValue(id, out var rule))
                    limit = limit == 0 ? rule.InventoryLimit : Math.Min(limit, rule.InventoryLimit);
                long accepted = limit == 0 ? amount : Math.Min(amount, Math.Max(0L, limit - current));
                if (accepted < amount)
                {
                    result.Overflow[id] = checked(result.Overflow.GetValueOrDefault(id) + (amount - accepted));
                    if (receipt != null)
                        receipt.Overflow[id] = checked(receipt.Overflow.GetValueOrDefault(id) + (amount - accepted));
                }
                if (item.type == 4)
                {
                    // Even a capped-out wrapper must reference valid configuration.
                    RequireDrop(id);
                    if (!path.Add(id)) throw new ItemRewardConfigurationException("Automatic item reward cycle.");
                    for (long unit = 0; unit < accepted; unit++)
                    {
                        if (++expanded > 10000) throw new ItemRewardConfigurationException("Automatic reward expansion exceeds 10000 units per operation.");
                        foreach (var reward in RollItem(item, true)) Grant(reward.Key, reward.Value, path, receipt);
                    }
                    path.Remove(id);
                    return; // New automatic wrappers never become owned inventory.
                }
                result.Quantities[id] = checked(current + accepted);
                if (accepted > 0) AddReward(id, accepted, receipt);
            }
        }

        private IReadOnlyList<ItemDropGroup> RequireDrop(int id)
        {
            var configuration = useConfiguration;
            if (configuration == null || !configuration.Drops.TryGetValue(id, out var groups) || groups.Count == 0)
                throw new ItemRewardConfigurationException($"Item {id} drop configuration is unavailable. Export Dropgroup/Dropbase first.");
            return groups;
        }

        public IReadOnlyDictionary<int, long> RollConfiguredDrop(int dropId)
        {
            ItemUseConfiguration configuration = useConfiguration;
            if (configuration?.AllDrops == null ||
                !configuration.AllDrops.TryGetValue(dropId, out IReadOnlyList<ItemDropGroup> groups) ||
                groups.Count == 0)
            {
                throw new ItemRewardConfigurationException(
                    $"Drop {dropId} configuration is unavailable.");
            }
            return RollGroups(groups, false);
        }

        public bool HasConfiguredDrop(int dropId) =>
            useConfiguration?.AllDrops?.ContainsKey(dropId) == true;

        public IReadOnlyCollection<int> GetConfiguredDropItemIds(int dropId)
        {
            if (useConfiguration?.AllDrops == null ||
                !useConfiguration.AllDrops.TryGetValue(dropId, out IReadOnlyList<ItemDropGroup> groups))
                return Array.Empty<int>();
            return groups.SelectMany(group => group.Bases)
                .SelectMany(dropBase => dropBase.Entries)
                .Select(entry => entry.ItemId)
                .Distinct()
                .OrderBy(itemId => itemId)
                .ToArray();
        }

        private Dictionary<int, long> RollItem(Item item, bool automatic)
        {
            return RollGroups(RequireDrop(item.id), automatic);
        }

        private static Dictionary<int, long> RollGroups(
            IReadOnlyList<ItemDropGroup> groups, bool automatic)
        {
            var rewards = new Dictionary<int, long>();
            var used = new HashSet<int>(); // Reset for each consumed wrapper, as in the original client.
            foreach (var group in groups)
            {
                if (RandomNumberGenerator.GetInt32(10000) >= group.Probability) continue;
                foreach (var row in group.Bases)
                {
                    if (row.Mode == 0)
                    {
                        foreach (var entry in row.Entries)
                            if (RandomNumberGenerator.GetInt32(100) < entry.Probability) Add(entry.ItemId, entry.Min);
                    }
                    else
                    {
                        var candidates = row.Entries.Where(entry => !automatic || !used.Contains(entry.ItemId)).ToArray();
                        if (candidates.Length == 0) continue;
                        var entry = candidates[RandomNumberGenerator.GetInt32(candidates.Length)];
                        Add(entry.ItemId, entry.Min + RandomNumberGenerator.GetInt32(checked(entry.Max - entry.Min + 1)));
                    }
                }
                foreach (int id in rewards.Keys) used.Add(id);
            }
            return rewards;

            void Add(int id, long count)
            {
                if (count <= 0) return;
                rewards.TryGetValue(id, out long previous);
                rewards[id] = checked(previous + count);
                // Original exclusion applies between drop groups, not between rows of one base group.
            }
        }

        // Gem instances are not part of the ordinary item balances, including for nested rewards.
        internal bool SyncCommittedGrant(long playerId, ItemGrantResult grant, IReadOnlyDictionary<int, long> quantities) =>
            SyncCommittedQuantities(playerId, quantities, grant?.BaseProgress,
                grant?.Overflow.Count > 0, grant?.ActivityCycles, gemsChanged: grant?.Gems.Count > 0,
                staminaCursors: grant?.StaminaCursors, tasksChanged: grant?.TasksChanged == true);

        internal static void InvalidateCommittedRewards(long playerId)
        {
            var entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity == null) return;
            entity.uItem = default;
            GemComponent.Invalidate(entity);
            entity.uTask = null;
            entity.uMail = null;
        }

        public bool SyncCommittedQuantities(long playerId, IReadOnlyDictionary<int, long> quantities,
            Game.Core.GM_BaseProgress.BaseProgress baseProgress = null, bool sentOverflowMail = false,
            IReadOnlyDictionary<int, long> activityCycles = null, bool gemsChanged = false,
            IReadOnlyDictionary<int, DateTime> staminaCursors = null, bool tasksChanged = false)
        {
            // The transaction already computed the final level. Never re-query it after commit.
            if (tasksChanged) GM_TaskMgr.Instance.InvalidateTaskComponent(playerId, notifyClient: true);
            Game.Core.GM_BaseProgress.GM_BaseProgressMgr.SyncCommitted(playerId, baseProgress);
            try
            {
                if (sentOverflowMail) GM_MailMsgMgr.Instance.OverflowCommitted(playerId);
                if (gemsChanged) GM_GemMgr.Instance.InvalidateComponent(playerId);
                ApplyBalances(playerId, quantities, activityCycles, staminaCursors);
                return true;
            }
            catch (Exception error)
            {
                InvalidateCommittedRewards(playerId);
                logger.Error(error, $"Rewards committed but cache update failed for player {playerId}.");
                return false;
            }
        }

        private static void ApplyBalances(long playerId, IReadOnlyDictionary<int, long> quantities,
            IReadOnlyDictionary<int, long> activityCycles, IReadOnlyDictionary<int, DateTime> staminaCursors)
        {
            var entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity?.uItem.quantities == null) return;
            foreach (var pair in quantities)
            {
                SyncItemQuantity(entity, pair.Key, pair.Value);
                if (staminaCursors != null && staminaCursors.TryGetValue(pair.Key, out var cursor))
                    (entity.uItem.staminaStates ??= new())[pair.Key] = new StaminaSettlementState
                    {
                        Quantity = pair.Value, SettledAtUtc = cursor
                    };
                else entity.uItem.staminaStates?.Remove(pair.Key);
                if (activityCycles != null && activityCycles.TryGetValue(pair.Key, out long cycle))
                    (entity.uItem.activityPointCycles ??= new())[pair.Key] = cycle;
                else
                    entity.uItem.activityPointCycles?.Remove(pair.Key);
            }
        }

        private static void SyncItemQuantity(GM_PlayerEntity entity, int itemId, long quantity)
        {
            entity.uItem.quantities[itemId] = quantity;
            if (quantity <= 0) entity.uItem.usedItemIds?.Remove(itemId);
        }

        public ItemUseResult UseItem(long playerId, int itemId, string operationId)
        {
            using PlayerOperationLock.Lease playerLock = PlayerOperationLock.Acquire(playerId);
            using (playerLock.Enter())
            {
                return UseItemLocked(playerId, itemId, operationId);
            }
        }

        private ItemUseResult UseItemLocked(long playerId, int itemId, string operationId)
        {
            if (playerId <= 0 || itemId <= 0 || !OperationIdValidator.IsValid(operationId))
                return new ItemUseResult { Status = ItemUseStatus.NotAllowed, ItemId = itemId, OperationId = operationId };
            for (int attempt = 0; ; attempt++)
            {
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                try
                {
                    db.Ado.BeginTran();
                    LockItemPlayer(db, playerId);
                    ItemUseResult previous = TryBeginItemUse(
                        db, playerId, operationId, itemId);
                    if (previous != null)
                    {
                        db.Ado.CommitTran();
                        return previous;
                    }
                    Item item = GM_ConfigMgr.Instance.Get<Item>(itemId.ToString()) as Item;
                    ItemUseResult result;
                    ItemChangeSnapshot change = null;
                    Dictionary<int, long> committedQuantities = null;
                    ItemGrantResult grant = null;
                    if (item == null || item.isusable != 1 || item.ISBox != "1" || item.type != 3 && item.type != 4)
                        result = Result(ItemUseStatus.NotAllowed);
                    else if (useConfiguration == null) result = Result(ItemUseStatus.ConfigError);
                    else
                    {
                        long quantity = LockRewardQuantities(
                            db, playerId, new[] { itemId })[itemId];
                        if (quantity <= 0) result = Result(ItemUseStatus.NotEnough);
                        else
                        {
                            if (db.Ado.ExecuteCommand("UPDATE player_item SET quantity=quantity-1 WHERE player_id=@pid AND aggregate_item_id=@id AND quantity>0",
                                new { pid = playerId, id = itemId }) != 1) throw new InvalidOperationException("Item deduction failed.");
                            change = new ItemChangeSnapshot(itemId, quantity, quantity - 1);
                            grant = GrantRewardsLocked(
                                db, playerId, RollItem(item, item.type == 4));
                            committedQuantities = new Dictionary<int, long>(grant.Quantities);
                            committedQuantities.TryAdd(itemId, quantity - 1);
                            result = new ItemUseResult
                            {
                                Status = ItemUseStatus.Success,
                                GemInstances = grant.GemInstances,
                                ItemId = itemId,
                                OperationId = operationId,
                                Rewards = grant.Rewards.OrderBy(pair => pair.Key)
                                    .Select(pair => new ItemReward
                                    {
                                        ItemId = pair.Key,
                                        Quantity = pair.Value
                                    }).ToArray()
                            };
                        }
                    }
                    CompleteItemUse(
                        db, playerId, operationId, itemId, result, change);
                    db.Ado.CommitTran();
                    if (committedQuantities != null)
                        SyncCommittedGrant(playerId, grant, committedQuantities);
                    return result;
                }
                catch (IdempotentOperationConflictException)
                {
                    try { db.Ado.RollbackTran(); }
                    catch (Exception rollbackException) { logger.Error(rollbackException); }
                    return Result(ItemUseStatus.Conflict);
                }
                catch (Exception error)
                {
                    if (DeadlockRetry.TryRollback(db, error, attempt)) continue;
                    try { db.Ado.RollbackTran(); }
                    catch (Exception rollbackException) { logger.Error(rollbackException); }
                    InvalidateItemComponent(playerId);
                    logger.Error(error, "Item use failed.");
                    return Result(error is ItemRewardConfigurationException || error is OverflowException ? ItemUseStatus.ConfigError : ItemUseStatus.Failed);
                }
            }
            ItemUseResult Result(ItemUseStatus status) => new() { Status = status, ItemId = itemId, OperationId = operationId };
        }

        private static void LockItemPlayer(SqlSugarClient db, long playerId)
        {
            if (db.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@pid FOR UPDATE", new { pid = playerId }).Count != 1)
                throw new InvalidOperationException("Player not found.");
        }

        private sealed class StoredUse
        {
            public int item_id { get; set; }
            public string response_json { get; set; }
        }

        private ItemUseResult TryBeginItemUse(
            SqlSugarClient db, long playerId, string operationId, int itemId)
        {
            int inserted = db.Ado.ExecuteCommand(
                "INSERT IGNORE INTO player_item_use_operation " +
                "(player_id,operation_id,item_id,response_json,created_at) " +
                "VALUES(@playerId,@operationId,@itemId,'',UTC_TIMESTAMP(6))",
                new SugarParameter("@playerId", playerId),
                new SugarParameter("@operationId", operationId),
                new SugarParameter("@itemId", itemId));
            if (inserted == 1) return null;

            StoredUse stored = db.Ado.SqlQuery<StoredUse>(
                    "SELECT item_id,response_json FROM player_item_use_operation " +
                    "WHERE player_id=@playerId AND operation_id=@operationId FOR UPDATE",
                    new SugarParameter("@playerId", playerId),
                    new SugarParameter("@operationId", operationId))
                .SingleOrDefault() ?? throw new InvalidOperationException(
                    "Failed to load duplicate item use operation.");
            if (stored.item_id != itemId)
            {
                logger.Warn($"idempotency_conflict operation=item_use playerId={playerId} operationId={operationId}");
                throw new IdempotentOperationConflictException(operationId);
            }
            logger.Info($"idempotency_hit operation=item_use playerId={playerId} operationId={operationId}");
            return EconomicOperationPersistence.Deserialize<ItemUseResult>(stored.response_json);
        }

        private static void CompleteItemUse(SqlSugarClient db, long playerId, string operationId, int itemId,
            ItemUseResult result, ItemChangeSnapshot change)
        {
            if (result == null || result.ItemId != itemId ||
                !string.Equals(result.OperationId, operationId, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "Item use result does not match the pending operation.", nameof(result));
            }

            int affected = db.Ado.ExecuteCommand(
                "UPDATE player_item_use_operation SET response_json=@responseJson,item_changes_json=@changes " +
                "WHERE player_id=@playerId AND operation_id=@operationId " +
                "AND item_id=@itemId AND response_json=''",
                new SugarParameter("@playerId", playerId),
                new SugarParameter("@operationId", operationId),
                new SugarParameter("@itemId", itemId),
                new SugarParameter("@changes", change == null ? null : EconomicOperationPersistence.Serialize(new[] { change })),
                new SugarParameter("@responseJson", EconomicOperationPersistence.Serialize(result)));
            if (affected != 1) throw new InvalidOperationException("Failed to complete item use operation.");
        }

        private IReadOnlyDictionary<int, int> activityPointCycles
        { get => GM_ConfigMgr.Instance.Current.ActivityPointCycles; set => GM_ConfigMgr.Instance.Writable.ActivityPointCycles = value; }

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
            using var dbLease = Db.DBService.Instance.RentGame();
            var db = dbLease.Client;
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
            var (row, clock) = GetOrCreateRecoveryItemLocked(db, playerId, itemId, settlementUtc);
            DateTime now = DateTime.SpecifyKind(clock, DateTimeKind.Utc);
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

        // Scoped to one player's settlement. Always flush before the balance transaction commits.
        internal sealed class ItemRecoveryBatch
        {
            private Dictionary<RecoveryType, List<ItemChangeSnapshot>> changes;
            internal long StaminaGained { get; private set; }

            public void Add(RecoveryType type, int itemId, long before, long after)
            {
                if (before == after) return;
                if (itemId == StaminaItemId && after > before)
                    StaminaGained = checked(StaminaGained + (after - before));
                changes ??= new();
                if (!changes.TryGetValue(type, out var items))
                    changes[type] = items = new();
                items.Add(new ItemChangeSnapshot(itemId, before, after));
            }

            public void Save(SqlSugarClient db, long playerId)
            {
                if (changes == null) return;
                foreach (var pair in changes)
                {
                    if (db.Ado.ExecuteCommand(
                        "INSERT INTO player_item_recovery_record (player_id,recovery_type,item_changes_json,created_at) " +
                        "VALUES (@playerId,@type,@json,UTC_TIMESTAMP(6))",
                        new { playerId, type = (byte)pair.Key, json = JsonSerializer.Serialize(pair.Value) }) != 1)
                        throw new InvalidOperationException("Failed to record item recovery.");
                }
                changes = null;
            }
        }

        // Caller holds the player lock. Preview reset/recovery without advancing any cursor.
        internal IEnumerable<PlayerItemSnapshot> PreviewBalancesLocked(long playerId, DateTime now)
        {
            var entity = GM_EntityMgr.Instance.Get(playerId);
            Dictionary<int, StaminaSettlementState> stamina;
            if (entity != null)
            {
                EnsureLoaded(entity);
                if (staminaConfigurations.Keys.Any(id => entity.uItem.quantities.ContainsKey(id) &&
                    entity.uItem.staminaStates?.ContainsKey(id) != true))
                    ReloadItemComponent(entity);
                stamina = entity.uItem.staminaStates ?? new();
                foreach (var id in entity.uItem.quantities.Keys)
                    if (!staminaConfigurations.ContainsKey(id))
                        yield return new PlayerItemSnapshot { ItemId = id, Quantity = EffectiveQuantity(entity, id, now),
                            IsOnUse = entity.uItem.usedItemIds.Contains(id) };
            }
            else
            {
                List<Player_item> rows;
                using (var dbLease = DBService.Instance.RentGame())
                    rows = dbLease.Client.Queryable<Player_item>().Where(x => x.player_id == playerId && x.affix_id == null).ToList();
                stamina = new();
                foreach (var row in rows)
                {
                    if (staminaConfigurations.ContainsKey(row.item_id)) stamina[row.item_id] = ReadStaminaState(row);
                    else yield return new PlayerItemSnapshot { ItemId = row.item_id, Quantity = EffectiveQuantity(row, now),
                        IsOnUse = row.is_on_use };
                }
            }
            foreach (var config in staminaConfigurations.Values)
            {
                var state = stamina.GetValueOrDefault(config.ItemId) ?? new StaminaSettlementState();
                yield return new PlayerItemSnapshot { ItemId = config.ItemId,
                    Quantity = StaminaRecoveryCalculator.SettleForSnapshot(config, state, now).Quantity };
            }
        }
    }
}
