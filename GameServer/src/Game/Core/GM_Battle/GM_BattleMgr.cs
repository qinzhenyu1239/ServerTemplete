using Framework.Core.Idempotency;
using Framework.Core.Utils;
using Game.Datas.DBEntities;
using SqlSugar;
using System;
using System.Linq;

namespace Game.Core.GM_Battle
{
    public sealed class GM_BattleMgr
    {
        public const short ChapterBattleType = 1;
        public const short TowerBattleType = 2;
        public const short StartOperation = 1;
        public const short SettleOperation = 2;
        public static GM_BattleMgr Instance { get; } = new();

        private GM_BattleMgr() { }

        public T TryBegin<T>(SqlSugarClient db, long playerId, string operationId,
            short operationType, long battleId, string requestHash) where T : class
        {
            DateTime now = DateTime.UtcNow;
            int inserted = db.Ado.ExecuteCommand(
                "INSERT IGNORE INTO player_battle_operation " +
                "(id,player_id,operation_id,operation_type,battle_id,request_hash,result_status,response_json,created_at,completed_at,expires_at) " +
                "VALUES(@id,@playerId,@operationId,@type,@battleId,@hash,-1,'',@now,@now,@expires)",
                new SugarParameter("@id", IdGenerator.GetNextId()),
                new SugarParameter("@playerId", playerId),
                new SugarParameter("@operationId", operationId),
                new SugarParameter("@type", operationType),
                new SugarParameter("@battleId", battleId),
                new SugarParameter("@hash", requestHash),
                new SugarParameter("@now", now),
                new SugarParameter("@expires", now.AddDays(EconomicOperationPersistence.StandardRetentionDays)));
            if (inserted == 1) return null;

            Player_battle_operation stored = db.Ado.SqlQuery<Player_battle_operation>(
                "SELECT * FROM player_battle_operation WHERE player_id=@playerId AND operation_id=@operationId FOR UPDATE",
                new SugarParameter("@playerId", playerId),
                new SugarParameter("@operationId", operationId)).Single();
            if (stored.operation_type != operationType ||
                operationType == SettleOperation && stored.battle_id != battleId ||
                !string.Equals(stored.request_hash, requestHash, StringComparison.Ordinal))
                throw new IdempotentOperationConflictException(operationId);
            return EconomicOperationPersistence.Deserialize<T>(stored.response_json);
        }

        public void Complete<T>(SqlSugarClient db, long playerId, string operationId,
            long battleId, int status, T result) =>
            CompleteSerialized(db, playerId, operationId, battleId, status, EconomicOperationPersistence.Serialize(result));

        internal void CompleteChapterStart<T>(SqlSugarClient db, Player_battle battle, string operationId,
            int status, T result)
        {
            int affected = db.Ado.ExecuteCommand(
                "INSERT INTO player_battle(battle_id,player_id,battle_type,stage_id,stamina_item_id," +
                "stamina_cost,item_changes_json,started_at,expires_at) " +
                "VALUES(@battleId,@playerId,@type,@stage,@item,@cost,@changes,@started,@expires); " +
                "UPDATE player_battle_operation SET battle_id=@battleId,result_status=@status," +
                "response_json=@response,completed_at=@now WHERE player_id=@playerId AND operation_id=@operationId " +
                "AND operation_type=@operationType AND result_status=-1",
                new { battleId = battle.battle_id, playerId = battle.player_id, type = ChapterBattleType,
                    stage = battle.stage_id, item = battle.stamina_item_id, cost = battle.stamina_cost,
                    changes = battle.item_changes_json, started = battle.started_at, expires = battle.expires_at,
                    operationId, status, operationType = StartOperation,
                    response = EconomicOperationPersistence.Serialize(result), now = DateTime.UtcNow });
            if (affected != 2) throw new InvalidOperationException("Incomplete chapter start.");
        }

        // TryBegin and the battle read already locked both unique rows. Each must
        // transition exactly once, with the same snapshot for both replay paths.
        internal void CompleteSettlement(SqlSugarClient db, long playerId, string operationId,
            long battleId, short battleType, int battleResult, int wave, DateTime settledAt,
            int status, string response)
        {
            int affected = db.Ado.ExecuteCommand(
                "UPDATE player_battle b JOIN player_battle_operation o " +
                "ON o.player_id=b.player_id AND o.battle_id=b.battle_id " +
                "SET b.status=1,b.battle_result=@battleResult,b.highest_wave=@wave," +
                "b.reward_json=@response,b.settled_at=@settledAt," +
                "o.result_status=@status,o.response_json=@response,o.completed_at=@completedAt " +
                "WHERE b.battle_id=@battleId AND b.player_id=@playerId AND b.battle_type=@battleType " +
                "AND b.status=0 AND o.operation_id=@operationId AND o.operation_type=@operationType AND o.result_status=-1",
                new { playerId, operationId, battleId, battleType, battleResult, wave, settledAt,
                    status, response, completedAt = DateTime.UtcNow, operationType = SettleOperation });
            if (affected != 2) throw new InvalidOperationException("Incomplete battle settlement.");
        }

        internal void CompleteSerialized(SqlSugarClient db, long playerId, string operationId,
            long battleId, int status, string responseJson)
        {
            int affected = db.Ado.ExecuteCommand(
                "UPDATE player_battle_operation SET battle_id=@battleId,result_status=@status,response_json=@response,completed_at=@now " +
                "WHERE player_id=@playerId AND operation_id=@operationId AND result_status=-1",
                new SugarParameter("@battleId", battleId),
                new SugarParameter("@status", status),
                new SugarParameter("@response", responseJson),
                new SugarParameter("@now", DateTime.UtcNow),
                new SugarParameter("@playerId", playerId),
                new SugarParameter("@operationId", operationId));
            if (affected != 1) throw new InvalidOperationException("Failed to complete battle operation.");
        }
    }
}
