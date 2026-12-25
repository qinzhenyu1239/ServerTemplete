using Framework.Core.Idempotency;
using Framework.Core.Utils;
using Game.Core.GM_Item;
using Game.Datas.DBEntities;
using SqlSugar;
using System;
using System.Linq;

namespace Game.Core.GM_Chapter
{
    internal sealed class ChapterSweepOperationRepository
    {
        public static readonly ChapterSweepOperationRepository Instance = new();

        private ChapterSweepOperationRepository() { }

        private sealed class SweepStart
        {
            public int Inserted { get; set; }
            public int? Cleared { get; set; }
        }

        public (ChapterSweepResult Stored, int? Cleared) BeginAndLockStage(
            SqlSugarClient db, long playerId, string operationId, int stageId, string requestHash)
        {
            DateTime now = DateTime.UtcNow;
            // Only a new operation needs the stage lock. Replays must ignore current progress.
            // The scalar subquery returns NULL for a missing player and 0 for an uncleared stage.
            var start = db.Ado.SqlQuery<SweepStart>(
                "INSERT IGNORE INTO player_chapter_sweep_operation " +
                "(id,player_id,operation_id,stage_id,request_hash,result_status,response_json,created_at,completed_at,expires_at) " +
                "VALUES(@id,@playerId,@operationId,@stageId,@hash,-1,'',@now,@now,@expires); " +
                "SELECT ROW_COUNT() AS Inserted, IF(ROW_COUNT()=1, " +
                "(SELECT IF(c.cleared_at IS NULL,0,1) FROM player p " +
                "LEFT JOIN player_chapter_progress c ON c.player_id=p.id AND c.stage_id=@stageId " +
                "WHERE p.id=@playerId FOR UPDATE), NULL) AS Cleared",
                new SugarParameter("@id", IdGenerator.GetNextId()),
                new SugarParameter("@playerId", playerId),
                new SugarParameter("@operationId", operationId),
                new SugarParameter("@stageId", stageId),
                new SugarParameter("@hash", requestHash),
                new SugarParameter("@now", now),
                new SugarParameter("@expires", now.AddDays(EconomicOperationPersistence.StandardRetentionDays))).Single();
            if (start.Inserted == 1) return (null, start.Cleared);

            Player_chapter_sweep_operation stored =
                db.Ado.SqlQuery<Player_chapter_sweep_operation>(
                    "SELECT * FROM player_chapter_sweep_operation " +
                    "WHERE player_id=@playerId AND operation_id=@operationId FOR UPDATE",
                    new SugarParameter("@playerId", playerId),
                    new SugarParameter("@operationId", operationId)).Single();
            if (stored.stage_id != stageId ||
                !string.Equals(stored.request_hash, requestHash, StringComparison.Ordinal))
                throw new IdempotentOperationConflictException(operationId);
            return (EconomicOperationPersistence.Deserialize<ChapterSweepResult>(stored.response_json), null);
        }

        public void Complete(
            SqlSugarClient db, long playerId, string operationId, ChapterSweepResult result, ItemChangeSnapshot change)
        {
            int affected = db.Ado.ExecuteCommand(
                "UPDATE player_chapter_sweep_operation SET result_status=@status,response_json=@response," +
                "item_changes_json=@changes,completed_at=@now " +
                "WHERE player_id=@playerId AND operation_id=@operationId AND result_status=-1",
                new SugarParameter("@status", result.Status),
                new SugarParameter("@response", EconomicOperationPersistence.Serialize(result)),
                new SugarParameter("@changes", change == null ? null : EconomicOperationPersistence.Serialize(new[] { change })),
                new SugarParameter("@now", DateTime.UtcNow),
                new SugarParameter("@playerId", playerId),
                new SugarParameter("@operationId", operationId));
            if (affected != 1)
                throw new InvalidOperationException("Failed to complete chapter sweep operation.");
        }
    }
}
