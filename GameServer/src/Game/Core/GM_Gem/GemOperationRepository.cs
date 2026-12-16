using Framework.Core.Idempotency;
using Game.Core.GM_Item;
using Game.Datas.DBEntities;
using SqlSugar;
using System;
using System.Linq;

namespace Game.Core.GM_Gem
{
    internal sealed class GemOperationRepository
    {
        public static readonly GemOperationRepository Instance = new();
        private GemOperationRepository() { }

        public GemOperationResult TryBegin(SqlSugarClient db, long playerId,
            string operationId, GemOperationType operationType, string requestHash)
        {
            DateTime now = DateTime.UtcNow;
            int inserted = db.Ado.ExecuteCommand(
                "INSERT IGNORE INTO player_gem_operation " +
                "(player_id,operation_id,operation_type,request_hash,result_status,response_json,created_at,completed_at,expires_at) " +
                "VALUES(@playerId,@operationId,@operationType,@requestHash,-1,'',@now,NULL,@expires)",
                new { playerId, operationId, operationType = (byte)operationType, requestHash, now,
                    expires = now.AddDays(EconomicOperationPersistence.StandardRetentionDays) });
            if (inserted == 1) return null;

            Player_gem_operation stored = db.Ado.SqlQuery<Player_gem_operation>(
                "SELECT * FROM player_gem_operation WHERE player_id=@playerId AND operation_id=@operationId FOR UPDATE",
                new { playerId, operationId }).Single();
            if (stored.operation_type != (byte)operationType ||
                !string.Equals(stored.request_hash, requestHash, StringComparison.Ordinal))
                throw new IdempotentOperationConflictException(operationId);
            return EconomicOperationPersistence.Deserialize<GemOperationResult>(stored.response_json);
        }

        public void Complete(SqlSugarClient db, long playerId, string operationId,
            GemOperationResult result, ItemChangeSnapshot[] changes = null)
        {
            int affected = db.Ado.ExecuteCommand(
                "UPDATE player_gem_operation SET result_status=@status,response_json=@response," +
                "item_changes_json=@changes,completed_at=UTC_TIMESTAMP(6) " +
                "WHERE player_id=@playerId AND operation_id=@operationId AND result_status=-1",
                new
                {
                    status = (int)result.Status,
                    changes = changes == null ? null : EconomicOperationPersistence.Serialize(changes),
                    response = EconomicOperationPersistence.Serialize(result),
                    playerId,
                    operationId
                });
            if (affected != 1)
                throw new InvalidOperationException("Failed to complete gem operation.");
        }
    }
}
