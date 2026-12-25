using Game.Core.GM_Equipment;
using System.Collections.Generic;

namespace Game.Datas.GMEntities
{
    public struct EquipmentComponent
    {
        public bool isLoaded;
        internal IReadOnlyList<EquipmentSlotSnapshot> ordered;
        public Dictionary<int, EquipmentSlotSnapshot> slots;

        public static void Init(GM_PlayerEntity entity) => Invalidate(entity);
        public static void Reset(GM_PlayerEntity entity) => Invalidate(entity);

        public static void Invalidate(GM_PlayerEntity entity)
        {
            entity.uEquipment.isLoaded = false;
            entity.uEquipment.ordered = null;
            entity.uEquipment.slots = new Dictionary<int, EquipmentSlotSnapshot>();
        }

        public static void EnsureLoaded(GM_PlayerEntity entity)
        {
            if (entity.uEquipment.isLoaded) return;
            GM_EquipmentMgr.Instance.ReloadEquipmentComponent(entity);
        }
    }
}
