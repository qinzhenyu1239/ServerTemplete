using Game.Core.GM_Config;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Item;
using Game.Core.GM_Task;
using Game.Datas.DBEntities;
using Game.Datas.Excels;
using Game.Datas.GMEntities;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

namespace Game.Core.GM_Gem
{
    public sealed class GM_GemMgr
    {
        public static readonly GM_GemMgr Instance = new();
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        private IReadOnlyDictionary<int, GemAffixDefinition> affixes
        { get => GM_ConfigMgr.Instance.Current.Affixes; set => GM_ConfigMgr.Instance.Writable.Affixes = value; }
        private IReadOnlyDictionary<(int EquipType, int Rarity), GemAffixDefinition[]> affixPools
        { get => GM_ConfigMgr.Instance.Current.AffixPools; set => GM_ConfigMgr.Instance.Writable.AffixPools = value; }
        private IReadOnlyDictionary<(int EquipType, int Rarity), Item> gemItems
        { get => GM_ConfigMgr.Instance.Current.GemItems; set => GM_ConfigMgr.Instance.Writable.GemItems = value; }

        private GM_GemMgr() { }

        public void Configure(IEnumerable<Item> itemRows, IEnumerable<GemID> affixRows)
        {
            Item[] items = itemRows.Where(item => item.type == 7).ToArray();
            GemAffixDefinition[] definitions = affixRows.Select(row =>
            {
                if (row.ID <= 0 || row.Rarity <= 0 ||
                    !int.TryParse(row.Desc, out int equipType) || equipType < 1 || equipType > 6 ||
                    string.IsNullOrWhiteSpace(row.Type) || string.IsNullOrWhiteSpace(row.RateValue))
                    throw new GemConfigurationException($"Invalid GemID row {row.ID}.");
                return new GemAffixDefinition
                {
                    AffixId = row.ID,
                    EquipType = equipType,
                    Rarity = row.Rarity,
                    Description = row.Description,
                    Type = row.Type,
                    RateValue = row.RateValue,
                    EffectKey = GetEffectKey(row.RateValue)
                };
            }).ToArray();
            if (definitions.Select(row => row.AffixId).Distinct().Count() != definitions.Length)
                throw new GemConfigurationException("GemID contains duplicate IDs.");
            if (items.Any(item => item.EquipTypeNum < 1 || item.EquipTypeNum > 6 || item.rarity <= 0) ||
                items.GroupBy(item => (item.EquipTypeNum, item.rarity)).Any(group => group.Count() != 1))
                throw new GemConfigurationException("Item contains invalid or duplicate gem templates.");

            Dictionary<(int, int), GemAffixDefinition[]> pools = definitions
                .GroupBy(row => (row.EquipType, row.Rarity))
                .ToDictionary(group => group.Key, group => group.OrderBy(row => row.AffixId).ToArray());
            foreach (Item item in items)
                if (!pools.ContainsKey((item.EquipTypeNum, item.rarity)))
                    throw new GemConfigurationException($"Gem item {item.id} has no affix candidates.");

            affixes = definitions.ToDictionary(row => row.AffixId);
            affixPools = pools;
            gemItems = items.ToDictionary(item => (item.EquipTypeNum, item.rarity));
        }

        public GemStateResult GetState(long playerId)
        {
            using PlayerOperationLock.Lease playerLock = PlayerOperationLock.Acquire(playerId);
            using (playerLock.Enter())
                return GetStateLocked(playerId);
        }

        private static long revision;

        internal GemStateResult GetUpdate(long playerId, long knownVersion)
        {
            using var lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter())
                return PublishState(GM_EntityMgr.Instance.Get(playerId), GetStateLocked(playerId), knownVersion);
        }

