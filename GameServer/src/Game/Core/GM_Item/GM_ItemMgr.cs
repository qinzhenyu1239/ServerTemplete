using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Datas.DBEntities;
using Game.Datas.GMEntities;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Framework.Core.Utils;
using Game.Datas.Excels;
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
    public sealed class GM_ItemMgr
    {
        public static readonly GM_ItemMgr Instance = new GM_ItemMgr();
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        private ItemUseConfiguration useConfiguration;

        private GM_ItemMgr() { }

        public void ConfigureUse(ItemUseConfiguration configuration) => useConfiguration = configuration;

        public void EnsureLoaded(GM_PlayerEntity entity)
        {
            if (entity.uItem.quantities == null)
                ReloadItemComponent(entity);
            entity.uItem.usedItemIds ??= new HashSet<int>();
        }

        public void ReloadItemComponent(GM_PlayerEntity entity)
        {
            using SqlSugarClient db = DBService.Instance.GetGameInstance();
            var rows = db.Queryable<Player_item>()
                .Where(item => item.player_id == entity.uPlayer.playerInfo.id)
                .ToList();
            entity.uItem.quantities = rows.ToDictionary(item => item.item_id, item => item.quantity);
            entity.uItem.usedItemIds = rows.Where(item => item.quantity > 0 && item.is_on_use)
                .Select(item => item.item_id).ToHashSet();
        }

        public Dictionary<int, long> GetQuantities(long playerId, params int[] itemIds)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null)
            {
                EnsureLoaded(entity);
                return itemIds.ToDictionary(
                    itemId => itemId,
                    itemId => entity.uItem.quantities.TryGetValue(itemId, out long value) ? value : 0);
            }

            using SqlSugarClient db = DBService.Instance.GetGameInstance();
            Dictionary<int, long> stored = db.Queryable<Player_item>()
                .Where(item => item.player_id == playerId && itemIds.Contains(item.item_id))
                .ToList()
                .ToDictionary(item => item.item_id, item => item.quantity);
            return itemIds.ToDictionary(
                itemId => itemId,
                itemId => stored.TryGetValue(itemId, out long value) ? value : 0);
        }

        public long GetQuantity(long playerId, int itemId) =>
            GetQuantities(playerId, itemId)[itemId];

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
                return new ItemInventoryResult
                {
                    Status = ItemInventoryStatus.Success,
                    Items = ReadAllItems(playerId).Where(item => item.Quantity > 0)
                        .OrderBy(item => item.ItemId).ToList()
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
            if (entity != null)
            {
                EnsureLoaded(entity);
                return entity.uItem.quantities.Select(item => new PlayerItemSnapshot
                {
                    ItemId = item.Key, Quantity = item.Value,
                    IsOnUse = entity.uItem.usedItemIds.Contains(item.Key)
                }).ToList();
            }

            using SqlSugarClient db = DBService.Instance.GetGameInstance();
            return db.Queryable<Player_item>()
                .Where(item => item.player_id == playerId)
                .ToList()
                .Select(item => new PlayerItemSnapshot
                {
                    ItemId = item.item_id, Quantity = item.quantity, IsOnUse = item.is_on_use
                }).ToList();
        }

        private static void InvalidateItemComponent(long playerId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null) { entity.uItem.quantities = null; entity.uItem.usedItemIds = null; }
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

        // Caller owns the player lock and SQL transaction. No component changes until commit.
        public ItemGrantResult GrantRewardsLocked(SqlSugarClient db, long playerId, IReadOnlyDictionary<int, long> additions)
        {
            var result = new ItemGrantResult();
            int expanded = 0;
            foreach (var pair in additions.OrderBy(item => item.Key))
                Grant(pair.Key, pair.Value, new HashSet<int>());
            foreach (var pair in result.Quantities.OrderBy(item => item.Key))
            {
                int affected = db.Ado.ExecuteCommand("UPDATE player_item SET quantity=@amount WHERE player_id=@pid AND item_id=@id",
                    new { pid = playerId, id = pair.Key, amount = pair.Value });
                // MySQL affected-row mode can report zero when an existing quantity is unchanged.
                if (affected < 0 || affected > 1) throw new InvalidOperationException("Invalid item update count.");
            }
            return result;

            void Grant(int id, long amount, HashSet<int> path)
            {
                if (amount <= 0) throw new ItemRewardConfigurationException("Reward quantities must be positive.");
                var item = ExcelUtils.GetConfigData<Item>(id.ToString()) as Item ??
                    throw new ItemRewardConfigurationException($"Unknown item {id}.");
                if (item.ItemMAX < 0) throw new ItemRewardConfigurationException($"Invalid ItemMAX for {id}.");
                if (!result.Quantities.TryGetValue(id, out long current))
                {
                    current = LockRewardQuantities(db, playerId, new[] { id })[id];
                    if (current < 0) throw new ItemRewardConfigurationException("Negative stored item quantity.");
                    result.Quantities[id] = current;
                }
                long accepted = item.ItemMAX == 0 ? amount : Math.Min(amount, Math.Max(0L, item.ItemMAX - current));
                if (item.type == 4)
                {
                    // Even a capped-out wrapper must reference valid configuration.
                    RequireDrop(id);
                    if (!path.Add(id)) throw new ItemRewardConfigurationException("Automatic item reward cycle.");
                    for (long unit = 0; unit < accepted; unit++)
                    {
                        if (++expanded > 10000) throw new ItemRewardConfigurationException("Automatic reward expansion exceeds 10000 units per operation.");
                        foreach (var reward in RollItem(item, true)) Grant(reward.Key, reward.Value, path);
                    }
                    path.Remove(id);
                    return; // New automatic wrappers never become owned inventory.
                }
                result.Quantities[id] = checked(current + accepted);
                if (accepted > 0)
                {
                    result.Rewards.TryGetValue(id, out long granted);
                    result.Rewards[id] = checked(granted + accepted);
                }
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

        public void SyncCommittedQuantities(long playerId, IReadOnlyDictionary<int, long> quantities)
        {
            var entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity?.uItem.quantities == null) return;
            foreach (var pair in quantities)
            {
                entity.uItem.quantities[pair.Key] = pair.Value;
                if (pair.Value <= 0) entity.uItem.usedItemIds?.Remove(pair.Key);
            }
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
                Dictionary<int, long> committedQuantities = null;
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
                        ItemGrantResult grant = GrantRewardsLocked(
                            db, playerId, RollItem(item, item.type == 4));
                        committedQuantities = new Dictionary<int, long>(grant.Quantities);
                        committedQuantities.TryAdd(itemId, quantity - 1);
                        result = new ItemUseResult
                        {
                            Status = ItemUseStatus.Success,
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
                    db, playerId, operationId, itemId, result);
                db.Ado.CommitTran();
                if (committedQuantities != null)
                    SyncCommittedQuantities(playerId, committedQuantities);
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
