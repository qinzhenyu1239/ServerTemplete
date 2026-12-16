using Framework.Core.Idempotency;
using Framework.Core.Utils;
using SqlSugar;
using System;
using System.Linq;

namespace Game.Core.GM_Item
{
    internal sealed class ItemOperationRepository
    {
        private sealed class StoredUse
        {
            public int item_id { get; set; }
            public string response_json { get; set; }
        }

        public static readonly ItemOperationRepository Instance = new();
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();

        private ItemOperationRepository() { }

        public ItemUseResult TryBegin(
            SqlSugarClient db, long playerId, string operationId, int itemId)
        {
            int inserted = db.Ado.ExecuteCommand(
                "INSERT IGNORE INTO player_item_use_operation " +
                "(player_id,operation_id,item_id,response_json,created_at) " +
                "VALUES(@playerId,@operationId,@itemId,'',UTC_TIMESTAMP(6))",
                new SugarParameter("@playerId", playerId),
                new SugarParameter("@operationId", operationId),
                new SugarParameter("@itemId", itemId));
            if (inserted == 1) return null;

            StoredUse stored = db.Ado.SqlQuery<StoredUse>(
                    "SELECT item_id,response_json FROM player_item_use_operation " +
                    "WHERE player_id=@playerId AND operation_id=@operationId FOR UPDATE",
                    new SugarParameter("@playerId", playerId),
                    new SugarParameter("@operationId", operationId))
                .SingleOrDefault() ?? throw new InvalidOperationException(
                    "Failed to load duplicate item use operation.");
            if (stored.item_id != itemId)
            {
                logger.Warn($"idempotency_conflict operation=item_use playerId={playerId} operationId={operationId}");
                throw new IdempotentOperationConflictException(operationId);
            }
            logger.Info($"idempotency_hit operation=item_use playerId={playerId} operationId={operationId}");
            return EconomicOperationPersistence.Deserialize<ItemUseResult>(stored.response_json);
        }

        public void Complete(SqlSugarClient db, long playerId, string operationId, int itemId,
            ItemUseResult result, ItemChangeSnapshot change)
        {
            if (result == null || result.ItemId != itemId ||
                !string.Equals(result.OperationId, operationId, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "Item use result does not match the pending operation.", nameof(result));
            }

            int affected = db.Ado.ExecuteCommand(
                "UPDATE player_item_use_operation SET response_json=@responseJson,item_changes_json=@changes " +
                "WHERE player_id=@playerId AND operation_id=@operationId " +
                "AND item_id=@itemId AND response_json=''",
                new SugarParameter("@playerId", playerId),
                new SugarParameter("@operationId", operationId),
                new SugarParameter("@itemId", itemId),
                new SugarParameter("@changes", change == null ? null : EconomicOperationPersistence.Serialize(new[] { change })),
                new SugarParameter("@responseJson", EconomicOperationPersistence.Serialize(result)));
            if (affected != 1) throw new InvalidOperationException("Failed to complete item use operation.");
        }
    }
}
