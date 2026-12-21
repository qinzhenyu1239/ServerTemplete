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
            lock (playerLock.SyncRoot)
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
                return Ordered(entity.uEquipment.slots.Values);
            }

            using SqlSugarClient db = DBService.Instance.GetGameInstance();
            return Ordered(LoadSlots(db, playerId).Values);
        }

        internal void ReloadEquipmentComponent(GM_PlayerEntity entity)
        {
            using SqlSugarClient db = DBService.Instance.GetGameInstance();
            long playerId = entity.uPlayer.playerInfo.id;
            entity.uEquipment.slots = LoadSlots(db, playerId);
            entity.uEquipment.isLoaded = true;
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
            lock (playerLock.SyncRoot)
                return SetEquipmentLocked(playerId, slotType, definition);
        }

        private EquipmentChangeResult SetEquipmentLocked(
            long playerId, int slotType, EquipmentDefinition definition)
        {
            using SqlSugarClient db = DBService.Instance.GetGameInstance();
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

                RequireOneOrZero(db.Ado.ExecuteCommand(
                    "UPDATE player_equipment_slot SET equipped_item_id=@itemId,updated_at=UTC_TIMESTAMP(6) " +
                    "WHERE player_id=@playerId AND slot_type=@slotType",
                    new SugarParameter("@itemId", newItemId == 0 ? null : newItemId),
                    new SugarParameter("@playerId", playerId),
                    new SugarParameter("@slotType", slotType)));

                Dictionary<int, EquipmentSlotSnapshot> committed = LoadSlots(db, playerId);
                bool tasksChanged = newItemId > 0 && target.equipped_item_id != newItemId &&
                    GM_TaskMgr.Instance.ApplyTaskProgressLocked(db, playerId, DateTime.UtcNow,
                        new TaskProgressEvent(35, 1)).Count > 0;
                db.Ado.CommitTran();
                if (tasksChanged) GM_TaskMgr.Instance.InvalidateTaskComponent(playerId);
                PutCommitted(playerId, committed, target.equipped_item_id, newItemId);
                return new EquipmentChangeResult
                {
                    Status = EquipmentStatus.Success,
                    Slots = Ordered(committed.Values)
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
            lock (playerLock.SyncRoot)
                return DecomposeLocked(command);
        }

        private EquipmentDecomposeResult DecomposeLocked(
            EquipmentDecomposeCommand command)
        {
            if (command.PlayerId <= 0 || command.ItemId <= 0 ||
                !OperationIdValidator.IsValid(command.OperationId) ||
                command.Definition == null ||
                command.Definition.ItemId != command.ItemId ||
                command.Definition.Rewards == null ||
                command.Definition.Rewards.Count == 0)
                return DecomposeFailure(EquipmentDecomposeStatus.Invalid,
                    command.OperationId, command.ItemId);

            using SqlSugarClient db = DBService.Instance.GetGameInstance();
            try
            {
                db.Ado.BeginTran();
                if (db.Ado.SqlQuery<long>(
                        "SELECT id FROM player WHERE id=@playerId FOR UPDATE",
                        new { playerId = command.PlayerId }).Count != 1)
                    throw new InvalidOperationException("Player not found.");

                EquipmentDecomposeResult previous =
                    EquipmentDecomposeOperationRepository.Instance.TryBegin(
                        db, command.PlayerId, command.OperationId, command.ItemId);
                if (previous != null)
                {
                    db.Ado.CommitTran();
                    return previous;
                }

                Player_item owned = db.Ado.SqlQuery<Player_item>(
                    "SELECT * FROM player_item WHERE player_id=@playerId " +
                    "AND item_id=@itemId AND affix_id IS NULL FOR UPDATE",
                    new { playerId = command.PlayerId, itemId = command.ItemId })
                    .SingleOrDefault();
                long reserved = owned?.is_on_use == true ? 1L : 0L;
                long ownedQuantity = owned == null ? 0 : checked((long)owned.quantity);
                EquipmentDecomposeResult result;
                Dictionary<int, long> committedQuantities = null;
                ItemGrantResult grant = null;
                if (owned == null || ownedQuantity <= reserved)
                {
                    result = DecomposeFailure(EquipmentDecomposeStatus.NotEnough,
                        command.OperationId, command.ItemId);
                }
                else
                {
                    int affected = db.Ado.ExecuteCommand(
                        "UPDATE player_item SET quantity=quantity-1 " +
                        "WHERE player_id=@playerId AND item_id=@itemId " +
                        "AND affix_id IS NULL AND quantity>@reserved",
                        new
                        {
                            playerId = command.PlayerId,
                            itemId = command.ItemId,
                            reserved
                        });
                    if (affected != 1)
                        throw new InvalidOperationException(
                            "Equipment decomposition deduction failed.");

                    grant = GM_ItemMgr.Instance.GrantRewardsLocked(
                        db, command.PlayerId, command.Definition.Rewards);
                    committedQuantities = new Dictionary<int, long>(grant.Quantities);
                    committedQuantities.TryAdd(command.ItemId, ownedQuantity - 1);
                    result = new EquipmentDecomposeResult
                    {
                        Status = EquipmentDecomposeStatus.Success,
                        GemInstances = grant.GemInstances,
                        OperationId = command.OperationId,
                        ItemId = command.ItemId,
                        Rewards = grant.Rewards.OrderBy(pair => pair.Key)
                            .Select(pair => new ItemReward
                            {
                                ItemId = pair.Key,
                                Quantity = pair.Value
                            }).ToArray()
                    };
                }

                EquipmentDecomposeOperationRepository.Instance.Complete(
                    db, command.PlayerId, command.OperationId, result,
                    result.Status == EquipmentDecomposeStatus.Success
                        ? new ItemChangeSnapshot(command.ItemId, ownedQuantity, ownedQuantity - 1) : null);
                db.Ado.CommitTran();
                if (committedQuantities != null)
                    GM_ItemMgr.Instance.SyncCommittedGrant(command.PlayerId, grant, committedQuantities);
                return result;
            }
            catch (IdempotentOperationConflictException)
            {
                TryRollback(db);
                return DecomposeFailure(EquipmentDecomposeStatus.Conflict,
                    command.OperationId, command.ItemId);
            }
            catch (Exception exception)
            {
                TryRollback(db);
                InvalidateComponents(command.PlayerId);
                logger.Error(exception,
                    $"Failed to decompose equipment {command.ItemId} for player {command.PlayerId}.");
                return DecomposeFailure(
                    exception is ItemRewardConfigurationException || exception is OverflowException
                        ? EquipmentDecomposeStatus.ConfigError
                        : EquipmentDecomposeStatus.Failed,
                    command.OperationId,
                    command.ItemId);
            }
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
            slots.OrderBy(slot => slot.SlotType).ToArray();

        private static void PutCommitted(long playerId,
            Dictionary<int, EquipmentSlotSnapshot> slots, int? oldItemId, int newItemId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity == null) return;
            entity.uEquipment.slots = slots;
            entity.uEquipment.isLoaded = true;
            if (entity.uItem.usedItemIds == null) return;
            if (oldItemId.HasValue && oldItemId.Value != newItemId)
                entity.uItem.usedItemIds.Remove(oldItemId.Value);
            if (newItemId > 0) entity.uItem.usedItemIds.Add(newItemId);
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
            using var db = DBService.Instance.GetGameInstance();
            return db.Queryable<Player_equipment_slot>().Where(s => s.player_id == id)
                .ToList().Select(s => new EquipmentSlotSnapshot
                {
                    SlotType = s.slot_type, SlotLevel = s.slot_level, EquippedItemId = s.equipped_item_id ?? 0
                }).ToArray();
        }
    }
}