        internal bool GemsMatch(long playerId, long version)
        {
            using var lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter())
            {
                var player = GM_EntityMgr.Instance.Get(playerId);
                if (version <= 0 || player?.GemBaseline?.Version != version) return false;
                var delta = PublishState(player, GetStateLocked(playerId), version, probe: true);
                return delta.Status == GemStatus.Success && delta.BaseVersion == version &&
                    delta.Instances.Count == 0 && delta.Slots.Count == 0;
            }
        }

        internal static GemStateResult PublishState(GM_PlayerEntity player, GemStateResult state, long knownVersion, bool probe = false)
        {
            if (player == null || state.Status != GemStatus.Success) return state;
            var previous = player.GemBaseline;
            var version = probe ? knownVersion : System.Threading.Interlocked.Increment(ref revision);
            var full = new GemStateResult
            {
                Status = GemStatus.Success, Version = version, Instances = state.Instances, Slots = state.Slots
            };
            if (!probe) player.GemBaseline = full;
            if (knownVersion <= 0 || previous?.Version != knownVersion) return full;
            var old = previous.Instances.ToDictionary(x => x.InstanceUid);
            var gems = new List<GemInstanceSnapshot>();
            foreach (var gem in state.Instances)
                if (!old.Remove(gem.InstanceUid, out var prior) || prior.IsOnUse != gem.IsOnUse ||
                    prior.ItemId != gem.ItemId || prior.AffixId != gem.AffixId ||
                    prior.EquipType != gem.EquipType || prior.Rarity != gem.Rarity)
                    gems.Add(gem);
            // A UID with no item is a deletion. Slot UID zero clears that position.
            gems.AddRange(old.Keys.Select(uid => new GemInstanceSnapshot { InstanceUid = uid }));
            var slots = previous.Slots.ToDictionary(x => (x.EquipType, x.SlotIndex));
            var changed = new List<GemSlotSnapshot>();
            foreach (var slot in state.Slots)
                if (!slots.Remove((slot.EquipType, slot.SlotIndex), out var prior) || prior.InstanceUid != slot.InstanceUid)
                    changed.Add(slot);
            changed.AddRange(slots.Values.Select(x => new GemSlotSnapshot { EquipType = x.EquipType, SlotIndex = x.SlotIndex }));
            return new GemStateResult { Status = GemStatus.Success, Version = version, BaseVersion = knownVersion,
                Instances = gems, Slots = changed };
        }

        private GemStateResult GetStateLocked(long playerId)
        {
            try
            {
                (IReadOnlyList<GemInstanceSnapshot> instances,
                    IReadOnlyList<GemSlotSnapshot> slots) = ReadState(playerId);
                return new GemStateResult
                {
                    Status = GemStatus.Success,
                    Instances = instances,
                    Slots = slots
                };
            }
            catch (Exception exception)
            {
                InvalidateComponent(playerId);
                logger.Error(exception, $"Failed to load gems for player {playerId}.");
                return new GemStateResult { Status = GemStatus.Failed };
            }
        }

        private (IReadOnlyList<GemInstanceSnapshot>, IReadOnlyList<GemSlotSnapshot>) ReadState(long playerId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null)
            {
                GemComponent.EnsureLoaded(entity);
                return (entity.uGem.instances.Values.OrderBy(gem => gem.InstanceUid).ToArray(),
                    entity.uGem.slots.Values.OrderBy(slot => slot.EquipType)
                        .ThenBy(slot => slot.SlotIndex).ToArray());
            }

            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            return LoadState(db, playerId);
        }

        public IReadOnlyList<GemInstanceSnapshot> GetInstancesForInventory(long playerId)
        {
            var entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity == null) return ReadState(playerId).Item1;
            GemComponent.EnsureLoaded(entity);
            // The inventory does not consume the sorted equipment slot list.
            return entity.uGem.instances.Values.OrderBy(gem => gem.InstanceUid).ToArray();
        }

        public void ReloadGemComponent(GM_PlayerEntity entity)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            (IReadOnlyList<GemInstanceSnapshot> instances,
                IReadOnlyList<GemSlotSnapshot> slots) = LoadState(db, entity.uPlayer.playerInfo.id, entity.uGem.bindingRows);
            entity.uGem.bindingRows = null;
            entity.uGem.instances = instances.ToDictionary(gem => gem.InstanceUid);
            entity.uGem.slots = slots.ToDictionary(slot => SlotKey(slot.EquipType, slot.SlotIndex));
            entity.uGem.isLoaded = true;
        }

        private (IReadOnlyList<GemInstanceSnapshot>, IReadOnlyList<GemSlotSnapshot>) LoadState(
            SqlSugarClient db, long playerId, IReadOnlyList<Player_item> rows = null)
        {
            const string slotsSql = "SELECT equip_type,slot_index,gem_item_id FROM player_gem_slot WHERE player_id=@playerId";
            List<Player_gem_slot> slotRows;
            if (rows == null)
            {
                var result = db.Ado.SqlQuery<Player_item, Player_gem_slot>(
                    "SELECT id,item_id,affix_id FROM player_item " +
                    "WHERE player_id=@playerId AND affix_id IS NOT NULL AND quantity>0; " + slotsSql, new { playerId });
                rows = result.Item1;
                slotRows = result.Item2;
            }
            else slotRows = db.Ado.SqlQuery<Player_gem_slot>(slotsSql, new { playerId });
            HashSet<ulong> equipped = slotRows.Select(row => row.gem_item_id).ToHashSet();
            GemInstanceSnapshot[] instances = rows.Select(row => CreateSnapshot(row, equipped.Contains(row.id))).ToArray();
            GemSlotSnapshot[] slots = slotRows.Select(row => new GemSlotSnapshot
            {
                EquipType = row.equip_type,
                SlotIndex = row.slot_index,
                InstanceUid = checked((long)row.gem_item_id)
            }).ToArray();
            return (instances, slots);
        }

        public IReadOnlyList<GemInstanceSnapshot> CreateRandomGemsLocked(
            SqlSugarClient db, long playerId, IEnumerable<(Item Item, long Quantity)> grants, bool readInstances = true) =>
            GrantRandomGemsLocked(db, playerId, grants, readInstances: readInstances).Instances;

        // One progress event per rarity, only after all inserts have succeeded in the caller's transaction.
        internal (IReadOnlyList<GemInstanceSnapshot> Instances, bool TasksChanged) GrantRandomGemsLocked(
            SqlSugarClient db, long playerId, IEnumerable<(Item Item, long Quantity)> grants,
            DateTime? settlementUtc = null, bool readInstances = true)
        {
            var gems = new List<(int ItemId, int AffixId)>();
            Dictionary<int, long> acquired = null;
            foreach (var (item, quantity) in grants)
            {
                if (item == null || item.type != 7 || quantity <= 0 || quantity > 10000 ||
                    !affixPools.TryGetValue((item.EquipTypeNum, item.rarity), out GemAffixDefinition[] pool))
                    throw new GemConfigurationException("Invalid gem reward configuration.");
                if (GM_TaskMgr.Instance.TracksGemRarity(item.rarity))
                {
                    acquired ??= new();
                    acquired[item.rarity] = checked(acquired.GetValueOrDefault(item.rarity) + quantity);
                }
                for (long index = 0; index < quantity; index++)
                    gems.Add((item.id, pool[RandomNumberGenerator.GetInt32(pool.Length)].AffixId));
            }

            var result = new List<GemInstanceSnapshot>(readInstances ? gems.Count : 0);
            foreach (var batch in gems.Chunk(1000))
            {
                var parameters = new List<SugarParameter>(1 + batch.Length * 2)
                {
                    new SugarParameter("@playerId", playerId)
                };
                var values = new string[batch.Length];
                for (int index = 0; index < batch.Length; index++)
                {
                    values[index] = $"(@playerId,@item{index},@affix{index},1,0)";
                    parameters.Add(new SugarParameter($"@item{index}", batch[index].ItemId));
                    parameters.Add(new SugarParameter($"@affix{index}", batch[index].AffixId));
                }
                int inserted = db.Ado.ExecuteCommand(
                    "INSERT INTO player_item(player_id,item_id,affix_id,quantity,is_on_use) VALUES " +
                    string.Join(",", values), parameters.ToArray());
                if (inserted != batch.Length)
                    throw new InvalidOperationException("Failed to insert all gem instances.");
                if (!readInstances) continue;

                // The caller owns the player lock and transaction. Read the IDs MySQL assigned on this connection.
                var rows = db.Ado.SqlQuery<Player_item>(
                    "SELECT id,item_id,affix_id FROM player_item WHERE player_id=@playerId " +
                    "AND id>=LAST_INSERT_ID() AND affix_id IS NOT NULL ORDER BY id", new { playerId });
                if (rows.Count != batch.Length)
                    throw new InvalidOperationException("Failed to read back all inserted gem instances.");
                foreach (var row in rows)
                    result.Add(CreateSnapshot(row, false));
            }
            bool tasksChanged = acquired != null && GM_TaskMgr.Instance.ApplyTaskProgressLocked(
                db, playerId, settlementUtc ?? DateTime.UtcNow,
                acquired.Select(pair => new TaskProgressEvent(32, pair.Value, Variant: pair.Key)).ToArray()).Count > 0;
            return (result, tasksChanged);
        }

        public GemOperationResult Synthesize(GemSynthesisCommand command)
        {
            using PlayerOperationLock.Lease playerLock = PlayerOperationLock.Acquire(command.PlayerId);
            using (playerLock.Enter())
                return SynthesizeLocked(command);
        }

        private GemOperationResult SynthesizeLocked(GemSynthesisCommand command)
        {
            long[] ids = command.InstanceUids?.Distinct().OrderBy(id => id).ToArray();
            if (command.PlayerId <= 0 || ids == null || ids.Length != 3 || ids.Any(id => id <= 0))
                return Failure(GemStatus.Invalid, command.OperationId);
            string hash = OperationRequestHasher.Compute(ids[0], ids[1], ids[2]);
            var keys = new { playerId = command.PlayerId, first = ids[0], second = ids[1], third = ids[2] };
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            try
            {
                db.Ado.BeginTran();
                var player = LockPlayer(db, command.PlayerId);
                GemOperationResult previous = GemOperationRepository.Instance.TryBegin(
                    db, command.PlayerId, command.OperationId, GemOperationType.Synthesize, hash);
                if (previous != null)
                {
                    db.Ado.CommitTran();
                    return previous;
                }

                // One round trip, retaining the material-before-slot lock order.
                var locked = db.Ado.SqlQuery<Player_item, Player_gem_slot>(
                    "SELECT id,item_id,affix_id,quantity FROM player_item WHERE player_id=@playerId " +
                    "AND id IN (@first,@second,@third) ORDER BY id FOR UPDATE; " +
                    "SELECT gem_item_id FROM player_gem_slot WHERE player_id=@playerId " +
                    "AND gem_item_id IN (@first,@second,@third) FOR UPDATE", keys);
                var rows = locked.Item1;
                GemOperationResult result;
                ItemChangeSnapshot[] changes = null;
                if (rows.Count != 3 || rows.Any(row => row.quantity != 1 || row.affix_id == null))
                    result = Failure(GemStatus.NotOwned, command.OperationId);
                else if (locked.Item2.Count != 0)
                    result = Failure(GemStatus.InUse, command.OperationId);
                else
                {
                    GemInstanceSnapshot[] materials = rows.Select(row => CreateSnapshot(row, false)).ToArray();
                    if (materials.Select(gem => gem.Rarity).Distinct().Count() != 1 ||
                        materials.Select(gem => gem.EquipType).Distinct().Count() != 1)
                        result = Failure(GemStatus.RuleMismatch, command.OperationId);
                    else
                    {
                        result = CompleteSynthesis(db, command, rows, materials);
                        if (result.Status == GemStatus.Success)
                            changes = materials.Select(gem => new ItemChangeSnapshot(gem.ItemId, 1, 0,
                                gem.InstanceUid, gem.AffixId, gem.EquipType, gem.Rarity)).ToArray();
                    }
                }
                bool tasksChanged = result.Status == GemStatus.Success &&
                    GM_TaskMgr.Instance.ApplyTaskProgressForPlayerLocked(db, player, DateTime.UtcNow,
                        new TaskProgressEvent(29, 1),
                        new TaskProgressEvent(32, 1, Variant: result.ResultGem.Rarity)).Count > 0;
                GemOperationRepository.Instance.Complete(db, command.PlayerId, command.OperationId, result, changes);
                db.Ado.CommitTran();
                if (tasksChanged) GM_TaskMgr.Instance.InvalidateTaskComponent(command.PlayerId);
                if (result.Status == GemStatus.Success) InvalidateComponent(command.PlayerId);
                return result;
            }
            catch (IdempotentOperationConflictException)
            {
                TryRollback(db);
                return Failure(GemStatus.Conflict, command.OperationId);
            }
            catch (Exception exception)
            {
                TryRollback(db);
                InvalidateComponent(command.PlayerId);
                logger.Error(exception, "Gem synthesis failed.");
                return Failure(exception is GemConfigurationException ? GemStatus.ConfigError : GemStatus.Failed,
                    command.OperationId);
            }
        }

        private GemOperationResult CompleteSynthesis(SqlSugarClient db, GemSynthesisCommand command,
            IReadOnlyList<Player_item> rows, IReadOnlyList<GemInstanceSnapshot> materials)
        {
            int equipType = materials[0].EquipType;
            int targetRarity = materials[0].Rarity + 1;
            if (!gemItems.TryGetValue((equipType, targetRarity), out Item targetItem) ||
                !affixPools.TryGetValue((equipType, targetRarity), out GemAffixDefinition[] candidates))
                return Failure(GemStatus.MaxRarity, command.OperationId);

            GemAffixDefinition[] sourceAffixes = rows.Select(row => RequireAffix(row.affix_id.Value)).ToArray();
            if (sourceAffixes.Select(affix => affix.RateValue).Distinct(StringComparer.Ordinal).Count() == 1)
            {
                string sourceType = sourceAffixes[0].Type;
                candidates = candidates.Where(affix => string.Equals(affix.Type, sourceType, StringComparison.Ordinal)).ToArray();
            }
            if (candidates.Length == 0)
                throw new GemConfigurationException("No synthesis affix candidate exists.");
            GemAffixDefinition selected = candidates[RandomNumberGenerator.GetInt32(candidates.Length)];
            long resultUid = db.Ado.SqlQuery<long>(
                "INSERT INTO player_item(player_id,item_id,affix_id,quantity,is_on_use) VALUES(@playerId,@itemId,@affixId,1,0); " +
                "SELECT LAST_INSERT_ID()",
                new { playerId = command.PlayerId, itemId = targetItem.id, affixId = selected.AffixId }).Single();
            string idList = string.Join(",", materials.Select(gem => gem.InstanceUid));
            if (db.Ado.ExecuteCommand(
                $"DELETE FROM player_item WHERE player_id=@playerId AND id IN ({idList})",
                new { playerId = command.PlayerId }) != 3)
                throw new InvalidOperationException("Failed to consume synthesis materials.");
            return new GemOperationResult
            {
                Status = GemStatus.Success,
                OperationId = command.OperationId,
                ResultGem = new GemInstanceSnapshot
                {
                    InstanceUid = resultUid,
                    ItemId = targetItem.id,
                    AffixId = selected.AffixId,
                    EquipType = equipType,
                    Rarity = targetRarity
                }
            };
        }

        public GemOperationResult SetSlot(GemSlotCommand command)
        {
            using PlayerOperationLock.Lease playerLock = PlayerOperationLock.Acquire(command.PlayerId);
            using (playerLock.Enter())
                return SetSlotLocked(command);
        }

        private GemOperationResult SetSlotLocked(GemSlotCommand command)
        {
            if (command.PlayerId <= 0 || command.EquipType < 1 || command.EquipType > 6 ||
                command.SlotIndex < 0 || command.SlotIndex > 4 || command.InstanceUid < 0)
                return Failure(GemStatus.Invalid, command.OperationId);
            string hash = OperationRequestHasher.Compute(command.EquipType, command.SlotIndex, command.InstanceUid);
            for (int attempt = 0; ; attempt++)
            {
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                try
                {
                    db.Ado.BeginTran();
                    var (player, slots) = LockSlotOwner(db, command);
                    GemOperationResult previous = GemOperationRepository.Instance.TryBegin(
                        db, command.PlayerId, command.OperationId, GemOperationType.SetSlot, hash);
                    if (previous != null)
                    {
                        db.Ado.CommitTran();
                        return previous;
                    }

                    GemOperationResult result = command.InstanceUid == 0
                        ? RemoveSlot(db, command)
                        : PutSlot(db, command, slots);
                    bool tasksChanged = result.Status == GemStatus.Success && command.InstanceUid > 0 &&
                        !slots.Any(slot => slot.equip_type == command.EquipType && slot.slot_index == command.SlotIndex &&
                            slot.gem_item_id == (ulong)command.InstanceUid) &&
                        GM_TaskMgr.Instance.ApplyTaskProgressForPlayerLocked(db, player, DateTime.UtcNow,
                            new TaskProgressEvent(36, 1)).Count > 0;
                    GemOperationRepository.Instance.Complete(db, command.PlayerId, command.OperationId, result);
                    db.Ado.CommitTran();
                    if (tasksChanged) GM_TaskMgr.Instance.InvalidateTaskComponent(command.PlayerId);
                    if (result.Status == GemStatus.Success) InvalidateComponent(command.PlayerId);
                    return result;
                }
                catch (IdempotentOperationConflictException)
                {
                    TryRollback(db);
                    return Failure(GemStatus.Conflict, command.OperationId);
                }
                catch (Exception exception)
                {
                    if (DeadlockRetry.TryRollback(db, exception, attempt)) continue;
                    TryRollback(db);
                    InvalidateComponent(command.PlayerId);
                    logger.Error(exception, "Gem slot update failed.");
                    return Failure(exception is GemConfigurationException ? GemStatus.ConfigError : GemStatus.Failed,
                        command.OperationId);
                }
            }
        }

        private static GemOperationResult RemoveSlot(SqlSugarClient db, GemSlotCommand command)
        {
            db.Ado.ExecuteCommand(
                "DELETE FROM player_gem_slot WHERE player_id=@playerId AND equip_type=@equipType AND slot_index=@slotIndex",
                new { playerId = command.PlayerId, equipType = command.EquipType, slotIndex = command.SlotIndex });
            return new GemOperationResult { Status = GemStatus.Success, OperationId = command.OperationId };
        }

        private GemOperationResult PutSlot(SqlSugarClient db, GemSlotCommand command, List<Player_gem_slot> slots)
        {
            var equippedIds = slots.Where(slot => slot.equip_type == command.EquipType &&
                slot.slot_index != command.SlotIndex).Select(slot => checked((long)slot.gem_item_id));
            var rows = LockGems(db, command.PlayerId, equippedIds.Append(command.InstanceUid));
            var target = rows.SingleOrDefault(row => row.id == (ulong)command.InstanceUid);
            if (target == null || target.quantity != 1 || target.affix_id == null)
                return Failure(GemStatus.NotOwned, command.OperationId);
            GemInstanceSnapshot gem = CreateSnapshot(target, false);
            if (gem.EquipType != command.EquipType)
                return Failure(GemStatus.RuleMismatch, command.OperationId);
            if (slots.Any(slot => slot.gem_item_id == (ulong)command.InstanceUid &&
                (slot.equip_type != command.EquipType || slot.slot_index != command.SlotIndex)))
                return Failure(GemStatus.InUse, command.OperationId);

            GemAffixDefinition incoming = RequireAffix(gem.AffixId);
            if (rows.Any(row => row.id != target.id &&
                StringComparer.Ordinal.Equals(RequireAffix(row.affix_id.Value).EffectKey, incoming.EffectKey)))
                return Failure(GemStatus.DuplicateEffect, command.OperationId);
            db.Ado.ExecuteCommand(
                "INSERT INTO player_gem_slot(player_id,equip_type,slot_index,gem_item_id) " +
                "VALUES(@playerId,@equipType,@slotIndex,@instanceUid) " +
                "ON DUPLICATE KEY UPDATE gem_item_id=VALUES(gem_item_id),updated_at=UTC_TIMESTAMP(6)",
                new { playerId = command.PlayerId, equipType = command.EquipType,
                    slotIndex = command.SlotIndex, instanceUid = command.InstanceUid });
            return new GemOperationResult { Status = GemStatus.Success, OperationId = command.OperationId };
        }

        private GemInstanceSnapshot CreateSnapshot(Player_item row, bool isOnUse)
        {
            if (row.affix_id == null || !affixes.TryGetValue(row.affix_id.Value, out GemAffixDefinition affix) ||
                !gemItems.TryGetValue((affix.EquipType, affix.Rarity), out Item item) || item.id != row.item_id)
                throw new GemConfigurationException($"Stored gem {row.id} does not match configuration.");
            return new GemInstanceSnapshot
            {
                InstanceUid = checked((long)row.id),
                ItemId = row.item_id,
                AffixId = row.affix_id.Value,
                EquipType = affix.EquipType,
                Rarity = affix.Rarity,
                IsOnUse = isOnUse
            };
        }

        private GemAffixDefinition RequireAffix(int affixId) =>
            affixes.TryGetValue(affixId, out GemAffixDefinition affix)
                ? affix
                : throw new GemConfigurationException($"Unknown gem affix {affixId}.");

        private static string GetEffectKey(string rateValue)
        {
            string[] parts = rateValue.Split(',');
            if (parts.Length == 0 || string.IsNullOrWhiteSpace(parts[0]))
                throw new GemConfigurationException("Gem RateValue is empty.");
            if (parts[0] == "21")
            {
                if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[1]))
                    throw new GemConfigurationException("Gem effect 21 requires a skill parameter.");
                return parts[0] + ":" + parts[1];
            }
            return parts[0];
        }

        private static List<Player_item> LockGems(SqlSugarClient db, long playerId,
            IEnumerable<long> instanceUids)
        {
            string ids = string.Join(",", instanceUids.Distinct().OrderBy(id => id));
            if (string.IsNullOrEmpty(ids)) return new List<Player_item>();
            return db.Ado.SqlQuery<Player_item>(
                $"SELECT id,item_id,affix_id,quantity FROM player_item WHERE player_id=@playerId AND id IN ({ids}) ORDER BY id FOR UPDATE",
                new { playerId });
        }

        private const string LockPlayerSql = "SELECT id,baseLevel,createTime FROM player WHERE id=@playerId FOR UPDATE";

        private static (Player Player, List<Player_gem_slot> Slots) LockSlotOwner(
            SqlSugarClient db, GemSlotCommand command)
        {
            if (command.InstanceUid == 0) return (LockPlayer(db, command.PlayerId), null);
            // All slot writers lock the player first. Only the target equipment and
            // any other slot containing this gem can affect the result.
            var result = db.Ado.SqlQuery<Player, Player_gem_slot>(
                LockPlayerSql + "; SELECT equip_type,slot_index,gem_item_id FROM player_gem_slot " +
                "WHERE player_id=@playerId AND (equip_type=@equipType OR gem_item_id=@instanceUid)",
                new { playerId = command.PlayerId, equipType = command.EquipType, instanceUid = command.InstanceUid });
            return (result.Item1.Single(), result.Item2);
        }

        private static Player LockPlayer(SqlSugarClient db, long playerId) =>
            db.Ado.SqlQuery<Player>(LockPlayerSql,
                new { playerId }).SingleOrDefault() ?? throw new InvalidOperationException("Player not found.");

        public void InvalidateComponent(long playerId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null) GemComponent.Invalidate(entity);
        }

        private static int SlotKey(int equipType, int slotIndex) => equipType * 10 + slotIndex;
        private static GemOperationResult Failure(GemStatus status, string operationId) =>
            new() { Status = status, OperationId = operationId };
        private static void TryRollback(SqlSugarClient db)
        {
            try { db.Ado.RollbackTran(); }
            catch { }
        }
    }
}
