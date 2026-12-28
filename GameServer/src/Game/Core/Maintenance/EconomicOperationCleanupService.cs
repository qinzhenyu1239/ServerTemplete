using Framework.Core.Idempotency;
using Framework.Core.task;
using Game.Core.Db;
using Game.Core.GM_Gacha;
using Game.Core.GM_MailAdmin;
using Game.Core.GM_MailMessage;
using Game.Core.GM_Shop;
using SqlSugar;
using System;
using System.Collections.Generic;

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
            "player_afk_claim_operation",
            "player_item_use_operation",
            "player_equipment_decompose_operation",
            "player_gem_operation",
            "player_skill_upgrade_operation",
            "player_trap_operation",
            "player_character_starup_operation",
            "player_talent_operation",
            "player_item_recovery_record",
            "player_sign_in_operation",
            "player_gacha_record"
        };
        private const int BatchSize = 1000;
        private readonly TimerTaskWorker cleanupWorker;
        private readonly TimerTaskWorker standardCleanupWorker;
        private readonly SnapshotRetention snapshots = new();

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

        private void CleanupStandard()
        {
            DateTime now = DateTime.UtcNow;
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            PurgeStandardOperations(db, now);
            PurgeResourceHistory(db, now);
            snapshots.Purge(db, now);
            GM_MailMsgMgr.Instance.PurgeDeletedMail(now);
            GM_MailAdminMgr.Instance.PurgeAdminMail(db, now);
        }

        internal static int PurgeResourceHistory(SqlSugarClient db, DateTime now)
        {
            var cutoff = now.AddDays(-EconomicOperationPersistence.StandardRetentionDays);
            // The purchase log and the payment order are separate. Never delete payment orders here.
            int deleted = DeleteBatch(db, "player_shop_purchase_record", "purchased_at", cutoff);
            deleted += DeleteBatch(db, "player_battle", "settled_at", cutoff);
            // An abandoned fight has no settlement timestamp. Leave active fights alone.
            return deleted + DeleteBatch(db, "player_battle", "started_at", cutoff,
                "AND settled_at IS NULL AND expires_at <= @cutoff");
        }

        // Delete standalone snapshots. Keep progression and duplicate-claim rows, clearing only their payload.
        internal sealed class SnapshotRetention
        {
            // Skip already drained time ranges. On restart, rediscover the boundary with a non-locking read.
            private readonly Dictionary<string, object> drained = new();
            private long mailCursor;

            internal int Purge(SqlSugarClient db, DateTime now)
            {
                DateTime cutoff = now.AddDays(-EconomicOperationPersistence.StandardRetentionDays);
                long seconds = new DateTimeOffset(cutoff).ToUnixTimeSeconds();
                int changed = DeleteBatch(db, "player_initial_items_snapshot", "create_time", seconds, "AND create_time>0");
                changed += Clear("mailrecord", "claimTime", seconds, "claim_snapshot_json", "NULL", "AND claimTime>0");
                changed += Clear("mailmessage", "claimTime", seconds, "claim_snapshot_json", "NULL", "AND claimTime>0");
                try { changed += GM_MailMsgMgr.Instance.TrimClaimReceipts(db, seconds, ref mailCursor); }
                catch (Exception ex) { Logger.Error(ex, "Failed to trim partial mail receipts."); }
                changed += Clear("player_sign_in_record", "created_at", cutoff, "reward_snapshot_json", "NULL", "AND record_type=1");
                changed += Clear("player_task_reward_claim", "claimed_at", cutoff, "reward_snapshot_json", "'[]'");
                changed += Clear("player_activity_point_reward_claim", "claimed_at", cutoff, "reward_snapshot_json", "'[]'");
                return changed;

                int Clear(string table, string time, object until, string column, string empty, string condition = "")
                {
                    try
                    {
                        bool seen = drained.TryGetValue(table, out var after);
                        string predicate = $"{time}<=@until {condition} AND {column} IS NOT NULL" +
                            (empty == "NULL" ? "" : $" AND {column}<>'[]'") +
                            (seen ? $" AND {time}>@after" : "");
                        var args = new { until, after };
                        object first = db.Ado.GetScalar($"SELECT {time} FROM {table} WHERE {predicate} ORDER BY {time} LIMIT 1", args);
                        if (first == null || first == DBNull.Value)
                        {
                            drained[table] = until;
                            return 0;
                        }
                        int count = db.Ado.ExecuteCommand(
                            $"UPDATE {table} SET {column}={empty} WHERE {time}>=@first AND {predicate} ORDER BY {time} LIMIT {BatchSize}",
                            new { first, until, after });
                        if (count < BatchSize) drained[table] = until;
                        return count;
                    }
                    catch (Exception ex)
                    {
                        Logger.Error(ex, $"Failed to clean up snapshots in {table}.");
                        return 0;
                    }
                }
            }
        }

        private static int DeleteBatch(SqlSugarClient db, string table, string time, object cutoff, string condition = "")
        {
            try
            {
                int deleted = db.Ado.ExecuteCommand(
                    $"DELETE FROM {table} WHERE {time} <= @cutoff {condition} ORDER BY {time} LIMIT {BatchSize}",
                    new { cutoff });
                if (deleted > 0) Logger.Info($"resource_cleanup table={table} deleted={deleted}");
                return deleted;
            }
            catch (Exception exception)
            {
                Logger.Error(exception, $"Failed to clean up {table}.");
                return 0;
            }
        }

        internal static int PurgeStandardOperations(SqlSugarClient db, DateTime now)
        {
            int totalDeleted = 0;
            DateTime cutoff = now.AddDays(-EconomicOperationPersistence.StandardRetentionDays);
            // Use the original creation time because retained rows were written under different policies.
            foreach (string table in StandardRetentionTables)
                totalDeleted += DeleteBatch(db, table, "created_at", cutoff);
            return totalDeleted;
        }
    }
}
