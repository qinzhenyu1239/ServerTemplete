using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Gem;
using Game.Datas.DBEntities;

namespace Game.Core.GM_Item;

public sealed partial class GM_ItemMgr
{
    // The admin manager holds the player lock. Preview reset/recovery without advancing any cursor.
    internal IEnumerable<PlayerItemSnapshot> ReadForAdmin(long playerId, DateTime now)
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
            using var db = DBService.Instance.GetGameInstance();
            stamina = new();
            foreach (var row in db.Queryable<Player_item>().Where(x => x.player_id == playerId && x.affix_id == null).ToList())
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
        foreach (var gem in GM_GemMgr.Instance.GetInstancesForInventory(playerId))
            yield return new PlayerItemSnapshot { ItemId = gem.ItemId, Quantity = 1, IsOnUse = gem.IsOnUse,
                InstanceUid = gem.InstanceUid, AffixId = gem.AffixId };
    }
}
