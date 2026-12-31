using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Item;
using Game.Core.GM_Task;
using Game.Datas.DBEntities;
using Game.Datas.GMEntities;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Core.GM_Equipment
{
    public sealed class GM_EquipmentMgr
    {
        public static readonly GM_EquipmentMgr Instance = new GM_EquipmentMgr();
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        private GM_EquipmentMgr() { }

        public EquipmentOverviewResult GetOverview(long playerId)
        {
            using PlayerOperationLock.Lease playerLock = PlayerOperationLock.Acquire(playerId);
            using (playerLock.Enter())
                return GetOverviewLocked(playerId);
        }

        private EquipmentOverviewResult GetOverviewLocked(long playerId)
        {
            try
            {
                return new EquipmentOverviewResult
                {
                    Status = EquipmentStatus.Success,
                    Slots = GetSlots(playerId)
                };
            }
            catch (Exception exception)
            {
                logger.Error(exception, $"Failed to query equipment slots for player {playerId}.");
                InvalidateComponents(playerId);
                return new EquipmentOverviewResult { Status = EquipmentStatus.Failed };
            }
        }

        private static IReadOnlyList<EquipmentSlotSnapshot> GetSlots(long playerId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null)
            {
                EquipmentComponent.EnsureLoaded(entity);
                return entity.uEquipment.ordered ??= Ordered(entity.uEquipment.slots.Values);
            }

            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            return Ordered(LoadSlots(db, playerId).Values);
        }

        internal int[] TaskLevels(long playerId, SqlSugarClient transaction)
        {
            // A claim must see its own transaction. Missing slots on older characters count as level zero.
            IEnumerable<EquipmentSlotSnapshot> slots = transaction == null
                ? GetSlots(playerId)
                : ReadSlots(transaction, playerId).Values;
            var levels = new int[6];
            foreach (var slot in slots)
                levels[slot.SlotType - 1] = slot.SlotLevel;
            return levels;
        }

        internal void ReloadEquipmentComponent(GM_PlayerEntity entity)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            long playerId = entity.uPlayer.playerInfo.id;
            entity.uEquipment.slots = LoadSlots(db, playerId);
            entity.uEquipment.ordered = null;
            entity.uEquipment.isLoaded = true;
        }

        internal EquipmentChangeResult Upgrade(long playerId, EquipmentUpgradeDefinition definition, int targetLevel)
        {
            if (playerId <= 0 || definition == null || targetLevel < 1 || targetLevel > definition.MaxLevel)
                return Failure(EquipmentStatus.Invalid);

            using var playerLock = PlayerOperationLock.Acquire(playerId);
            using var guard = playerLock.Enter();
            using var lease = DBService.Instance.RentGame();
            var db = lease.Client;
            int slotType = definition.SlotType;
            try
            {
                db.Ado.BeginTran();
                if (db.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@playerId FOR UPDATE",
                        new SugarParameter("@playerId", playerId)).Count != 1)
                    throw new InvalidOperationException("Player not found.");
                var slot = LockSlot(db, playerId, slotType);
                if (slot == null)
                {
                    RepairSlots(db, playerId);
                    slot = LockSlot(db, playerId, slotType) ?? throw new InvalidOperationException("Slot missing.");
                }

                // Slot levels only increase. The persisted target level identifies a completed upgrade.
                if (targetLevel > slot.slot_level + 1)
                {
                    db.Ado.RollbackTran();
                    return Failure(EquipmentStatus.LevelChanged);
                }
                var items = GM_ItemMgr.Instance;
                var remaining = new Dictionary<int, long>();
                GM_TaskMgr.PendingProgress spending = default;
                bool tasksChanged = false;
                if (targetLevel == slot.slot_level + 1)
                {
                    var costs = definition.BaseCosts.ToDictionary(p => p.Key, p => checked(p.Value * targetLevel));
                    var balances = items.LockRewardQuantities(db, playerId, costs.Keys);
                    if (costs.Any(p => balances[p.Key] < p.Value))
                    {
                        db.Ado.RollbackTran();
                        return Failure(EquipmentStatus.InsufficientItems);
                    }
                    foreach (var cost in costs)
                    {
                        long balance = items.DeductItemLocked(db, playerId, cost.Key, cost.Value, ref spending);
                        if (balance < 0) throw new InvalidOperationException("Equipment cost deduction failed.");
                        remaining.Add(cost.Key, balance);
                    }
                    if (db.Ado.ExecuteCommand(
                        "UPDATE player_equipment_slot SET slot_level=@targetLevel,updated_at=UTC_TIMESTAMP(6) " +
                        "WHERE player_id=@playerId AND slot_type=@slotType AND slot_level=@previous",
                        new { playerId, slotType, targetLevel, previous = slot.slot_level }) != 1)
                        throw new InvalidOperationException("Equipment level update failed.");
                    if (db.Insertable(new Player_equipment_upgrade_record
                        {
                            player_id = playerId, slot_type = checked((short)slotType),
                            previous_level = slot.slot_level, target_level = checked((short)targetLevel),
                            item_changes_json = ItemChangeSnapshot.Costs(costs.Select(x => (x.Key, x.Value)),
                                remaining.Select(x => (x.Key, x.Value))),
                            created_at = DateTime.UtcNow
                        }).ExecuteCommand() != 1)
                        throw new InvalidOperationException("Equipment upgrade receipt was not saved.");
                    tasksChanged = GM_TaskMgr.Instance.ApplyTaskProgressLocked(db, playerId, DateTime.UtcNow,
                        new TaskProgressEvent(30, 1)).Count > 0;
                }
                var slots = LoadSlots(db, playerId);
                db.Ado.CommitTran();
                spending.Publish(notifyClient: true);
                if (tasksChanged) GM_TaskMgr.Instance.InvalidateTaskComponent(playerId);
                if (remaining.Count > 0) items.SyncCommittedQuantities(playerId, remaining);
                return new EquipmentChangeResult { Status = EquipmentStatus.Success, Slots = PutCommitted(playerId, slots, null, 0) };
            }
            catch (Exception error)
            {
                TryRollback(db);
                InvalidateComponents(playerId);
                logger.Error(error, $"Failed to upgrade equipment slot {slotType} for player {playerId}.");
                return Failure(EquipmentStatus.Failed);
            }
        }

        public EquipmentChangeResult SetEquipment(
            long playerId, int slotType, EquipmentDefinition definition)
        {
            if (playerId <= 0 || slotType < 1 || slotType > 6 ||
                definition != null &&
                (definition.ItemId <= 0 || definition.SlotType != slotType))
            {
                return new EquipmentChangeResult { Status = EquipmentStatus.Invalid };
            }

            using PlayerOperationLock.Lease playerLock = PlayerOperationLock.Acquire(playerId);
            using (playerLock.Enter())
                return SetEquipmentLocked(playerId, slotType, definition);
        }

        private EquipmentChangeResult SetEquipmentLocked(
            long playerId, int slotType, EquipmentDefinition definition)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            try
            {
                db.Ado.BeginTran();
                if (db.Ado.SqlQuery<long>(
                        "SELECT id FROM player WHERE id=@playerId FOR UPDATE",
                        new SugarParameter("@playerId", playerId)).Count != 1)
                    throw new InvalidOperationException("Player not found.");

                Player_equipment_slot target = LockSlot(db, playerId, slotType);
                if (target == null)
                {
                    RepairSlots(db, playerId);
                    target = LockSlot(db, playerId, slotType)
                        ?? throw new InvalidOperationException("Equipment slot repair failed.");
                }

                int newItemId = definition?.ItemId ?? 0;
                if (newItemId > 0)
                {
                    List<Player_item> owned = db.Ado.SqlQuery<Player_item>(
                        "SELECT * FROM player_item WHERE player_id=@playerId " +
                        "AND item_id=@itemId FOR UPDATE",
                        new SugarParameter("@playerId", playerId),
                        new SugarParameter("@itemId", newItemId));
                    if (owned.Count != 1 || owned[0].quantity <= 0)
                    {
                        db.Ado.RollbackTran();
                        return Failure(EquipmentStatus.ItemNotOwned);
                    }

                    List<int> occupiedElsewhere = db.Ado.SqlQuery<int>(
                        "SELECT slot_type FROM player_equipment_slot WHERE player_id=@playerId " +
                        "AND equipped_item_id=@itemId AND slot_type<>@slotType FOR UPDATE",
                        new SugarParameter("@playerId", playerId),
                        new SugarParameter("@itemId", newItemId),
                        new SugarParameter("@slotType", slotType));
                    if (occupiedElsewhere.Count != 0)
                    {
                        db.Ado.RollbackTran();
                        return Failure(EquipmentStatus.TypeMismatch);
                    }
                }

                if (target.equipped_item_id.HasValue &&
                    target.equipped_item_id.Value != newItemId)
                {
                    RequireOneOrZero(db.Ado.ExecuteCommand(
                        "UPDATE player_item SET is_on_use=0 WHERE player_id=@playerId AND item_id=@itemId",
                        new SugarParameter("@playerId", playerId),
                        new SugarParameter("@itemId", target.equipped_item_id.Value)));
                }

                if (newItemId > 0)
                {
                    RequireOneOrZero(db.Ado.ExecuteCommand(
                        "UPDATE player_item SET is_on_use=1 WHERE player_id=@playerId " +
                        "AND item_id=@itemId AND quantity>0",
                        new SugarParameter("@playerId", playerId),
                        new SugarParameter("@itemId", newItemId)));
                }

                // Compare the locked row, including after slot repair. Empty-to-empty must preserve updated_at.
                int? requestedItem = definition?.ItemId;
                if (target.equipped_item_id != requestedItem)
                {
                    RequireOneOrZero(db.Ado.ExecuteCommand(
                        "UPDATE player_equipment_slot SET equipped_item_id=@itemId,updated_at=UTC_TIMESTAMP(6) " +
                        "WHERE player_id=@playerId AND slot_type=@slotType",
                        new SugarParameter("@itemId", requestedItem),
                        new SugarParameter("@playerId", playerId),
                        new SugarParameter("@slotType", slotType)));
                }

                Dictionary<int, EquipmentSlotSnapshot> committed = LoadSlots(db, playerId);
                bool tasksChanged = newItemId > 0 && target.equipped_item_id != newItemId &&
                    GM_TaskMgr.Instance.ApplyTaskProgressLocked(db, playerId, DateTime.UtcNow,
                        new TaskProgressEvent(35, 1)).Count > 0;
                db.Ado.CommitTran();
                if (tasksChanged) GM_TaskMgr.Instance.InvalidateTaskComponent(playerId);
                return new EquipmentChangeResult
                {
                    Status = EquipmentStatus.Success,
                    Slots = PutCommitted(playerId, committed, target.equipped_item_id, newItemId)
                };
            }
            catch (Exception exception)
            {
                try { db.Ado.RollbackTran(); }
                catch (Exception rollbackException) { logger.Error(rollbackException); }
                logger.Error(exception, $"Failed to set equipment slot {slotType} for player {playerId}.");
                InvalidateComponents(playerId);
                return Failure(EquipmentStatus.Failed);
            }
        }

        public EquipmentDecomposeResult Decompose(EquipmentDecomposeCommand command)
        {
            if (command == null)
                return DecomposeFailure(EquipmentDecomposeStatus.Invalid, null, 0);
            using PlayerOperationLock.Lease playerLock =
                PlayerOperationLock.Acquire(command.PlayerId);
            using (playerLock.Enter())
                return DecomposeLocked(command);
        }

        private static bool TryNormalize(EquipmentDecomposeCommand command, out EquipmentDecomposeLine[] lines)
        {
            lines = Array.Empty<EquipmentDecomposeLine>();
            var input = command.Items;
            if (input == null || input.Count == 0)
                input = [new EquipmentDecomposeLine(command.ItemId, 1, command.Definition)];
            else if (command.ItemId != 0 || command.Definition != null ||
                     input.Count > EquipmentDecomposeCommand.MaxLines)
                return false;

            var byId = new SortedDictionary<int, EquipmentDecomposeLine>();
            foreach (var line in input)
            {
                if (line == null || line.ItemId <= 0 || line.Quantity <= 0 ||
                    line.Definition?.ItemId != line.ItemId || line.Definition.Rewards is not { Count: > 0 })
                    return false;
                if (byId.TryGetValue(line.ItemId, out var existing))
                {
                    if (line.Quantity > long.MaxValue - existing.Quantity) return false;
                    byId[line.ItemId] = existing with { Quantity = existing.Quantity + line.Quantity };
                }
                else byId.Add(line.ItemId, line);
            }
            lines = byId.Values.ToArray();
            return true;
        }

        private EquipmentDecomposeResult DecomposeLocked(EquipmentDecomposeCommand command)
        {
            if (command.PlayerId <= 0 || !OperationIdValidator.IsValid(command.OperationId) ||
                !TryNormalize(command, out var lines))
                return DecomposeFailure(EquipmentDecomposeStatus.Invalid, command.OperationId, command.ItemId);

            // The old item_id column identifies single-copy requests. Batches keep the full key in response_json.
            int itemId = lines.Length == 1 && lines[0].Quantity == 1 ? lines[0].ItemId : 0;
            var items = lines.Select(line => new ItemReward { ItemId = line.ItemId, Quantity = line.Quantity }).ToArray();
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            try
            {
                db.Ado.BeginTran();
                if (db.Ado.SqlQuery<long>(
                        "SELECT id FROM player WHERE id=@playerId FOR UPDATE",
                        new { playerId = command.PlayerId }).Count != 1)
                    throw new InvalidOperationException("Player not found.");

                var operations = EquipmentDecomposeOperationRepository.Instance;
                var previous = operations.TryBegin(db, command.PlayerId, command.OperationId, itemId, items);
                if (previous != null)
                {
                    db.Ado.CommitTran();
                    return previous;
                }

                var changes = DeductEquipmentLocked(db, command.PlayerId, lines);
                ItemGrantResult grant = null;
                if (changes != null)
                {
                    var rewards = new Dictionary<int, long>();
                    foreach (var line in lines)
                    foreach (var (rewardId, quantity) in line.Definition.Rewards)
                        rewards[rewardId] = checked(rewards.GetValueOrDefault(rewardId) + quantity * line.Quantity);
                    grant = GM_ItemMgr.Instance.GrantRewardsLocked(db, command.PlayerId, rewards);
                }

                var result = new EquipmentDecomposeResult
                {
                    Status = grant == null ? EquipmentDecomposeStatus.NotEnough : EquipmentDecomposeStatus.Success,
                    OperationId = command.OperationId,
                    ItemId = itemId,
                    Items = items,
                    GemInstances = grant?.GemInstances,
                    Rewards = grant == null ? Array.Empty<ItemReward>() : grant.Rewards.OrderBy(pair => pair.Key)
                        .Select(pair => new ItemReward { ItemId = pair.Key, Quantity = pair.Value }).ToArray()
                };
                operations.Complete(db, command.PlayerId, command.OperationId, result, changes);
                db.Ado.CommitTran();
                if (grant != null)
                {
                    // A reward can itself be one of the items deducted. Its post-grant balance wins.
                    var quantities = new Dictionary<int, long>(grant.Quantities);
                    foreach (var change in changes) quantities.TryAdd(change.ItemId, change.AfterQuantity);
                    GM_ItemMgr.Instance.SyncCommittedGrant(command.PlayerId, grant, quantities);
                }
                return result;
            }
            catch (IdempotentOperationConflictException)
            {
                TryRollback(db);
                return DecomposeFailure(EquipmentDecomposeStatus.Conflict, command.OperationId, itemId);
            }
            catch (Exception exception)
            {
                TryRollback(db);
                InvalidateComponents(command.PlayerId);
                logger.Error(exception, $"Failed to decompose equipment for player {command.PlayerId}, operation {command.OperationId}.");
                return DecomposeFailure(
                    exception is ItemRewardConfigurationException or OverflowException
                        ? EquipmentDecomposeStatus.ConfigError
                        : EquipmentDecomposeStatus.Failed,
                    command.OperationId, itemId);
            }
        }

        // Lock and validate the complete selection before any deduction. One worn copy stays in the bag.
        private static ItemChangeSnapshot[] DeductEquipmentLocked(
            SqlSugarClient db, long playerId, EquipmentDecomposeLine[] lines)
        {
            var args = new List<SugarParameter> { new("@playerId", playerId) };
            var ids = new string[lines.Length];
            for (int i = 0; i < lines.Length; i++)
            {
                ids[i] = $"@id{i}";
                args.Add(new SugarParameter(ids[i], lines[i].ItemId));
            }
            string filter = " WHERE player_id=@playerId AND aggregate_item_id IN (" + string.Join(",", ids) + ")";
            var rows = db.Ado.SqlQuery<Player_item>("SELECT item_id,quantity,is_on_use FROM player_item" +
                filter + " ORDER BY aggregate_item_id FOR UPDATE", args.ToArray());
            if (rows.Count != lines.Length) return null;

            var changes = new ItemChangeSnapshot[lines.Length];
            var costs = new string[lines.Length];
            for (int i = 0; i < lines.Length; i++)
            {
                var row = rows[i];
                var line = lines[i];
                long owned = checked((long)row.quantity);
                if (row.item_id != line.ItemId || owned - (row.is_on_use ? 1 : 0) < line.Quantity) return null;
                changes[i] = new ItemChangeSnapshot(line.ItemId, owned, owned - line.Quantity);
                costs[i] = $"WHEN {ids[i]} THEN @cost{i}";
                args.Add(new SugarParameter($"@cost{i}", line.Quantity));
            }
            string amount = "(CASE item_id " + string.Join(" ", costs) + " END)";
            int affected = db.Ado.ExecuteCommand("UPDATE player_item SET quantity=quantity-" + amount +
                filter + " AND quantity>=" + amount + "+is_on_use", args.ToArray());
            if (affected != lines.Length)
                throw new InvalidOperationException("Equipment decomposition deduction failed.");
            return changes;
        }

        private static Player_equipment_slot LockSlot(SqlSugarClient db, long playerId, int slotType) =>
            db.Ado.SqlQuery<Player_equipment_slot>(
                "SELECT * FROM player_equipment_slot WHERE player_id=@playerId AND slot_type=@slotType FOR UPDATE",
                KeyParameters(playerId, slotType)).SingleOrDefault();

        // The player insert trigger creates the six slots. Only repair incomplete inventories.
        private static void RepairSlots(SqlSugarClient db, long playerId) =>
            db.Ado.ExecuteCommand("INSERT IGNORE INTO player_equipment_slot (player_id,slot_type) VALUES " +
                "(@playerId,1),(@playerId,2),(@playerId,3),(@playerId,4),(@playerId,5),(@playerId,6)",
                new { playerId });

        private static Dictionary<int, EquipmentSlotSnapshot> LoadSlots(SqlSugarClient db, long playerId)
        {
            var slots = ReadSlots(db, playerId);
            if (slots.Count == 6) return slots;
            RepairSlots(db, playerId);
            slots = ReadSlots(db, playerId);
            if (slots.Count != 6) throw new InvalidOperationException("Equipment slots incomplete.");
            return slots;
        }

        private static Dictionary<int, EquipmentSlotSnapshot> ReadSlots(
            SqlSugarClient db, long playerId) => db.Queryable<Player_equipment_slot>()
            .Where(row => row.player_id == playerId)
            .OrderBy(row => row.slot_type)
            .ToList()
            .ToDictionary(row => (int)row.slot_type, row => new EquipmentSlotSnapshot
            {
                SlotType = row.slot_type,
                SlotLevel = row.slot_level,
                EquippedItemId = row.equipped_item_id ?? 0
            });

        private static IReadOnlyList<EquipmentSlotSnapshot> Ordered(
            IEnumerable<EquipmentSlotSnapshot> slots) =>
            Array.AsReadOnly(slots.OrderBy(slot => slot.SlotType).ToArray());

        private static IReadOnlyList<EquipmentSlotSnapshot> PutCommitted(long playerId,
            Dictionary<int, EquipmentSlotSnapshot> slots, int? oldItemId, int newItemId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            var ordered = Ordered(slots.Values);
            if (entity == null) return ordered;
            entity.uEquipment.slots = slots;
            entity.uEquipment.ordered = ordered;
            entity.uEquipment.isLoaded = true;
            if (entity.uItem.usedItemIds == null) return ordered;
            if (oldItemId.HasValue && oldItemId.Value != newItemId)
                entity.uItem.usedItemIds.Remove(oldItemId.Value);
            if (newItemId > 0) entity.uItem.usedItemIds.Add(newItemId);
            return ordered;
        }

        private static void InvalidateComponents(long playerId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity == null) return;
            EquipmentComponent.Invalidate(entity);
            entity.uItem.quantities = null;
            entity.uItem.usedItemIds = null;
        }

        private static SugarParameter[] KeyParameters(long playerId, int slotType) =>
            new[]
            {
                new SugarParameter("@playerId", playerId),
                new SugarParameter("@slotType", slotType)
            };

        private static void RequireOneOrZero(int affected)
        {
            if (affected < 0 || affected > 1)
                throw new InvalidOperationException("Invalid item usage update count.");
        }

        private static EquipmentChangeResult Failure(EquipmentStatus status) =>
            new() { Status = status };

        private static EquipmentDecomposeResult DecomposeFailure(
            EquipmentDecomposeStatus status, string operationId, int itemId) => new()
        {
            Status = status,
            OperationId = operationId,
            ItemId = itemId
        };

        private static void TryRollback(SqlSugarClient db)
        {
            try { db.Ado.RollbackTran(); }
            catch { }
        }

        internal EquipmentSlotSnapshot[] ReadForAdmin(long id)
        {
            var entity = GM_EntityMgr.Instance.Get(id);
            if (entity?.uEquipment.isLoaded == true) return entity.uEquipment.slots.Values.ToArray();
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            return db.Queryable<Player_equipment_slot>().Where(s => s.player_id == id)
                .ToList().Select(s => new EquipmentSlotSnapshot
                {
                    SlotType = s.slot_type, SlotLevel = s.slot_level, EquippedItemId = s.equipped_item_id ?? 0
                }).ToArray();
        }
    }
}
