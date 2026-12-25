using Game.Core.GM_Chapter;
using System.Collections.Generic;

namespace Game.Datas.GMEntities
{
    public struct ChapterComponent
    {
        public bool isLoaded;
        internal ChapterSnapshotResult snapshot;
        internal ChapterConfiguration snapshotConfig;
        public Dictionary<int, ChapterProgressSnapshot> progress;

        public static void Init(GM_PlayerEntity entity) => Invalidate(entity);
        public static void Reset(GM_PlayerEntity entity) => Invalidate(entity);

        public static void Invalidate(GM_PlayerEntity entity)
        {
            entity.uChapter.isLoaded = false;
            entity.uChapter.snapshot = null;
            entity.uChapter.snapshotConfig = null;
            entity.uChapter.progress = new Dictionary<int, ChapterProgressSnapshot>();
        }

        public static void EnsureLoaded(GM_PlayerEntity entity)
        {
            if (entity.uChapter.isLoaded) return;
            GM_ChapterMgr.Instance.ReloadChapterComponent(entity);
        }
    }
}
