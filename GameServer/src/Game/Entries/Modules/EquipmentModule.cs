using Framework.Core.Net;
using Framework.Core.Utils;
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
        private EquipmentModule() { }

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

            EquipmentDefinition definition = null;
            if (request.itemId > 0)
            {
                Item item = ExcelUtils.GetConfigData<Item>(request.itemId.ToString()) as Item;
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

            ItemInventoryResult inventory = GM_ItemMgr.Instance.GetAllItems(playerId);
            if (inventory.Status != ItemInventoryStatus.Success)
                return SetError(Respones.SystemErr, "Equipment changed but inventory refresh failed.");
            return new ResSetEquipment
            {
                status = (int)Respones.OK,
                slots = MapSlots(result.Slots),
                inventory = new ResGetPlayerItems
                {
                    status = (int)Respones.OK,
                    items = inventory.Items.Select(item => new PlayerItemMessage
                    {
                        itemId = item.ItemId,
                        quantity = item.Quantity,
                        isOnUse = item.IsOnUse
                    }).ToList()
                }
            };
        }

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
