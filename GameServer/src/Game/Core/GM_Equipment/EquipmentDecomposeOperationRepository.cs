using Framework.Core.Idempotency;
using Game.Core.GM_Item;
using SqlSugar;
using System;
using System.Linq;

namespace Game.Core.GM_Equipment
{
    internal sealed class EquipmentDecomposeOperationRepository
    {
        private sealed class StoredOperation
        {
            public int item_id { get; set; }
            public string response_json { get; set; }
        }

        public static readonly EquipmentDecomposeOperationRepository Instance = new();
        private EquipmentDecomposeOperationRepository() { }

        public EquipmentDecomposeResult TryBegin(
            SqlSugarClient db, long playerId, string operationId, int itemId)
        {
            DateTime now = DateTime.UtcNow;
            int inserted = db.Ado.ExecuteCommand(
                "INSERT IGNORE INTO player_equipment_decompose_operation " +
                "(player_id,operation_id,item_id,result_status,response_json,created_at,completed_at,expires_at) " +
                "VALUES(@playerId,@operationId,@itemId,-1,'',@now,NULL,@expires)",
                new { playerId, operationId, itemId, now, expires = now.AddDays(EconomicOperationPersistence.StandardRetentionDays) });
            if (inserted == 1) return null;

            StoredOperation stored = db.Ado.SqlQuery<StoredOperation>(
                "SELECT item_id,response_json FROM player_equipment_decompose_operation " +
                "WHERE player_id=@playerId AND operation_id=@operationId FOR UPDATE",
                new { playerId, operationId }).Single();
            if (stored.item_id != itemId)
                throw new IdempotentOperationConflictException(operationId);
            return EconomicOperationPersistence.Deserialize<EquipmentDecomposeResult>(
                stored.response_json);
        }

        public void Complete(SqlSugarClient db, long playerId, string operationId,
            EquipmentDecomposeResult result, ItemChangeSnapshot change)
        {
            int affected = db.Ado.ExecuteCommand(
                "UPDATE player_equipment_decompose_operation SET " +
                "result_status=@status,response_json=@response,item_changes_json=@changes,completed_at=UTC_TIMESTAMP(6) " +
                "WHERE player_id=@playerId AND operation_id=@operationId AND result_status=-1",
                new
                {
                    status = (int)result.Status,
                    response = EconomicOperationPersistence.Serialize(result),
                    changes = change == null ? null : EconomicOperationPersistence.Serialize(new[] { change }),
                    playerId,
                    operationId
                });
            if (affected != 1)
                throw new InvalidOperationException(
                    "Failed to complete equipment decomposition operation.");
        }
    }
}
