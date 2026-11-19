using Framework.Core.Idempotency;
using Framework.Core.Utils;
using Game.Datas.DBEntities;
using SqlSugar;
using System;
using System.Linq;

namespace Game.Core.GM_Chapter
{
    internal sealed class StageBattleOperationRepository
    {
        public static readonly StageBattleOperationRepository Instance = new();
        private static readonly TimeSpan Retention = TimeSpan.FromDays(30);
        private StageBattleOperationRepository() { }

        public T TryBegin<T>(SqlSugarClient db, long playerId, string operationId,
            byte operationType, long battleId, string requestHash) where T : class
        {
            DateTime now = DateTime.UtcNow;
            int inserted = db.Ado.ExecuteCommand(
                "INSERT IGNORE INTO player_stage_battle_operation " +
                "(id,player_id,operation_id,operation_type,battle_id,request_hash,result_status,response_json,created_at,completed_at,expires_at) " +
                "VALUES(@id,@playerId,@operationId,@type,@battleId,@hash,-1,'',@now,@now,@expires)",
                new SugarParameter("@id", IdGenerator.GetNextId()),
                new SugarParameter("@playerId", playerId),
                new SugarParameter("@operationId", operationId),
                new SugarParameter("@type", operationType),
                new SugarParameter("@battleId", battleId),
                new SugarParameter("@hash", requestHash),
                new SugarParameter("@now", now),
                new SugarParameter("@expires", now.Add(Retention)));
            if (inserted == 1) return null;

            Player_stage_battle_operation stored = db.Ado.SqlQuery<Player_stage_battle_operation>(
                "SELECT * FROM player_stage_battle_operation WHERE player_id=@playerId AND operation_id=@operationId FOR UPDATE",
                new SugarParameter("@playerId", playerId),
                new SugarParameter("@operationId", operationId)).Single();
            if (stored.operation_type != operationType ||
                operationType == 2 && stored.battle_id != battleId ||
                !string.Equals(stored.request_hash, requestHash, StringComparison.Ordinal))
                throw new IdempotentOperationConflictException(operationId);
            return EconomicOperationPersistence.Deserialize<T>(stored.response_json);
        }

        public void Complete<T>(SqlSugarClient db, long playerId, string operationId,
            long battleId, int status, T result)
        {
            int affected = db.Ado.ExecuteCommand(
                "UPDATE player_stage_battle_operation SET battle_id=@battleId,result_status=@status,response_json=@response,completed_at=@now " +
                "WHERE player_id=@playerId AND operation_id=@operationId AND result_status=-1",
                new SugarParameter("@battleId", battleId),
                new SugarParameter("@status", status),
                new SugarParameter("@response", EconomicOperationPersistence.Serialize(result)),
                new SugarParameter("@now", DateTime.UtcNow),
                new SugarParameter("@playerId", playerId),
                new SugarParameter("@operationId", operationId));
            if (affected != 1) throw new InvalidOperationException("Failed to complete stage operation.");
        }
    }
}
