using Game.Core.GM_Config;
using Framework.Core.Idempotency;
using Framework.Core.Net;
using Framework.Core.RateLimiting;
using Framework.Core.Utils;
using Game.Core.EntityMgr;
using Game.Core.GM_SignIn;
using Game.Datas.Excels;
using Game.Datas.Messages;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Game.Entries.Modules
{
    public sealed class SignInModule
    {
        public static readonly SignInModule Instance = new();
        private readonly BusinessRequestRateLimiter makeUpLimiter = new();
        private readonly BusinessRequestRateLimiter claimMilestoneLimiter = new();
        private SignInModule() { }

        public void Init()
        {
            HashSet<int> itemIds = GM_ConfigMgr.Instance.GetAll<Item>()
                .Select(item => item.id).ToHashSet();
            var daily = new Dictionary<int, Dictionary<int, DailySignInDefinition>>();
            foreach (SignReward row in GM_ConfigMgr.Instance.GetAll<SignReward>())
            {
                int id = ParsePositive(row.ID, "SignReward.ID");
                int template = ParsePositive(row.Month, $"SignReward[{id}].Month");
                int day = ParsePositive(row.SignCount, $"SignReward[{id}].SignCount");
                if (template is < 1 or > 13)
                    throw new InvalidOperationException($"SignReward {id} has invalid month template {template}.");
                Dictionary<int, long> rewards = ParseItems(row.Reward, $"SignReward[{id}].Reward", itemIds);
                Dictionary<int, long> cost = ParseItems(row.MakeUpCost, $"SignReward[{id}].MakeUpCost", itemIds);
                if (cost.Count != 1)
                    throw new InvalidOperationException($"SignReward {id} must have exactly one make-up cost item.");
                var definition = new DailySignInDefinition
                {
                    ConfigId = id,
                    TemplateMonth = template,
                    Day = day,
                    Rewards = rewards,
                    MakeUpCostItemId = cost.Single().Key,
                    MakeUpCostQuantity = cost.Single().Value
                };
                if (!daily.TryGetValue(template, out Dictionary<int, DailySignInDefinition> days))
                    daily[template] = days = new Dictionary<int, DailySignInDefinition>();
                if (!days.TryAdd(day, definition))
                    throw new InvalidOperationException($"Duplicate SignReward template {template}, day {day}.");
            }
            bool usesLegacyTemplates = daily.ContainsKey(13);
            int[] expectedDays = usesLegacyTemplates
                ? new[] { 0, 31, 28, 29, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31 }
                : new[] { 0, 31, 29, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31 };
            for (int template = 1; template < expectedDays.Length; template++)
            {
                if (!daily.TryGetValue(template, out Dictionary<int, DailySignInDefinition> days) ||
                    days.Count != expectedDays[template] ||
                    !days.Keys.OrderBy(day => day).SequenceEqual(Enumerable.Range(1, expectedDays[template])))
                    throw new InvalidOperationException($"SignReward template {template} must contain days 1-{expectedDays[template]}.");
            }

            var milestones = new Dictionary<int, TotalSignInDefinition>();
            foreach (TotalSignIn row in GM_ConfigMgr.Instance.GetAll<TotalSignIn>())
            {
                int id = ParsePositive(row.ID, "TotalSignIn.ID");
                var definition = new TotalSignInDefinition
                {
                    ConfigId = id,
                    TotalDays = ParsePositive(row.TotalDay, $"TotalSignIn[{id}].TotalDay"),
                    PermanentId = ParsePositive(row.PermanentId, $"TotalSignIn[{id}].PermanentId"),
                    Background = row.BgImage?.Trim() ?? string.Empty,
                    Rewards = ParseItems(row.Reward, $"TotalSignIn[{id}].Reward", itemIds)
                };
                if (string.IsNullOrWhiteSpace(definition.Background) || !milestones.TryAdd(id, definition))
                    throw new InvalidOperationException($"TotalSignIn {id} is invalid or duplicated.");
            }
            if (!milestones.Values.Select(value => value.TotalDays).OrderBy(value => value)
                    .SequenceEqual(new[] { 7, 15, 25 }))
                throw new InvalidOperationException("TotalSignIn milestones must be exactly 7, 15 and 25 days.");

            GM_SignInMgr.Instance.Configure(
                daily.ToDictionary(pair => pair.Key,
                    pair => (IReadOnlyDictionary<int, DailySignInDefinition>)pair.Value),
                milestones, usesLegacyTemplates);
        }

        public ResGetSignInState HandlerGetState(
            IdSession session, ReqGetSignInState request, long playerId)
        {
            if (!IsLoggedIn(playerId)) return StateError(Respones.AccountIsNotLogin, "Player is not logged in.");
            SignInSnapshotResult snapshot = GM_SignInMgr.Instance.GetSnapshot(playerId, enter: true);
            return snapshot.Status == SignInStatus.Success
                ? new ResGetSignInState { status = (int)Respones.OK, state = MapState(snapshot) }
                : StateError(MapStatus(snapshot.Status), ErrorText(snapshot.Status));
        }

        public ResMakeUpSignIn HandlerMakeUp(
            IdSession session, ReqMakeUpSignIn request, long playerId)
        {
            if (!IsLoggedIn(playerId))
                return MakeUpError(Respones.AccountIsNotLogin, "Player is not logged in.", request?.operationId);
            if (request == null || !OperationIdValidator.IsValid(request.operationId) ||
                !DateTime.TryParseExact(request.targetDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateTime targetDate))
                return MakeUpError(Respones.InvalidParams, "Invalid make-up request.", request?.operationId);
            if (!makeUpLimiter.TryAcquire(session, playerId))
                return MakeUpError(Respones.RequestRateLimited, BusinessRequestRateLimiter.ErrorMessage, request.operationId);
            SignInOperationResult result = GM_SignInMgr.Instance.MakeUp(new MakeUpSignInCommand
            {
                PlayerId = playerId,
                TargetDate = targetDate,
                OperationId = request.operationId
            });
            SignInSnapshotResult snapshot = GM_SignInMgr.Instance.GetSnapshot(playerId);
            return new ResMakeUpSignIn
            {
                status = (int)MapStatus(result.Status),
                errorMessage = result.Status == SignInStatus.Success ? null : ErrorText(result.Status),
                operationId = result.OperationId,
                missingItemId = result.MissingItemId,
                state = snapshot.Status == SignInStatus.Success ? MapState(snapshot) : null,
                rewards = MapRewards(result.Rewards),
                inventory = result.Status == SignInStatus.Success ? ItemModule.OptionalUpdate(playerId, request.inventoryVersion) : null,
                itemBalances = request.inventoryVersion > 0 ? new() : MapBalances(result.ItemBalances)
            };
        }

        public ResClaimTotalSignIn HandlerClaimMilestone(
            IdSession session, ReqClaimTotalSignIn request, long playerId)
        {
            if (!IsLoggedIn(playerId))
                return ClaimError(Respones.AccountIsNotLogin, "Player is not logged in.", request?.operationId);
            if (request == null || request.milestoneId <= 0 || !OperationIdValidator.IsValid(request.operationId))
                return ClaimError(Respones.InvalidParams, "Invalid milestone claim request.", request?.operationId);
            if (!claimMilestoneLimiter.TryAcquire(session, playerId))
                return ClaimError(Respones.RequestRateLimited, BusinessRequestRateLimiter.ErrorMessage, request.operationId);
            SignInOperationResult result = GM_SignInMgr.Instance.ClaimMilestone(new ClaimTotalSignInCommand
            {
                PlayerId = playerId,
                MilestoneId = request.milestoneId,
                OperationId = request.operationId
            });
            SignInSnapshotResult snapshot = GM_SignInMgr.Instance.GetSnapshot(playerId);
            return new ResClaimTotalSignIn
            {
                status = (int)MapStatus(result.Status),
                errorMessage = result.Status == SignInStatus.Success ? null : ErrorText(result.Status),
                operationId = result.OperationId,
                state = snapshot.Status == SignInStatus.Success ? MapState(snapshot) : null,
                rewards = MapRewards(result.Rewards),
                inventory = result.Status == SignInStatus.Success ? ItemModule.OptionalUpdate(playerId, request.inventoryVersion) : null,
                itemBalances = request.inventoryVersion > 0 ? new() : MapBalances(result.ItemBalances)
            };
        }

        private static bool IsLoggedIn(long playerId) =>
            playerId > 0 && GM_AccountEntityMgr.Instance.GetPlayerById(playerId) != null;

        private static int ParsePositive(string value, string field)
        {
            if (!int.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) || parsed <= 0)
                throw new InvalidOperationException($"{field} must be a positive integer.");
            return parsed;
        }

        private static Dictionary<int, long> ParseItems(
            string value, string field, IReadOnlySet<int> itemIds)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new InvalidOperationException($"{field} is empty.");
            var result = new Dictionary<int, long>();
            foreach (string entry in value.Split('|'))
            {
                string[] parts = entry.Split(',');
                if (parts.Length != 2 ||
                    !int.TryParse(parts[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int itemId) ||
                    !long.TryParse(parts[1].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long quantity) ||
                    itemId <= 0 || quantity <= 0 || !itemIds.Contains(itemId) || !result.TryAdd(itemId, quantity))
                    throw new InvalidOperationException($"{field} contains invalid item data.");
            }
            return result;
        }

        private static SignInStateMessage MapState(SignInSnapshotResult snapshot) => new()
        {
            businessDate = snapshot.BusinessDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            year = snapshot.BusinessDate.Year,
            month = snapshot.BusinessDate.Month,
            signedDays = snapshot.SignedDays.ToList(),
            lifetimeTotalDays = snapshot.LifetimeTotalDays,
            milestones = snapshot.Milestones.Select(milestone => new SignInMilestoneMessage
            {
                configId = milestone.ConfigId,
                totalDays = milestone.TotalDays,
                claimStatus = milestone.ClaimStatus,
                unlockedAtUnix = ToUnix(milestone.UnlockedAtUtc),
                claimedAtUnix = ToUnix(milestone.ClaimedAtUtc)
            }).ToList()
        };

        private static List<SignInRewardMessage> MapRewards(IReadOnlyDictionary<int, long> rewards) =>
            rewards.Select(pair => new SignInRewardMessage { itemId = pair.Key, quantity = pair.Value }).ToList();

        private static List<SignInItemBalanceMessage> MapBalances(IReadOnlyDictionary<int, long> balances) =>
            balances.Select(pair => new SignInItemBalanceMessage { itemId = pair.Key, quantity = pair.Value }).ToList();

        private static long ToUnix(DateTime? value) => value.HasValue
            ? new DateTimeOffset(DateTime.SpecifyKind(value.Value, DateTimeKind.Utc)).ToUnixTimeSeconds()
            : 0;

        private static Respones MapStatus(SignInStatus status) => status switch
        {
            SignInStatus.Success => Respones.OK,
            SignInStatus.LevelLocked => Respones.LevelIsNotEnough,
            SignInStatus.Invalid => Respones.InvalidParams,
            SignInStatus.DateNotEligible => Respones.SignInDateNotEligible,
            SignInStatus.AlreadySigned => Respones.SignInAlreadyCompleted,
            SignInStatus.CostNotEnough => Respones.SignInCostNotEnough,
            SignInStatus.MilestoneLocked => Respones.SignInMilestoneLocked,
            SignInStatus.MilestoneClaimed => Respones.SignInMilestoneClaimed,
            SignInStatus.ConfigError => Respones.SignInConfigError,
            SignInStatus.Conflict => Respones.EconomicOperationConflict,
            _ => Respones.SignInOperationFailed
        };

        private static string ErrorText(SignInStatus status) => status switch
        {
            SignInStatus.DateNotEligible => "只能补签本月今天之前的日期。",
            SignInStatus.LevelLocked => $"基地达到{GM_SignInMgr.RequiredBaseLevel}级后开放签到。",
            SignInStatus.AlreadySigned => "该日期已经签到。",
            SignInStatus.CostNotEnough => "补签道具不足。",
            SignInStatus.MilestoneLocked => "累计签到天数尚未达到。",
            SignInStatus.MilestoneClaimed => "累计签到奖励已经领取。",
            SignInStatus.ConfigError => "签到配置错误。",
            SignInStatus.Conflict => "操作编号已用于其他请求。",
            _ => "签到操作失败，请稍后重试。"
        };

        private static ResGetSignInState StateError(Respones status, string error) =>
            new() { status = (int)status, errorMessage = error };
        private static ResMakeUpSignIn MakeUpError(Respones status, string error, string operationId) =>
            new() { status = (int)status, errorMessage = error, operationId = operationId };
        private static ResClaimTotalSignIn ClaimError(Respones status, string error, string operationId) =>
            new() { status = (int)status, errorMessage = error, operationId = operationId };
    }
}
