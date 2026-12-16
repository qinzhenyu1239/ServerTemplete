using Framework.Core.Idempotency;
using Game.Core.GM_Item;
using SqlSugar;
using System;
using System.Linq;

namespace Game.Core.GM_Talent
{
    internal sealed class TalentOperationRepository
    {
        private sealed class OperationRow
        {
            public int season_id { get; set; }
            public string request_hash { get; set; }
            public string response_json { get; set; }
        }

        public static readonly TalentOperationRepository Instance = new();
        private TalentOperationRepository() { }

        public TalentSaveResult TryBegin(SqlSugarClient db, TalentSaveCommand command, string requestHash)
        {
            DateTime now = DateTime.UtcNow;
            int inserted = db.Ado.ExecuteCommand(
                "INSERT IGNORE INTO player_talent_operation " +
                "(player_id,operation_id,season_id,request_hash,result_status,response_json,created_at,completed_at,expires_at) " +
                "VALUES(@playerId,@operationId,@seasonId,@requestHash,-1,'',@now,NULL,@expires)",
                new
                {
                    playerId = command.PlayerId,
                    operationId = command.OperationId,
                    seasonId = command.SeasonId,
                    requestHash,
                    now,
                    expires = now.AddDays(EconomicOperationPersistence.StandardRetentionDays)
                });
            if (inserted == 1) return null;

            OperationRow stored = db.Ado.SqlQuery<OperationRow>(
                "SELECT season_id,request_hash,response_json FROM player_talent_operation " +
                "WHERE player_id=@playerId AND operation_id=@operationId FOR UPDATE",
                new { playerId = command.PlayerId, operationId = command.OperationId }).Single();
            if (stored.season_id != command.SeasonId ||
                !string.Equals(stored.request_hash, requestHash, StringComparison.Ordinal))
                throw new IdempotentOperationConflictException(command.OperationId);
            return EconomicOperationPersistence.Deserialize<TalentSaveResult>(stored.response_json);
        }

        public void Complete(SqlSugarClient db, long playerId, string operationId, TalentSaveResult result,
            ItemChangeSnapshot change = null)
        {
            int affected = db.Ado.ExecuteCommand(
                "UPDATE player_talent_operation SET result_status=@status,response_json=@response," +
                "item_changes_json=@changes,completed_at=UTC_TIMESTAMP(6) WHERE player_id=@playerId AND operation_id=@operationId " +
                "AND result_status=-1",
                new
                {
                    status = (int)result.Status,
                    changes = change == null ? null : EconomicOperationPersistence.Serialize(new[] { change }),
                    response = EconomicOperationPersistence.Serialize(result),
                    playerId,
                    operationId
                });
            if (affected != 1)
                throw new InvalidOperationException("Failed to complete talent operation.");
        }
    }
}
