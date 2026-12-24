using Game.Core.GM_Config;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Item;
using Game.Core.GM_Tower;
using Game.Datas.DBEntities;
using Game.Datas.GMEntities;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Core.GM_Shop
{
    public sealed class GM_ShopMgr
    {
        public static readonly GM_ShopMgr Instance = new();
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        private GM_ShopMgr() { }

        public void ReloadShopComponent(GM_PlayerEntity entity)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            entity.uShop.productStates = DatabaseTimings.BeginSql(db).Queryable<Player_shop_product_state>()
                .Where(row => row.player_id == entity.uPlayer.playerInfo.id).ToList()
                .ToDictionary(row => row.product_id);
            entity.uShop.isLoaded = true;
        }

        public ShopSnapshotResult GetSnapshot(long playerId, IReadOnlyCollection<ShopProductDefinition> products) =>
            GetSortedSnapshot(playerId, ShopCatalog.Sort(products));

        internal ShopSnapshotResult GetSnapshot(long playerId, ShopCatalog catalog, int type) =>
            GetSortedSnapshot(playerId, catalog.Select(type));

        private ShopSnapshotResult GetSortedSnapshot(long playerId, IReadOnlyList<ShopProductDefinition> products)
        {
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter()) return GetSnapshotLocked(playerId, products);
        }

        private ShopSnapshotResult GetSnapshotLocked(long playerId, IReadOnlyCollection<ShopProductDefinition> products)
        {
            try
            {
                Player player = GM_EntityMgr.Instance.Get(playerId)?.uPlayer.playerInfo;
                if (player?.id != playerId)
                    player = GM_AccountEntityMgr.Instance.GetPlayerById(playerId);
                if (player == null)
                    return new ShopSnapshotResult { Status = ShopStatus.PlayerNotFound };

                DateTime now = DateTime.UtcNow;
                GM_TowerMgr towerManager = GM_TowerMgr.Instance;
                TowerSeasonDefinition season = towerManager.GetCurrentSeason(now);
                var availableProducts = new List<ShopProductDefinition>(products.Count);
                var currencyByShopType = new Dictionary<int, int>();
                bool needsTower = false;
                foreach (var product in products)
                {
                    if (!product.IsInSeason(season?.SeasonId) || now >= product.CloseUtc) continue;
                    availableProducts.Add(product);
                    needsTower |= product.TaskType == 1;
                    // The first positive currency must come from a currently visible product.
                    if (!currencyByShopType.TryGetValue(product.ShopType, out int currency) || currency == 0)
                        currencyByShopType[product.ShopType] = Math.Max(0, product.ShowCurrencyItemId);
                }
                if (availableProducts.Count == 0)
                    return new ShopSnapshotResult { Status = ShopStatus.Success, ServerUtc = now };

                int towerHighestFloor = needsTower ? towerManager.GetShopFloor(player, season) : 0;
                IReadOnlyDictionary<int, Player_shop_product_state> states = ReadProductStates(playerId);
                int[] itemIds = currencyByShopType.Values.Where(id => id > 0).Distinct().ToArray();
                return new ShopSnapshotResult
                {
                    Status = ShopStatus.Success,
                    ServerUtc = now,
                    Products = availableProducts
                        .Select(p => BuildSnapshot(p, states.TryGetValue(p.ProductId, out var state) ? state : null,
                            towerHighestFloor, now)).ToList(),
                    DisplayCurrencyByShopType = currencyByShopType,
                    ItemBalances = itemIds.Length == 0 ? new Dictionary<int, long>() :
                        GM_ItemMgr.Instance.GetQuantitiesLocked(playerId, itemIds, now, settleExpired: true)
                };
            }
            catch (Exception error)
            {
                InvalidateShopComponent(playerId);
                logger.Error(error, $"Failed to query shop for player {playerId}.");
                return new ShopSnapshotResult { Status = ShopStatus.Failed };
            }
        }

        private IReadOnlyDictionary<int, Player_shop_product_state> ReadProductStates(long playerId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null)
            {
                ShopComponent.EnsureLoaded(entity);
                return entity.uShop.productStates;
            }
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            return DatabaseTimings.BeginSql(db).Queryable<Player_shop_product_state>().Where(row => row.player_id == playerId)
                .ToList().ToDictionary(row => row.product_id);
        }

        public ShopPurchaseResult Purchase(ShopPurchaseCommand command)
        {
            if (command == null || command.PlayerId <= 0 || command.Product == null ||
                command.PurchaseCount < 1 || command.PurchaseCount > ShopPurchaseRules.MaxPurchaseCount)
                return Failure(ShopStatus.Unavailable, command?.OperationId);
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(command.PlayerId);
            using (lease.Enter()) return PurchaseLocked(command);
        }

        private ShopPurchaseResult PurchaseLocked(ShopPurchaseCommand command)
        {
            TowerProgressSnapshot towerProgress = null;
            if (command.Product.TaskType == 1)
            {
                TowerSnapshotResult towerResult = GM_TowerMgr.Instance.GetSnapshot(command.PlayerId);
                if (towerResult.Status != (int)Respones.OK || towerResult.Progress == null)
                    return Failure(ShopStatus.Failed, command.OperationId);
                towerProgress = towerResult.Progress;
            }
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            bool transaction = false;
            try
            {
                db.Ado.BeginTran(); transaction = true;
                Player player = db.Ado.SqlQuery<Player>("SELECT id FROM player WHERE id=@id FOR UPDATE",
                    new SugarParameter("@id", command.PlayerId)).SingleOrDefault();
                if (player == null) return Rollback(ShopStatus.Failed);
                string hash = OperationRequestHasher.Compute(command.Product.ProductId, command.PurchaseCount);
                ShopPurchaseResult previous = ShopOperationRepository.Instance.TryBegin(db, command, hash);
                if (previous != null) { db.Ado.CommitTran(); transaction = false; return previous; }

                DateTime now = db.Ado.SqlQuery<DateTime>("SELECT UTC_TIMESTAMP(6)").Single();
                ShopProductDefinition product = command.Product;
                int? seasonId = GM_TowerMgr.Instance.GetCurrentSeason(now)?.SeasonId;
                if (!product.IsInSeason(seasonId) ||
                    now < product.OpenUtc || product.CloseUtc.HasValue && now >= product.CloseUtc.Value)
                    return CompleteFailure(ShopStatus.Unavailable);
                int towerHighestFloor = product.TaskType == 1
                    ? towerProgress?.SeasonId == seasonId ? towerProgress.HighestFloor : 0
                    : 0;
                if (product.TaskType == 1 && towerHighestFloor < product.TaskValue)
                    return CompleteFailure(ShopStatus.Locked);
                if (product.PayType == 2 || product.PayType == 5)
                    return CompleteFailure(ShopStatus.PaymentUnsupported);

                db.Ado.ExecuteCommand(
                    "INSERT IGNORE INTO player_shop_product_state(player_id,product_id,period_purchase_count,lifetime_purchase_count,updated_at) " +
                    "VALUES(@playerId,@productId,0,0,@now)", new SugarParameter("@playerId", command.PlayerId),
                    new SugarParameter("@productId", product.ProductId), new SugarParameter("@now", now));
                Player_shop_product_state state = db.Ado.SqlQuery<Player_shop_product_state>(
                    "SELECT * FROM player_shop_product_state WHERE player_id=@playerId AND product_id=@productId FOR UPDATE",
                    new SugarParameter("@playerId", command.PlayerId), new SugarParameter("@productId", product.ProductId)).Single();
                ShopPeriod period = ShopPeriodCalculator.GetPeriod(product, now);
                long periodCount = state.period_start_utc.HasValue && state.period_start_utc.Value == period.StartUtc
                    ? checked((long)state.period_purchase_count) : 0;
                long lifetimeCount = checked((long)state.lifetime_purchase_count);
                if (product.PeriodLimit > 0 && command.PurchaseCount > product.PeriodLimit - periodCount ||
                    product.LifetimeLimit > 0 && command.PurchaseCount > product.LifetimeLimit - lifetimeCount)
                    return CompleteFailure(ShopStatus.LimitReached);

                if (product.ShopType == 4)
                {
                    foreach (var reward in product.Rewards)
                    {
                        if (GM_ConfigMgr.Instance.Get<Game.Datas.Excels.Item>(reward.ItemId.ToString())
                            is not Game.Datas.Excels.Item { type: 5 }) continue;
                        if (GM_ItemMgr.Instance.ReadStoredItem(db, command.PlayerId, reward.ItemId)?.quantity > 0)
                            return CompleteFailure(ShopStatus.LimitReached);
                        if (reward.Quantity != 1 || command.PurchaseCount != 1)
                            return CompleteFailure(ShopStatus.ConfigError);
                    }
                }

                var balances = new Dictionary<int, long>();
                long totalCost = 0;
                string costSnapshot = null;
                if (product.PayType == 3 || product.PayType == 4)
                {
                    totalCost = checked(product.ActualCost * command.PurchaseCount);
                    long quantity = GM_ItemMgr.Instance.DeductItemLocked(
                        db, command.PlayerId, product.CostItemId, totalCost);
                    if (quantity < 0) return CompleteFailure(ShopStatus.CurrencyNotEnough);
                    balances[product.CostItemId] = quantity;
                    costSnapshot = ItemChangeSnapshot.Cost(product.CostItemId, totalCost, quantity);
                }

                Dictionary<int, long> configuredRewards = product.Rewards.ToDictionary(
                    reward => reward.ItemId,
                    reward => checked(reward.Quantity * command.PurchaseCount));
                ItemGrantResult grant = GM_ItemMgr.Instance.GrantRewardsLocked(db, command.PlayerId, configuredRewards);
                foreach (var pair in grant.Quantities) balances[pair.Key] = pair.Value;

                state.period_start_utc = period.StartUtc;
                state.period_purchase_count = checked((uint)(periodCount + command.PurchaseCount));
                state.lifetime_purchase_count = checked((ulong)(lifetimeCount + command.PurchaseCount));
                state.last_purchase_at = now;
                state.updated_at = now;
                int updated = db.Ado.ExecuteCommand(
                    "UPDATE player_shop_product_state SET period_start_utc=@periodStart,period_purchase_count=@periodCount," +
                    "lifetime_purchase_count=@lifetimeCount,last_purchase_at=@now,updated_at=@now " +
                    "WHERE player_id=@playerId AND product_id=@productId",
                    new SugarParameter("@periodStart", period.StartUtc), new SugarParameter("@periodCount", state.period_purchase_count),
                    new SugarParameter("@lifetimeCount", state.lifetime_purchase_count), new SugarParameter("@now", now),
                    new SugarParameter("@playerId", command.PlayerId), new SugarParameter("@productId", product.ProductId));
                if (updated != 1) throw new InvalidOperationException("Failed to update shop purchase state.");

                long purchaseId = IdGenerator.GetNextId();
                int recorded = db.Ado.ExecuteCommand(
                    "INSERT INTO player_shop_purchase_record(id,player_id,operation_id,product_id,purchase_count,shop_type,pay_type," +
                    "cost_item_id,cost_quantity,item_changes_json,payment_order_id,reward_json,gem_instances_json,purchased_at) " +
                    "VALUES(@id,@playerId,@operationId,@productId,@purchaseCount,@shopType,@payType,@costItemId,@cost,@changes,0,@rewards,@gems,@now)",
                    new SugarParameter("@id", purchaseId), new SugarParameter("@playerId", command.PlayerId),
                    new SugarParameter("@operationId", command.OperationId), new SugarParameter("@productId", product.ProductId),
                    new SugarParameter("@purchaseCount", command.PurchaseCount),
                    new SugarParameter("@shopType", product.ShopType), new SugarParameter("@payType", product.PayType),
                    new SugarParameter("@costItemId", product.PayType is 3 or 4 ? product.CostItemId : 0),
                    new SugarParameter("@cost", totalCost),
                    new SugarParameter("@changes", costSnapshot),
                    new SugarParameter("@gems", grant.Gems.Count == 0 ? null : EconomicOperationPersistence.Serialize(grant.Gems)),
                    new SugarParameter("@rewards", EconomicOperationPersistence.Serialize(grant.Rewards)),
                    new SugarParameter("@now", now));
                if (recorded != 1) throw new InvalidOperationException("Failed to record shop purchase.");

                var result = new ShopPurchaseResult
                {
                    Status = ShopStatus.Success, OperationId = command.OperationId, PurchaseId = purchaseId,
                    Product = BuildSnapshot(product, state, towerHighestFloor, now),
                    Rewards = new Dictionary<int, long>(grant.Rewards), ItemBalances = balances
                };
                ShopOperationRepository.Instance.Complete(db, command, result);
                db.Ado.CommitTran(); transaction = false;
                SynchronizePurchase(command.PlayerId, grant, balances, state);
                return result;
            }
            catch (IdempotentOperationConflictException)
            {
                if (transaction) db.Ado.RollbackTran();
                return Failure(ShopStatus.Conflict, command.OperationId);
            }
            catch (Exception error)
            {
                if (transaction) { try { db.Ado.RollbackTran(); } catch { } }
                InvalidateShopComponent(command.PlayerId);
                logger.Error(error, $"Shop purchase failed for player {command.PlayerId}.");
                return Failure(ShopStatus.Failed, command.OperationId);
            }

            ShopPurchaseResult Rollback(ShopStatus status)
            {
                db.Ado.RollbackTran(); transaction = false;
                return Failure(status, command.OperationId);
            }

            ShopPurchaseResult CompleteFailure(ShopStatus status)
            {
                ShopPurchaseResult result = Failure(status, command.OperationId);
                ShopOperationRepository.Instance.Complete(db, command, result);
                db.Ado.CommitTran(); transaction = false;
                return result;
            }
        }

        public int CleanupExpiredOperations(int batchSize = 10000)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            return db.Ado.ExecuteCommand(
                $"DELETE FROM player_shop_purchase_operation WHERE expires_at < UTC_TIMESTAMP(6) LIMIT {Math.Max(1, batchSize)}");
        }

        private static ShopProductSnapshot BuildSnapshot(
            ShopProductDefinition product, Player_shop_product_state state, int towerHighestFloor, DateTime now)
        {
            ShopPeriod period = ShopPeriodCalculator.GetPeriod(product, now);
            long periodCount = state?.period_start_utc == period.StartUtc
                ? checked((long)state.period_purchase_count) : 0;
            long lifetimeCount = state == null ? 0 : checked((long)state.lifetime_purchase_count);
            ShopAvailability availability;
            string text;
            if (now < product.OpenUtc) { availability = ShopAvailability.NotOpen; text = "尚未开放"; }
            else if (product.TaskType == 1 && towerHighestFloor < product.TaskValue) { availability = ShopAvailability.Locked; text = product.LockText; }
            else if (product.PayType is 2 or 5) { availability = ShopAvailability.PaymentUnsupported; text = "暂未开放"; }
            else if (product.PeriodLimit > 0 && periodCount >= product.PeriodLimit || product.LifetimeLimit > 0 && lifetimeCount >= product.LifetimeLimit)
            { availability = ShopAvailability.SoldOut; text = "已售罄"; }
            else { availability = ShopAvailability.Available; text = string.Empty; }
            long remaining = -1;
            if (product.PeriodLimit > 0) remaining = Math.Max(0, product.PeriodLimit - periodCount);
            if (product.LifetimeLimit > 0) remaining = remaining < 0
                ? Math.Max(0, product.LifetimeLimit - lifetimeCount)
                : Math.Min(remaining, Math.Max(0, product.LifetimeLimit - lifetimeCount));
            return new ShopProductSnapshot
            {
                Definition = product, Availability = availability, AvailabilityText = text,
                PeriodPurchased = periodCount, LifetimePurchased = lifetimeCount, RemainingCount = remaining,
                NextRefreshUtc = product.PeriodLimit > 0 ? period.NextUtc : null
            };
        }

        private static ShopPurchaseResult Failure(ShopStatus status, string operationId) =>
            new() { Status = status, OperationId = operationId };

        internal void SynchronizePurchase(long playerId, ItemGrantResult grant,
            IReadOnlyDictionary<int, long> balances, Player_shop_product_state state)
        {
            try
            {
                if (GM_ItemMgr.Instance.SyncCommittedGrant(playerId, grant, balances))
                    SyncCommittedState(playerId, state);
                else
                    InvalidateShopComponent(playerId);
            }
            catch (Exception error)
            {
                GM_ItemMgr.InvalidateCommittedRewards(playerId);
                InvalidateShopComponent(playerId);
                logger.Error(error, $"Purchase committed but cache synchronization failed for player {playerId}.");
            }
        }

        private static void SyncCommittedState(long playerId, Player_shop_product_state state)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity?.uShop.isLoaded == true) entity.uShop.productStates[state.product_id] = state;
        }

        private static void InvalidateShopComponent(long playerId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null) ShopComponent.Invalidate(entity);
        }
    }
}
