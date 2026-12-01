using Game.Core.GM_Tower;

namespace Game.Datas.GMEntities
{
    public struct TowerComponent
    {
        public bool isLoaded;
        public int seasonId;
        public TowerProgressSnapshot progress;

        public static void Init(GM_PlayerEntity entity) => Invalidate(entity);
        public static void Reset(GM_PlayerEntity entity) => Invalidate(entity);

        public static void Invalidate(GM_PlayerEntity entity)
        {
            entity.uTower.isLoaded = false;
            entity.uTower.seasonId = 0;
            entity.uTower.progress = null;
        }
    }
}
