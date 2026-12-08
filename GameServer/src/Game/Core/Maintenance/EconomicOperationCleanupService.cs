using Framework.Core.task;
using Game.Core.GM_CharacterStarUp;
using Game.Core.GM_Gacha;
using Game.Core.GM_Shop;
using Game.Core.GM_SkillUpgrade;
using Game.Core.GM_Talent;
using Game.Core.GM_Trap;
using System;

namespace Game.Core.Maintenance
{
    public sealed class EconomicOperationCleanupService
    {
        public static readonly EconomicOperationCleanupService Instance = new();
        private readonly TimerTaskWorker cleanupWorker;

        private EconomicOperationCleanupService()
        {
            cleanupWorker = new TimerTaskWorker("EconomicCleanupWorker", Cleanup,
                interval: (float)TimeSpan.FromHours(6).TotalSeconds,
                delay: (float)TimeSpan.FromMinutes(5).TotalSeconds);
        }

        public void Start()
        {
            cleanupWorker.Start();
        }

        public void Stop()
        {
            cleanupWorker.Stop();
        }

        private void Cleanup()
        {
            GM_GachaMgr.Instance.CleanupExpiredOperations();
            GM_CharacterStarUpMgr.Instance.CleanupExpiredOperations();
            GM_ShopMgr.Instance.CleanupExpiredOperations();
            GM_TalentMgr.Instance.CleanupExpiredOperations();
            GM_SkillUpgradeMgr.Instance.CleanupExpiredOperations();
            GM_TrapMgr.Instance.CleanupExpiredOperations();
        }
    }
}
