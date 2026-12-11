using Framework.Core.Idempotency;
using Framework.Core.task;
using Game.Core.Db;
using Game.Core.GM_Gacha;
using Game.Core.GM_MailMessage;
using Game.Core.GM_Shop;
using SqlSugar;
using System;

namespace Game.Core.Maintenance
{
    public sealed class EconomicOperationCleanupService
    {
        public static readonly EconomicOperationCleanupService Instance = new();
        private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();
        private static readonly string[] StandardRetentionTables =
        {
            "player_battle_operation",
            "player_chapter_sweep_operation",
            "player_item_use_operation",
            "player_equipment_decompose_operation",
            "player_gem_operation",
            "player_skill_upgrade_operation",
            "player_trap_operation",
            "player_character_starup_operation",
            "player_talent_operation"
        };
        private const int BatchSize = 1000;
        private readonly TimerTaskWorker cleanupWorker;
        private readonly TimerTaskWorker standardCleanupWorker;

        private EconomicOperationCleanupService()
        {
            cleanupWorker = new TimerTaskWorker("EconomicCleanupWorker", Cleanup,
                interval: (float)TimeSpan.FromHours(6).TotalSeconds,
                delay: (float)TimeSpan.FromMinutes(5).TotalSeconds);
            standardCleanupWorker = new TimerTaskWorker("StandardRetentionWorker", CleanupStandard,
                interval: 60f, delay: 60f);
        }

        public void Start()
        {
            cleanupWorker.Start();
            standardCleanupWorker.Start();
        }

        public void Stop()
        {
            standardCleanupWorker.Stop();
            cleanupWorker.Stop();
        }

        private void Cleanup()
        {
            GM_GachaMgr.Instance.CleanupExpiredOperations();
            GM_ShopMgr.Instance.CleanupExpiredOperations();
        }

        private static void CleanupStandard()
        {
            DateTime now = DateTime.UtcNow;
            using var db = DBService.Instance.GetGameInstance();
            PurgeStandardOperations(db, now);
            GM_MailMsgMgr.Instance.PurgeDeletedMail(now);
        }

        internal static int PurgeStandardOperations(SqlSugarClient db, DateTime now)
        {
            int totalDeleted = 0;
            DateTime cutoff = now.AddDays(-EconomicOperationPersistence.StandardRetentionDays);
            // Use the original creation time because retained rows were written under different policies.
            foreach (string table in StandardRetentionTables)
            {
                try
                {
                    int deleted = db.Ado.ExecuteCommand(
                        $"DELETE FROM {table} WHERE created_at <= @cutoff ORDER BY created_at LIMIT {BatchSize}",
                        new { cutoff });
                    totalDeleted += deleted;
                    if (deleted > 0) Logger.Info($"idempotency_cleanup table={table} deleted={deleted}");
                }
                catch (Exception exception)
                {
                    Logger.Error(exception, $"Failed to clean up {table}.");
                }
            }
            return totalDeleted;
        }
    }
}
