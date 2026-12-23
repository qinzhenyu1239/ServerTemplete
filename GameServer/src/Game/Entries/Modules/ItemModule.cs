using Game.Core.GM_Config;
using Framework.Core.Idempotency;
using Framework.Core.Net;
using Framework.Core.RateLimiting;
using Framework.Core.Utils;
using Game.Core.EntityMgr;
using Game.Core.GM_Item;
using Game.Datas.Excels;
using Game.Datas.Messages;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Game.Entries.Modules
{
    /// <summary>
    /// Validates item requests and prepares configuration used by the domain manager.
    /// </summary>
    public sealed class ItemModule
    {
        public static readonly ItemModule Instance = new ItemModule();
        private readonly BusinessRequestRateLimiter useLimiter = new();
        private readonly BusinessRequestRateLimiter skinLimiter = new();

        private ItemModule() { }

        public void Init()
        {
            var recovery = BuildStaminaConfigurations(GM_ConfigMgr.Instance.GetAll<PhysicalPower>());
            foreach (var rule in recovery)
            {
                var item = GM_ConfigMgr.Instance.Get<Item>(rule.ItemId.ToString(CultureInfo.InvariantCulture));
                if (item == null || item.type == 7 || item.ItemMAX > 0 && item.ItemMAX < rule.NaturalCap)
                    throw new InvalidOperationException($"Invalid PhysicalPower item or cap: {rule.ItemId}.");
            }
            GM_ItemMgr.Instance.ConfigureStamina(recovery);
            GM_ConfigMgr.Instance.Writable.InitialInventory = GM_AccountEntityMgr.LoadInitialPlayerItems();

            GM_ItemMgr.Instance.ConfigureActivityPoints(BuildActivityPointCycles(
                GM_ConfigMgr.Instance.GetAll<Activity>(),
                GM_ConfigMgr.Instance.GetAll<Activity_Data>(),
                GM_ConfigMgr.Instance.GetAll<SevenIntegral>()));

            var groups =
                GM_ConfigMgr.Instance.GetAll<Dropgroup>();
            var bases =
                GM_ConfigMgr.Instance.GetAll<Dropbase>();
            if (groups.Count == 0 && bases.Count == 0)
            {
                GM_ItemMgr.Instance.ConfigureUse(null);
                NLog.LogManager.GetCurrentClassLogger().Warn(
                    "Item use disabled: export Dropgroup/Dropbase before enabling item use.");
                return;
            }

            GM_ItemMgr.Instance.ConfigureUse(BuildUseConfiguration(
                GM_ConfigMgr.Instance.GetAll<Item>(), groups, bases));
        }

        internal static IReadOnlyDictionary<int, int> BuildActivityPointCycles(
            IReadOnlyCollection<Activity> activities, IReadOnlyCollection<Activity_Data> data,
            IReadOnlyCollection<SevenIntegral> rewards)
        {
            var result = new Dictionary<int, int>();
            var dataById = data.ToDictionary(row => row.Activity_DataID);
            var rewardsById = rewards.ToDictionary(row => row.ID);
            foreach (var activity in activities)
            {
                if (activity.Activity_Switch != "1") continue;
                int cycle = string.IsNullOrWhiteSpace(activity.Activity_Cycle) ? 0 : int.Parse(activity.Activity_Cycle, CultureInfo.InvariantCulture);
                if (cycle is < 0 or > 3) throw new InvalidOperationException("Invalid activity cycle.");
                var details = dataById[activity.Activity_DataID];
                foreach (var rewardId in (details.Reward_Grades ?? "").Split(',',
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    int itemId = int.Parse(rewardsById[rewardId].ItemID, CultureInfo.InvariantCulture);
                    if (GM_ConfigMgr.Instance.Get<Item>(itemId.ToString(CultureInfo.InvariantCulture)) == null)
                        throw new InvalidOperationException($"Unknown activity point item {itemId}.");
                    if (result.TryGetValue(itemId, out int existing) && existing != cycle)
                        throw new InvalidOperationException($"Activity point item {itemId} has conflicting cycles.");
                    result[itemId] = cycle;
                }
            }
            return result.Where(pair => pair.Value != 0).ToDictionary(pair => pair.Key, pair => pair.Value);
        }

        internal static IReadOnlyList<StaminaRecoveryConfiguration> BuildStaminaConfigurations(
            IReadOnlyCollection<PhysicalPower> rows)
        {
            if (rows == null || rows.Count == 0)
                throw new InvalidOperationException("PhysicalPower must contain at least one row.");
            if (rows.Select(row => row.ID).Distinct().Count() != rows.Count ||
                rows.Select(row => row.ItemID).Distinct().Count() != rows.Count)
                throw new InvalidOperationException("PhysicalPower contains duplicate IDs.");

            return rows.OrderBy(row => row.ID).Select(row =>
            {
                if (row.ID <= 0 || row.ItemID <= 0 || row.Vit_Max <= 0 ||
                    row.Vit_Limit < row.Vit_Max || row.RecoverSec < 0 ||
                    !TimeSpan.TryParseExact(
                        row.Refresh_Time,
                        @"h\:mm",
                        CultureInfo.InvariantCulture,
                        out TimeSpan resetTime) || resetTime >= TimeSpan.FromDays(1))
                {
                    throw new InvalidOperationException(
                        $"PhysicalPower row {row.ID} contains invalid recovery values.");
                }

                return new StaminaRecoveryConfiguration
                {
                    ItemId = row.ItemID,
                    NaturalCap = row.Vit_Max,
                    InventoryLimit = row.Vit_Limit,
                    RecoverySeconds = row.RecoverSec,
                    DailyResetTime = resetTime,
                    BusinessUtcOffset = TimeSpan.FromHours(8)
                };
            }).ToArray();
        }

        public ResGetPlayerItems HandlerGetAll(
            IdSession session, ReqGetPlayerItems request, long playerId)
        {
            if (!IsLoggedIn(playerId))
                return ErrorInventory(
                    Respones.AccountIsNotLogin, "Player is not logged in.");
            if (request == null)
                return ErrorInventory(
                    Respones.InvalidParams, "Invalid player items request.");

            return MapInventoryResponse(GM_ItemMgr.Instance.GetInventoryUpdate(playerId, request.inventoryVersion));
        }

        public ResUseItem HandlerUse(
            IdSession session, ReqUseItem request, long playerId)
        {
            if (!CanUseSession(session, playerId))
                return ErrorUse(
                    Respones.AccountIsNotLogin,
                    "Invalid item use request or session.", request?.operationId);
            if (request == null || request.itemId <= 0 ||
                !OperationIdValidator.IsValid(request.operationId))
            {
                return ErrorUse(
                    Respones.InvalidParams,
                    "Invalid item use request or session.", request?.operationId);
            }

            if (!useLimiter.TryAcquire(session, playerId))
                return ErrorUse(Respones.RequestRateLimited, BusinessRequestRateLimiter.ErrorMessage, request.operationId);
            ItemUseResult result = GM_ItemMgr.Instance.UseItem(
                playerId, request.itemId, request.operationId);
            return MapUseResponse(playerId, result, request);
        }

        public ResSetBaseSkin HandlerSetBaseSkin(IdSession session, ReqSetBaseSkin request, long playerId)
        {
            if (!CanUseSession(session, playerId))
                return new ResSetBaseSkin { status = (int)Respones.AccountIsNotLogin, errorMessage = "游戏会话尚未认证。" };
            if (request == null || request.skinId < 1)
                return new ResSetBaseSkin { status = (int)Respones.InvalidParams, errorMessage = "基地皮肤参数无效。" };

            if (!skinLimiter.TryAcquire(session, playerId))
                return new() { status = (int)Respones.RequestRateLimited, errorMessage = BusinessRequestRateLimiter.ErrorMessage };
            var skins = GM_ConfigMgr.Instance.GetAll<Item>()
                .Where(item => item.type == 5 && int.TryParse(item.SkinID, out int skinId) && skinId > 1)
                .ToArray();
            int targetItemId = 0;
            if (request.skinId != 1)
            {
                var matches = skins.Where(item => int.Parse(item.SkinID) == request.skinId).ToArray();
                if (matches.Length != 1)
                    return new ResSetBaseSkin { status = (int)Respones.InvalidParams, errorMessage = "基地皮肤配置无效。" };
                targetItemId = matches[0].id;
            }

            BaseSkinChangeStatus status = GM_ItemMgr.Instance.SetBaseSkin(
                playerId, targetItemId, skins.Select(item => item.id).ToArray());
            if (status == BaseSkinChangeStatus.NotOwned)
                return new ResSetBaseSkin { status = (int)Respones.EquipmentItemNotOwned, errorMessage = "尚未拥有该基地皮肤。" };
            if (status != BaseSkinChangeStatus.Success)
                return new ResSetBaseSkin { status = (int)Respones.SystemErr, errorMessage = "切换结果待确认，请刷新背包。" };

            var inventory = MapInventoryResponse(GM_ItemMgr.Instance.GetInventoryUpdate(playerId, request.inventoryVersion));
            return new ResSetBaseSkin { status = inventory.status, errorMessage = inventory.errorMessage, inventory = inventory };
        }

        internal static ResGetPlayerItems OptionalUpdate(long playerId, long version) =>
            version > 0 ? MapInventoryResponse(GM_ItemMgr.Instance.GetInventoryUpdate(playerId, version)) : null;

        internal static ResGetPlayerItems MapInventoryResponse(ItemInventoryResult result)
        {
            if (result.Status != ItemInventoryStatus.Success)
                return ErrorInventory(
                    Respones.SystemErr, "Failed to query player items.");

            return new ResGetPlayerItems
            {
                status = (int)Respones.OK,
                baseVersion = result.BaseVersion, version = result.Version,
                serverTime = result.ServerTime, nextResetTime = result.NextResetTime,
                items = result.Items.Select(item => new PlayerItemMessage
                {
                    itemId = item.ItemId,
                    nextRecoveryTime = item.NextRecoveryTime > 0 ? item.NextRecoveryTime : null,
                    quantity = item.Quantity,
                    isOnUse = item.IsOnUse,
                    instanceUid = item.InstanceUid,
                    affixId = item.AffixId
                }).ToList()
            };
        }

        private static ResUseItem MapUseResponse(long playerId, ItemUseResult result, ReqUseItem request)
        {
            ItemUseResultMessage message = MapUseResult(result);
            return new ResUseItem
            {
                result = message,
                inventory = message.status == (int)Respones.OK
                    ? MapInventoryResponse(GM_ItemMgr.Instance.GetInventoryUpdate(playerId, request.inventoryVersion))
                    : null
            };
        }

        private static ItemUseResultMessage MapUseResult(ItemUseResult result)
        {
            Respones response = result.Status switch
            {
                ItemUseStatus.Success => Respones.OK,
                ItemUseStatus.NotAllowed => Respones.ItemUseNotAllowed,
                ItemUseStatus.NotEnough => Respones.ItemUseNotEnough,
                ItemUseStatus.ConfigError => Respones.ItemUseConfigError,
                ItemUseStatus.Conflict => Respones.EconomicOperationConflict,
                _ => Respones.ItemUseFailed
            };
            string error = result.Status switch
            {
                ItemUseStatus.NotAllowed => "该物品暂不支持使用。",
                ItemUseStatus.NotEnough => "物品数量不足。",
                ItemUseStatus.ConfigError => "道具奖励配置未就绪，请联系管理员。",
                ItemUseStatus.Conflict => "操作标识与之前的请求不一致。",
                ItemUseStatus.Success => null,
                _ => "使用未完成，请核对结果。"
            };
            return new ItemUseResultMessage
            {
                status = (int)response,
                operationId = result.OperationId,
                itemId = result.ItemId,
                errorMessage = error,
                rewards = result.Rewards.Select(item => new ItemRewardMessage
                {
                    itemId = item.ItemId,
                    quantity = item.Quantity
                }).ToList()
            };
        }

        private static ResGetPlayerItems ErrorInventory(
            Respones response, string message) => new()
        {
            status = (int)response,
            errorMessage = message
        };

        private static ResUseItem ErrorUse(
            Respones response, string message, string operationId) => new()
        {
            result = new ItemUseResultMessage
            {
                status = (int)response,
                errorMessage = message,
                operationId = operationId
            }
        };

        internal static ItemUseConfiguration BuildUseConfiguration(
            IReadOnlyCollection<Item> itemRows,
            IReadOnlyCollection<Dropgroup> groupRows,
            IReadOnlyCollection<Dropbase> baseRows)
        {
            Dictionary<int, Item> items = itemRows.ToDictionary(item => item.id);
            Dropbase[] bases = baseRows.OrderBy(row => row.id).ToArray();
            Dropgroup[] groups = groupRows.OrderBy(row => row.id).ToArray();
            if (bases.Select(row => row.id).Distinct().Count() != bases.Length ||
                groups.Select(row => row.id).Distinct().Count() != groups.Length)
            {
                throw new ItemRewardConfigurationException("Duplicate drop row ID.");
            }

            Dictionary<int, IReadOnlyList<ItemDropBase>> parsedBases = bases
                .GroupBy(row => row.Drop_Group_ID)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<ItemDropBase>)group
                        .Select(row => ParseDropBase(row, items))
                        .ToArray());
            Dictionary<int, IReadOnlyList<ItemDropGroup>> drops = groups
                .GroupBy(row => row.Drop_ID)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<ItemDropGroup>)group.Select(row =>
                    {
                        if (row.Probability < 0 || row.Probability > 10000 ||
                            !parsedBases.TryGetValue(
                                row.Drop_Group_ID,
                                out IReadOnlyList<ItemDropBase> entries))
                        {
                            throw new ItemRewardConfigurationException(
                                $"Invalid drop group row {row.id}.");
                        }
                        return new ItemDropGroup
                        {
                            Probability = row.Probability,
                            Bases = entries
                        };
                    }).ToArray());

            Item[] usableItems = items.Values
                .Where(item => item.type == 4 ||
                    item.ISBox == "1" && item.isusable == 1)
                .ToArray();
            var visited = new HashSet<int>();
            foreach (Item item in usableItems)
            {
                ValidateAutomaticRewards(
                    item, items, drops, new HashSet<int>(), visited);
            }

            return new ItemUseConfiguration
            {
                AllDrops = drops,
                Drops = usableItems.ToDictionary(
                    item => item.id,
                    item => drops[int.Parse(item.drop_group_id)])
            };
        }

        private static ItemDropBase ParseDropBase(
            Dropbase row, IReadOnlyDictionary<int, Item> items)
        {
            if (row.Type != 0 && row.Type != 1 ||
                string.IsNullOrWhiteSpace(row.ItemID))
            {
                throw new ItemRewardConfigurationException(
                    $"Invalid drop base row {row.id}.");
            }

            ItemDropEntry[] entries = row.ItemID.Split('|').Select(token =>
            {
                string[] parts = token.Split(',');
                if (parts.Length < 2 || !int.TryParse(parts[0], out int id) ||
                    !items.ContainsKey(id))
                {
                    throw new ItemRewardConfigurationException(
                        $"Unknown reward in row {row.id}.");
                }

                int min;
                int max;
                int probability = 100;
                if (row.Type == 0)
                {
                    if (parts.Length is < 2 or > 3 || !int.TryParse(parts[1], out min) ||
                        (parts.Length == 3 && !int.TryParse(parts[2], out probability)) ||
                        probability < 0 || probability > 10000)
                    {
                        throw new ItemRewardConfigurationException(
                            $"Invalid probability reward in row {row.id}.");
                    }
                    max = min;
                }
                else
                {
                    string[] range = parts[1].Split('-');
                    if (range.Length != 2 ||
                        !int.TryParse(range[0], out min) ||
                        !int.TryParse(range[1], out max))
                    {
                        throw new ItemRewardConfigurationException(
                            $"Invalid reward range in row {row.id}.");
                    }
                }

                if (min < 0 || max < min ||
                    (long)max - min + 1 > int.MaxValue)
                {
                    throw new ItemRewardConfigurationException(
                        $"Invalid reward quantity in row {row.id}.");
                }
                return new ItemDropEntry
                {
                    ItemId = id,
                    Min = min,
                    Max = max,
                    Probability = probability
                };
            }).ToArray();
            return new ItemDropBase { Mode = row.Type, Entries = entries };
        }

        private static void ValidateAutomaticRewards(
            Item item,
            IReadOnlyDictionary<int, Item> items,
            IReadOnlyDictionary<int, IReadOnlyList<ItemDropGroup>> drops,
            HashSet<int> path,
            HashSet<int> visited)
        {
            if (visited.Contains(item.id)) return;
            if (!path.Add(item.id))
                throw new ItemRewardConfigurationException(
                    "Automatic item reward cycle.");
            if (!int.TryParse(item.drop_group_id, out int dropId) ||
                !drops.TryGetValue(
                    dropId, out IReadOnlyList<ItemDropGroup> groups))
            {
                throw new ItemRewardConfigurationException(
                    $"Missing drop configuration for item {item.id}.");
            }

            foreach (ItemDropEntry reward in groups
                .SelectMany(group => group.Bases)
                .SelectMany(dropBase => dropBase.Entries))
            {
                if (items[reward.ItemId].type == 4)
                {
                    ValidateAutomaticRewards(
                        items[reward.ItemId], items, drops, path, visited);
                }
            }
            path.Remove(item.id);
            visited.Add(item.id);
        }

        private static bool IsLoggedIn(long playerId) =>
            playerId > 0 &&
            GM_AccountEntityMgr.Instance.GetPlayerById(playerId) != null;

        private static bool CanUseSession(IdSession session, long playerId) =>
            IsLoggedIn(playerId) &&
            session != null &&
            session.playerId == playerId &&
            ReferenceEquals(
                GM_EntityMgr.Instance.Get(playerId)?.uPlayer.s, session);
    }
}
