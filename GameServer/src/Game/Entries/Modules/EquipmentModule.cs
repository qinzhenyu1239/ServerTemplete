using Game.Core.GM_Config;
using Framework.Core.Net;
using Framework.Core.RateLimiting;
using Framework.Core.Utils;
using Framework.Core.Idempotency;
using Game.Core.EntityMgr;
using Game.Core.GM_Equipment;
using Game.Core.GM_Item;
using Game.Datas.Excels;
using Game.Datas.Messages;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Entries.Modules
{
    public sealed class EquipmentModule
    {
        public static readonly EquipmentModule Instance = new EquipmentModule();
        private readonly BusinessRequestRateLimiter setLimiter = new();
        private readonly BusinessRequestRateLimiter decomposeLimiter = new();
        private IReadOnlyDictionary<int, EquipmentDecomposeDefinition> decomposeDefinitions
        { get => GM_ConfigMgr.Instance.Current.Decomposition; set => GM_ConfigMgr.Instance.Writable.Decomposition = value; }
        private EquipmentModule() { }

        public void Init()
        {
            decomposeDefinitions = BuildDecomposeDefinitions(
                GM_ConfigMgr.Instance.GetAll<Item>());
        }

        public ResGetEquipmentSlots HandlerGet(
            IdSession session, ReqGetEquipmentSlots request, long playerId)
        {
            if (!IsLoggedIn(playerId))
                return GetError(Respones.AccountIsNotLogin, "Player is not logged in.");
            if (request == null)
                return GetError(Respones.InvalidParams, "Invalid equipment request.");

            EquipmentOverviewResult result = GM_EquipmentMgr.Instance.GetOverview(playerId);
            return result.Status == EquipmentStatus.Success
                ? new ResGetEquipmentSlots
                {
                    status = (int)Respones.OK,
                    slots = MapSlots(result.Slots)
                }
                : GetError(Respones.SystemErr, "Failed to query equipment slots.");
        }

        public ResSetEquipment HandlerSet(
            IdSession session, ReqSetEquipment request, long playerId)
        {
            if (!CanMutate(session, playerId))
                return SetError(Respones.AccountIsNotLogin, "Invalid equipment session.");
            if (request == null || request.slotType < 1 || request.slotType > 6 || request.itemId < 0)
                return SetError(Respones.InvalidParams, "Invalid equipment request.");

            if (!setLimiter.TryAcquire(session, playerId))
                return SetError(Respones.RequestRateLimited, BusinessRequestRateLimiter.ErrorMessage);
            EquipmentDefinition definition = null;
            if (request.itemId > 0)
            {
                Item item = GM_ConfigMgr.Instance.Get<Item>(request.itemId.ToString()) as Item;
                if (item == null || item.type != 6 || item.EquipTypeNum != request.slotType)
                    return SetError(Respones.EquipmentTypeMismatch,
                        "The item is not equipment for the requested slot type.");
                definition = new EquipmentDefinition
                {
                    ItemId = item.id,
                    SlotType = item.EquipTypeNum
                };
            }

            EquipmentChangeResult result = GM_EquipmentMgr.Instance.SetEquipment(
                playerId, request.slotType, definition);
            if (result.Status != EquipmentStatus.Success)
            {
                return result.Status switch
                {
                    EquipmentStatus.ItemNotOwned => SetError(
                        Respones.EquipmentItemNotOwned, "The player does not own this equipment."),
                    EquipmentStatus.TypeMismatch => SetError(
                        Respones.EquipmentTypeMismatch, "Equipment slot type mismatch."),
                    EquipmentStatus.Invalid => SetError(
                        Respones.InvalidParams, "Invalid equipment request."),
                    _ => SetError(
                        Respones.EquipmentUpdateFailed, "Equipment update failed and was rolled back.")
                };
            }

            ItemInventoryResult inventory = GM_ItemMgr.Instance.GetInventoryUpdate(playerId, request.inventoryVersion);
            if (inventory.Status != ItemInventoryStatus.Success)
                return SetError(Respones.SystemErr, "Equipment changed but inventory refresh failed.");
            return new ResSetEquipment
            {
                status = (int)Respones.OK,
                slots = MapSlots(result.Slots),
                inventory = ItemModule.MapInventoryResponse(inventory)
            };
        }

        public ResDecomposeEquipment HandlerDecompose(
            IdSession session, ReqDecomposeEquipment request, long playerId)
        {
            if (!CanMutate(session, playerId))
                return DecomposeError(Respones.AccountIsNotLogin,
                    "游戏会话尚未认证。", request?.operationId, request?.itemId ?? 0);
            if (request == null || request.itemId <= 0 ||
                !OperationIdValidator.IsValid(request.operationId))
                return DecomposeError(Respones.InvalidParams,
                    "装备分解参数无效。", request?.operationId, request?.itemId ?? 0);
            if (!decomposeLimiter.TryAcquire(session, playerId))
                return DecomposeError(Respones.RequestRateLimited, BusinessRequestRateLimiter.ErrorMessage, request.operationId, request.itemId);
            if (!decomposeDefinitions.TryGetValue(
                    request.itemId, out EquipmentDecomposeDefinition definition))
                return DecomposeError(Respones.EquipmentDecomposeNotAllowed,
                    "该物品不是可分解装备。", request.operationId, request.itemId);

            EquipmentDecomposeResult result = GM_EquipmentMgr.Instance.Decompose(
                new EquipmentDecomposeCommand
                {
                    PlayerId = playerId,
                    ItemId = request.itemId,
                    OperationId = request.operationId,
                    Definition = definition
                });
            EquipmentDecomposeResultMessage message = MapDecomposeResult(result);
            return new ResDecomposeEquipment
            {
                result = message,
                inventory = message.status == (int)Respones.OK
                    ? ItemModule.MapInventoryResponse(GM_ItemMgr.Instance.GetInventoryUpdate(playerId, request.inventoryVersion))
                    : null
            };
        }

        internal static IReadOnlyDictionary<int, EquipmentDecomposeDefinition>
            BuildDecomposeDefinitions(IReadOnlyCollection<Item> rows)
        {
            if (rows == null) throw new ArgumentNullException(nameof(rows));
            Dictionary<int, Item> items = rows.ToDictionary(row => row.id);
            var result = new Dictionary<int, EquipmentDecomposeDefinition>();
            foreach (Item equipment in rows.Where(row => row.type == 6))
            {
                if (string.IsNullOrWhiteSpace(equipment.Decompose)) continue;
                var rewards = new Dictionary<int, long>();
                foreach (string token in equipment.Decompose.Split('|'))
                {
                    string[] parts = token.Split(',');
                    if (parts.Length != 2 ||
                        !int.TryParse(parts[0].Trim(), out int itemId) ||
                        !long.TryParse(parts[1].Trim(), out long quantity) ||
                        itemId <= 0 || quantity <= 0 || !items.ContainsKey(itemId))
                        throw new InvalidOperationException(
                            $"Item {equipment.id} has invalid Decompose token '{token}'.");
                    rewards.TryGetValue(itemId, out long current);
                    rewards[itemId] = checked(current + quantity);
                }
                if (rewards.Count == 0)
                    throw new InvalidOperationException(
                        $"Item {equipment.id} has an empty Decompose definition.");
                result.Add(equipment.id, new EquipmentDecomposeDefinition
                {
                    ItemId = equipment.id,
                    Rewards = rewards
                });
            }
            return result;
        }

        private static EquipmentDecomposeResultMessage MapDecomposeResult(
            EquipmentDecomposeResult result)
        {
            Respones response = result.Status switch
            {
                EquipmentDecomposeStatus.Success => Respones.OK,
                EquipmentDecomposeStatus.Invalid => Respones.InvalidParams,
                EquipmentDecomposeStatus.NotAllowed => Respones.EquipmentDecomposeNotAllowed,
                EquipmentDecomposeStatus.NotEnough => Respones.EquipmentDecomposeNotEnough,
                EquipmentDecomposeStatus.Conflict => Respones.EconomicOperationConflict,
                EquipmentDecomposeStatus.ConfigError => Respones.EquipmentDecomposeConfigError,
                _ => Respones.EquipmentDecomposeFailed
            };
            string error = result.Status switch
            {
                EquipmentDecomposeStatus.NotAllowed => "该物品不是可分解装备。",
                EquipmentDecomposeStatus.NotEnough => "没有可分解的未穿戴装备。",
                EquipmentDecomposeStatus.Conflict => "操作标识与之前的请求不一致。",
                EquipmentDecomposeStatus.ConfigError => "装备分解配置错误。",
                EquipmentDecomposeStatus.Success => null,
                EquipmentDecomposeStatus.Invalid => "装备分解参数无效。",
                _ => "装备分解未完成，请刷新背包核对结果。"
            };
            return new EquipmentDecomposeResultMessage
            {
                status = (int)response,
                errorMessage = error,
                operationId = result.OperationId,
                itemId = result.ItemId,
                rewards = result.Rewards.Select(reward => new ItemRewardMessage
                {
                    itemId = reward.ItemId,
                    quantity = reward.Quantity
                }).ToList()
            };
        }

        private static ResDecomposeEquipment DecomposeError(
            Respones status, string message, string operationId, int itemId) => new()
        {
            result = new EquipmentDecomposeResultMessage
            {
                status = (int)status,
                errorMessage = message,
                operationId = operationId,
                itemId = itemId
            }
        };

        private static List<EquipmentSlotMessage> MapSlots(
            IReadOnlyList<EquipmentSlotSnapshot> slots) => slots.Select(slot =>
                new EquipmentSlotMessage
                {
                    slotType = slot.SlotType,
                    slotLevel = slot.SlotLevel,
                    equippedItemId = slot.EquippedItemId
                }).ToList();

        private static bool IsLoggedIn(long playerId) =>
            playerId > 0 && GM_AccountEntityMgr.Instance.GetPlayerById(playerId) != null;

        private static bool CanMutate(IdSession session, long playerId) =>
            IsLoggedIn(playerId) && session != null && session.playerId == playerId &&
            ReferenceEquals(GM_EntityMgr.Instance.Get(playerId)?.uPlayer.s, session);

        private static ResGetEquipmentSlots GetError(Respones status, string message) => new()
        {
            status = (int)status,
            errorMessage = message
        };

        private static ResSetEquipment SetError(Respones status, string message) => new()
        {
            status = (int)status,
            errorMessage = message
        };
    }
}
