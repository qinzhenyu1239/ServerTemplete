using Game.Core.GM_Gem;
using Game.Datas.DBEntities;
using System.Collections.Generic;

namespace Game.Datas.GMEntities
{
    public struct GemComponent
    {
        public bool isLoaded;
        internal Player_item[] bindingRows;
        public Dictionary<long, GemInstanceSnapshot> instances;
        public Dictionary<int, GemSlotSnapshot> slots;

        public static void Init(GM_PlayerEntity entity) => Invalidate(entity);
        public static void Reset(GM_PlayerEntity entity) => Invalidate(entity);

        public static void Invalidate(GM_PlayerEntity entity)
        {
            entity.uGem.isLoaded = false;
            entity.uGem.bindingRows = null;
            entity.uGem.instances = new Dictionary<long, GemInstanceSnapshot>();
            entity.uGem.slots = new Dictionary<int, GemSlotSnapshot>();
        }

        public static void EnsureLoaded(GM_PlayerEntity entity)
        {
            if (!entity.uGem.isLoaded)
                GM_GemMgr.Instance.ReloadGemComponent(entity);
        }
    }
}
