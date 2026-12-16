using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Datas.DBEntities;
using Game.Datas.GMEntities;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Framework.Core.Utils;
using Game.Datas.Excels;
using Game.Core.GM_Gem;
using Game.Core.GM_MailMessage;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace Game.Core.GM_Item
{
    /// <summary>
    /// Owns shared inventory loading, item-use transactions and reward application.
    /// Other gameplay managers may apply rewards inside their own player transaction.
    /// </summary>
    public sealed partial class GM_ItemMgr
    {
        public static readonly GM_ItemMgr Instance = new GM_ItemMgr();
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        private ItemUseConfiguration useConfiguration;
        private IReadOnlyDictionary<int, StaminaRecoveryConfiguration> staminaConfigurations =
            new Dictionary<int, StaminaRecoveryConfiguration>();

        private GM_ItemMgr() { }

        public void ConfigureUse(ItemUseConfiguration configuration) => useConfiguration = configuration;
        public void ConfigureStamina(IEnumerable<StaminaRecoveryConfiguration> configurations) =>
            staminaConfigurations = configurations == null
                ? new Dictionary<int, StaminaRecoveryConfiguration>()
                : configurations.ToDictionary(configuration => configuration.ItemId);

        // Below the cap, keep the original first-use timer or daily-only initial refill.
        internal bool CanInitializeRecoveryAtCreation(int itemId, long quantity) =>
            staminaConfigurations.TryGetValue(itemId, out var config) && quantity >= config.NaturalCap;

        public void EnsureLoaded(GM_PlayerEntity entity)
        {
            if (entity.uItem.quantities == null || HasUntrackedActivityBalance(entity))
                ReloadItemComponent(entity);
            entity.uItem.usedItemIds ??= new HashSet<int>();
        }

        public void ReloadItemComponent(GM_PlayerEntity entity)
        {
            using SqlSugarClient db = DBService.Instance.GetGameInstance();
            var rows = db.Queryable<Player_item>()
                .Where(item => item.player_id == entity.uPlayer.playerInfo.id && item.affix_id == null)
                .ToList();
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
            lock (lease.SyncRoot) return GetQuantitiesLocked(playerId, itemIds, DateTime.UtcNow, settleExpired: true);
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

            using SqlSugarClient db = DBService.Instance.GetGameInstance();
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
            lock (lease.SyncRoot)
            {
                using SqlSugarClient db = DBService.Instance.GetGameInstance();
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
            lock (playerLock.SyncRoot)
            {
                return GetAllItemsLocked(playerId);
            }
        }

        private ItemInventoryResult GetAllItemsLocked(long playerId)
        {
            try
            {
                SettleStaminaForSnapshot(playerId);
                return new ItemInventoryResult
                {
                    Status = ItemInventoryStatus.Success,
                    Items = ReadAllItems(playerId).Where(item => item.Quantity > 0)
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

        private IReadOnlyList<PlayerItemSnapshot> ReadAllItems(long playerId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            DateTime utc = DateTime.UtcNow;
            if (entity != null)
            {
                EnsureLoaded(entity);
                ResetExpiredPoints(playerId, entity, activityPointCycles.Keys, utc);
                List<PlayerItemSnapshot> items = entity.uItem.quantities.Select(item => new PlayerItemSnapshot
                {
                    ItemId = item.Key, Quantity = EffectiveQuantity(entity, item.Key, utc),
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

            using SqlSugarClient db = DBService.Instance.GetGameInstance();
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

            using SqlSugarClient db = DBService.Instance.GetGameInstance();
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
                        db, playerId, configuration, settlementUtc, recovery);
                }
                recovery.Save(db, playerId);
                db.Ado.CommitTran();
                transactionStarted = false;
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

        // Caller owns the player operation lock, player row lock and SQL transaction.
        private static bool NeedsStaminaSettlement(
            GM_PlayerEntity entity, StaminaRecoveryConfiguration configuration, DateTime now)
        {
            int itemId = configuration.ItemId;
            if (entity?.uItem.staminaStates == null ||
                !entity.uItem.staminaStates.TryGetValue(itemId, out StaminaSettlementState state) ||
                !entity.uItem.quantities.TryGetValue(itemId, out long quantity) ||
                quantity != state.Quantity)
                return true;

            StaminaSettlementResult next = StaminaRecoveryCalculator.SettleForSnapshot(configuration, state, now);
            return next.Quantity != state.Quantity || next.SettledAtUtc != state.SettledAtUtc;
        }

        public long SettleStaminaQuantityLocked(
            SqlSugarClient db, long playerId, int itemId)
        {
            if (!staminaConfigurations.TryGetValue(
                itemId, out StaminaRecoveryConfiguration configuration))
                return LockRewardQuantities(db, playerId, new[] { itemId })[itemId];
            return SettleConfiguredStaminaLocked(db, playerId, configuration).Quantity;
        }

        private StaminaSettlementResult SettleConfiguredStaminaLocked(
            SqlSugarClient db,
            long playerId,
            StaminaRecoveryConfiguration configuration,
            DateTime? snapshotUtc = null, ItemRecoveryBatch recovery = null)
        {
            Player_item row = GetOrCreateRecoveryItemLocked(db, playerId, configuration.ItemId);
            StaminaSettlementState state = ReadStaminaState(row);
            StaminaSettlementResult result = snapshotUtc.HasValue
                ? StaminaRecoveryCalculator.SettleForSnapshot(configuration, state, snapshotUtc.Value)
                : StaminaRecoveryCalculator.Settle(configuration, state,
                    db.Ado.SqlQuery<DateTime>("SELECT UTC_TIMESTAMP(6)").Single());

            if (state.Quantity != result.Quantity || state.SettledAtUtc != result.SettledAtUtc)
                SaveRecoveryItem(db, row.id, result.Quantity, result.SettledAtUtc);
            if (state.Quantity != result.Quantity)
            {
                var batch = recovery ?? new ItemRecoveryBatch();
                batch.Add(result.DailyResetApplied ? RecoveryType.DailyRefill : RecoveryType.Natural,
                    configuration.ItemId, state.Quantity, result.Quantity);
                if (recovery == null) batch.Save(db, playerId);
            }
            return result;
        }

        private static StaminaSettlementState ReadStaminaState(Player_item row) => new()
        {
            Quantity = checked((long)row.quantity),
            SettledAtUtc = row.stamina_settled_at
        };

        // The caller locks the player row before any recovery lookup or write.
        private static Player_item GetOrCreateRecoveryItemLocked(SqlSugarClient db, long playerId, int itemId)
        {
            var key = new { playerId, itemId };
            const string select = "SELECT * FROM player_item WHERE player_id=@playerId AND aggregate_item_id=@itemId";
            var row = db.Ado.SqlQuery<Player_item>(select, key).SingleOrDefault();
            if (row != null) return row;

            db.Ado.ExecuteCommand(
                "INSERT IGNORE INTO player_item(player_id,item_id,quantity) VALUES(@playerId,@itemId,0)", key);
            // Use a current read after the insert in case the transaction already had an older snapshot.
            return db.Ado.SqlQuery<Player_item>(select + " FOR UPDATE", key).Single();
        }

        private static void SaveRecoveryItem(SqlSugarClient db, ulong id, long quantity, DateTime? settledAt)
        {
            if (db.Ado.ExecuteCommand(
                "UPDATE player_item SET quantity=@quantity,stamina_settled_at=@settledAt WHERE id=@id",
                new { id, quantity, settledAt }) < 0)
                throw new InvalidOperationException("Failed to persist item recovery.");
        }

        // Caller owns the transaction. Lock even missing rows before checking additions.
        public Dictionary<int, long> LockRewardQuantities(SqlSugarClient db, long playerId, IEnumerable<int> itemIds)
        {
            var result = new Dictionary<int, long>();
            foreach (int id in itemIds.Distinct().OrderBy(id => id))
            {
                db.Ado.ExecuteCommand("INSERT IGNORE INTO player_item(player_id,item_id,quantity) VALUES(@pid,@id,0)",
                    new { pid = playerId, id });
                result[id] = db.Ado.SqlQuery<long>("SELECT quantity FROM player_item WHERE player_id=@pid AND item_id=@id FOR UPDATE",
                    new { pid = playerId, id }).Single();
            }
            return result;
        }

        // Caller owns the player lock and transaction.
        public long DeductItemLocked(SqlSugarClient db, long playerId, int itemId, long amount)
        {
            if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount));
            long current = staminaConfigurations.TryGetValue(itemId, out var configuration)
                ? SettleConfiguredStaminaLocked(db, playerId, configuration).Quantity
                : SettleActivityPointQuantityLocked(db, playerId, itemId);
            if (current < amount) return -1;
            int affected = db.Ado.ExecuteCommand(
                "UPDATE player_item SET quantity=quantity-@amount WHERE player_id=@pid AND item_id=@id AND quantity>=@amount",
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
            foreach (var entry in additions.OrderBy(item => item.ItemId))
                Grant(entry.ItemId, entry.Amount, new HashSet<int>(), entry.Receipt);
            recovery.Save(db, playerId);
            if (result.Rewards.TryGetValue(Game.Core.GM_BaseProgress.GM_BaseProgressMgr.ExperienceItemId, out long exp))
                Game.Core.GM_BaseProgress.GM_BaseProgressMgr.Instance.GrantExperienceLocked(db, playerId, exp);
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
                    " END WHERE player_id=@playerId AND item_id IN (" + string.Join(",", itemIds) + ")",
                    parameters.ToArray());
                // MySQL affected-row mode can report zero when an existing quantity is unchanged.
                if (affected < 0 || affected > batch.Length) throw new InvalidOperationException("Invalid item update count.");
            }
            if (gemGrants.Count > 0)
            {
                result.Gems.AddRange(GM_GemMgr.Instance.CreateRandomGemsLocked(db, playerId,
                    gemGrants.Select(g => (g.Item, g.Quantity))));
                // CreateRandomGemsLocked returns instances in insertion order, including across batches.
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
                var item = ExcelUtils.GetConfigData<Item>(id.ToString()) as Item ??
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
                    current = staminaConfigurations.TryGetValue(
                        id, out StaminaRecoveryConfiguration configuration)
                        ? SettleConfiguredStaminaLocked(db, playerId, configuration, recovery: recovery).Quantity
                        : SettleActivityPointQuantityLocked(db, playerId, id, settlementUtc, result, recovery);
                    if (current < 0) throw new ItemRewardConfigurationException("Negative stored item quantity.");
                    result.Quantities[id] = current;
                }
                long accepted = item.ItemMAX == 0 ? amount : Math.Min(amount, Math.Max(0L, item.ItemMAX - current));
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
        internal void SyncCommittedGrant(long playerId, ItemGrantResult grant, IReadOnlyDictionary<int, long> quantities)
        {
            SyncCommittedQuantities(playerId, quantities, grant?.Rewards.ContainsKey(10004) == true,
                grant?.Overflow.Count > 0, grant?.ActivityCycles, gemsChanged: grant?.Gems.Count > 0);
        }

        public void SyncCommittedQuantities(long playerId, IReadOnlyDictionary<int, long> quantities,
            bool grantedBaseExperience = false, bool sentOverflowMail = false,
            IReadOnlyDictionary<int, long> activityCycles = null, bool gemsChanged = false)
        {
            if (gemsChanged) GM_GemMgr.Instance.InvalidateComponent(playerId);
            if (grantedBaseExperience)
                Game.Core.GM_BaseProgress.GM_BaseProgressMgr.Instance.SyncCommitted(playerId);
            var entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity?.uItem.quantities == null) return;
            foreach (var pair in quantities)
            {
                SyncItemQuantity(entity, pair.Key, pair.Value);
                entity.uItem.staminaStates?.Remove(pair.Key);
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
            lock (playerLock.SyncRoot)
            {
                return UseItemLocked(playerId, itemId, operationId);
            }
        }

        private ItemUseResult UseItemLocked(long playerId, int itemId, string operationId)
        {
            if (playerId <= 0 || itemId <= 0 || !OperationIdValidator.IsValid(operationId))
                return new ItemUseResult { Status = ItemUseStatus.NotAllowed, ItemId = itemId, OperationId = operationId };
            using SqlSugarClient db = DBService.Instance.GetGameInstance();
            try
            {
                db.Ado.BeginTran();
                LockItemPlayer(db, playerId);
                ItemUseResult previous = ItemOperationRepository.Instance.TryBegin(
                    db, playerId, operationId, itemId);
                if (previous != null)
                {
                    db.Ado.CommitTran();
                    return previous;
                }
                Item item = ExcelUtils.GetConfigData<Item>(itemId.ToString()) as Item;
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
                        if (db.Ado.ExecuteCommand("UPDATE player_item SET quantity=quantity-1 WHERE player_id=@pid AND item_id=@id AND quantity>0",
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
                ItemOperationRepository.Instance.Complete(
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
                try { db.Ado.RollbackTran(); }
                catch (Exception rollbackException) { logger.Error(rollbackException); }
                InvalidateItemComponent(playerId);
                logger.Error(error, "Item use failed.");
                return Result(error is ItemRewardConfigurationException || error is OverflowException ? ItemUseStatus.ConfigError : ItemUseStatus.Failed);
            }
            ItemUseResult Result(ItemUseStatus status) => new() { Status = status, ItemId = itemId, OperationId = operationId };
        }

        private static void LockItemPlayer(SqlSugarClient db, long playerId)
        {
            if (db.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@pid FOR UPDATE", new { pid = playerId }).Count != 1)
                throw new InvalidOperationException("Player not found.");
        }

    }
}
