using Framework.Core.Idempotency;
using Framework.Core.Utils;
using Game.Datas.DBEntities;
using SqlSugar;
using System;
using System.Linq;

namespace Game.Core.GM_Shop
{
    internal sealed class ShopOperationRepository
    {
        public static readonly ShopOperationRepository Instance = new();
        internal static readonly TimeSpan Retention = TimeSpan.FromDays(EconomicOperationPersistence.StandardRetentionDays);
        private ShopOperationRepository() { }

        public ShopPurchaseResult TryBegin(SqlSugarClient db, ShopPurchaseCommand command, string hash)
        {
            DateTime now = DateTime.UtcNow;
            int inserted = db.Ado.ExecuteCommand(
                "INSERT IGNORE INTO player_shop_purchase_operation " +
                "(id,player_id,operation_id,product_id,purchase_count,request_hash,result_status,purchase_id,response_json,created_at,completed_at,expires_at) " +
                "VALUES(@id,@playerId,@operationId,@productId,@count,@hash,-1,0,'',@now,NULL,@expires)",
                new SugarParameter("@id", IdGenerator.GetNextId()), new SugarParameter("@playerId", command.PlayerId),
                new SugarParameter("@operationId", command.OperationId), new SugarParameter("@productId", command.Product.ProductId),
                new SugarParameter("@count", command.PurchaseCount), new SugarParameter("@hash", hash),
                new SugarParameter("@now", now), new SugarParameter("@expires", now.Add(Retention)));
            if (inserted == 1) return null;

            Player_shop_purchase_operation stored = db.Ado.SqlQuery<Player_shop_purchase_operation>(
                "SELECT * FROM player_shop_purchase_operation WHERE player_id=@playerId AND operation_id=@operationId FOR UPDATE",
                new SugarParameter("@playerId", command.PlayerId), new SugarParameter("@operationId", command.OperationId)).Single();
            if (stored.product_id != command.Product.ProductId || stored.purchase_count != command.PurchaseCount ||
                !string.Equals(stored.request_hash, hash, StringComparison.Ordinal))
                throw new IdempotentOperationConflictException(command.OperationId);
            return EconomicOperationPersistence.Deserialize<ShopPurchaseResult>(stored.response_json);
        }

        public void Complete(SqlSugarClient db, ShopPurchaseCommand command, ShopPurchaseResult result)
        {
            int affected = db.Ado.ExecuteCommand(
                "UPDATE player_shop_purchase_operation SET result_status=@status,purchase_id=@purchaseId,response_json=@response,completed_at=@now " +
                "WHERE player_id=@playerId AND operation_id=@operationId AND result_status=-1",
                new SugarParameter("@status", (int)result.Status), new SugarParameter("@purchaseId", result.PurchaseId),
                new SugarParameter("@response", EconomicOperationPersistence.Serialize(result)), new SugarParameter("@now", DateTime.UtcNow),
                new SugarParameter("@playerId", command.PlayerId), new SugarParameter("@operationId", command.OperationId));
            if (affected != 1) throw new InvalidOperationException("Failed to complete shop operation.");
        }
    }
}
