using Game.Core.GM_Item;
using System.Collections.Generic;

namespace Game.Datas.GMEntities
{
    public struct ItemComponent
    {
        public Dictionary<int, long> quantities;
        public HashSet<int> usedItemIds;
        public Dictionary<int, long> activityPointCycles;
        public Dictionary<int, StaminaSettlementState> staminaStates;

        public static void Init(GM_PlayerEntity entity) => Reload(entity);
        public static void Reset(GM_PlayerEntity entity) => Reload(entity);

        public static void Reload(GM_PlayerEntity entity)
        {
            GM_ItemMgr.Instance.ReloadItemComponent(entity);
        }

        public static void EnsureLoaded(GM_PlayerEntity entity)
        {
            GM_ItemMgr.Instance.EnsureLoaded(entity);
        }
    }
}
