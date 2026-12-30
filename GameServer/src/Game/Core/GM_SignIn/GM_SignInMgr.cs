using Game.Core.GM_Config;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Item;
using Game.Core.GM_Task;
using Game.Datas.DBEntities;
using Game.Datas.GMEntities;
using SqlSugar;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Game.Core.GM_SignIn
{
    public sealed class GM_SignInMgr
    {
        private const byte MakeUpOperation = 1;
        private const byte ClaimOperation = 2;
        public const int RequiredBaseLevel = 3;
        private static readonly TimeSpan ChinaOffset = TimeSpan.FromHours(8);
        public static readonly GM_SignInMgr Instance = new();
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        private IReadOnlyDictionary<int, IReadOnlyDictionary<int, DailySignInDefinition>> dailyByTemplate
        { get => GM_ConfigMgr.Instance.Current.SignDays; set => GM_ConfigMgr.Instance.Writable.SignDays = value; }
        private IReadOnlyDictionary<int, TotalSignInDefinition> milestones
        { get => GM_ConfigMgr.Instance.Current.SignMilestones; set => GM_ConfigMgr.Instance.Writable.SignMilestones = value; }
        private bool usesLegacyTemplates
        { get => GM_ConfigMgr.Instance.Current.LegacySignTemplates; set => GM_ConfigMgr.Instance.Writable.LegacySignTemplates = value; }

        private GM_SignInMgr() { }

        public void Configure(
            IReadOnlyDictionary<int, IReadOnlyDictionary<int, DailySignInDefinition>> dailyDefinitions,
            IReadOnlyDictionary<int, TotalSignInDefinition> milestoneDefinitions,
            bool useLegacyTemplates = true)
        {
            dailyByTemplate = dailyDefinitions ?? throw new ArgumentNullException(nameof(dailyDefinitions));
            milestones = milestoneDefinitions ?? throw new ArgumentNullException(nameof(milestoneDefinitions));
            usesLegacyTemplates = useLegacyTemplates;
        }

        public void ReloadSignInComponent(GM_PlayerEntity entity)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            long playerId = entity.uPlayer.playerInfo.id;
            var snapshot = ReadSignInSnapshot(db, playerId);
            entity.uSignIn.records = snapshot.Item1;
            entity.uSignIn.milestoneClaims = snapshot.Item2.ToDictionary(row => row.milestone_id);
            entity.uSignIn.isLoaded = true;
        }

        private static Tuple<List<Player_sign_in_record>, List<Player_sign_in_milestone_claim>> ReadSignInSnapshot(
            SqlSugarClient db, long playerId) =>
            DatabaseTimings.BeginSql(db).Ado.SqlQuery<Player_sign_in_record, Player_sign_in_milestone_claim>(
                "SELECT * FROM player_sign_in_record WHERE player_id=@playerId AND record_type=1; " +
                "SELECT * FROM player_sign_in_milestone_claim WHERE player_id=@playerId", new { playerId });

        public SignInSnapshotResult GetSnapshot(long playerId, bool enter = false)
        {
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter())
            {
                // A player who logged in below the threshold can unlock during this session.
                var entity = GM_EntityMgr.Instance.Get(playerId);
                if (enter && entity != null && entity.uSignIn.pendingLevelUnlock &&
                    entity.uPlayer.playerInfo?.baseLevel >= RequiredBaseLevel)
                {
                    var result = AutoSignInLocked(playerId, false);
                    if (result.Status != SignInStatus.Success)
                        return new SignInSnapshotResult { Status = result.Status };
                    entity.uSignIn.pendingLevelUnlock = false;
                }
                return GetSnapshotLocked(playerId);
            }
        }

        private SignInSnapshotResult GetSnapshotLocked(long playerId)
        {
            try
            {
                DateTime businessDate = ToBusinessDate(DateTime.UtcNow);
                IReadOnlyList<Player_sign_in_record> records;
                IReadOnlyDictionary<int, Player_sign_in_milestone_claim> claims;
                GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
                if (entity != null)
                {
                    if ((entity.uPlayer.playerInfo?.baseLevel ?? 0) < RequiredBaseLevel)
                        return new SignInSnapshotResult { Status = SignInStatus.LevelLocked };
                    SignInComponent.EnsureLoaded(entity);
                    records = entity.uSignIn.records;
                    claims = entity.uSignIn.milestoneClaims;
                }
                else
                {
                    using var dbLease = DBService.Instance.RentGame();
                    var db = dbLease.Client;
                    if (db.Ado.SqlQuery<int>("SELECT baseLevel FROM player WHERE id=@playerId",
                        new { playerId }).Single() < RequiredBaseLevel)
                        return new SignInSnapshotResult { Status = SignInStatus.LevelLocked };
                    var snapshot = ReadSignInSnapshot(db, playerId);
                    records = snapshot.Item1;
                    claims = snapshot.Item2.ToDictionary(row => row.milestone_id);
                }
                return BuildSnapshot(businessDate, records, claims);
            }
            catch (Exception error)
            {
                InvalidateComponent(playerId);
                logger.Error(error, $"Failed to query sign-in state for player {playerId}.");
                return new SignInSnapshotResult { Status = SignInStatus.Failed };
            }
        }

        public AutoSignInResult AutoSignIn(long playerId) => AutoSignIn(playerId, false);

        internal AutoSignInResult AutoSignIn(long playerId, bool newlyCreated)
        {
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(playerId);
            using (lease.Enter())
            {
                var entity = GM_EntityMgr.Instance.Get(playerId);
                var result = entity?.uPlayer.playerInfo?.baseLevel < RequiredBaseLevel
                    ? new AutoSignInResult { Status = SignInStatus.LevelLocked }
                    : AutoSignInLocked(playerId, newlyCreated);
                if (entity != null) entity.uSignIn.pendingLevelUnlock = result.Status == SignInStatus.LevelLocked;
                return result;
            }
        }

        private AutoSignInResult AutoSignInLocked(long playerId, bool newlyCreated)
        {
            using var dbLease = DBService.Instance.RentGame();
            var db = dbLease.Client;
            bool transaction = false;
            Dictionary<int, long> committedQuantities = null;
            try
            {
                // An existing committed daily record needs no write lock. On a miss the
                // transaction below rechecks the date and record under the player lock.
                if (!newlyCreated)
                {
                    var signed = db.Ado.SqlQuery<DateTime>(
                        "SELECT r.sign_date FROM player_sign_in_record r JOIN player p ON p.id=r.player_id " +
                        "WHERE r.player_id=@playerId AND r.record_type=1 AND p.baseLevel>=@level " +
                        "AND r.sign_date=DATE(TIMESTAMPADD(MINUTE,@offsetMinutes,UTC_TIMESTAMP(6))) LIMIT 1",
                        new { playerId, level = RequiredBaseLevel, offsetMinutes = (int)ChinaOffset.TotalMinutes });
                    if (signed.Count != 0)
                    {
                        GetDailyDefinition(signed[0]);
                        return new AutoSignInResult
                        {
                            Status = SignInStatus.Success, BusinessDate = signed[0].Date, Created = false
                        };
                    }
                }
                db.Ado.BeginTran();
                transaction = true;
                if (!LockEligiblePlayer(db, playerId))
                {
                    db.Ado.RollbackTran();
                    return new AutoSignInResult { Status = SignInStatus.LevelLocked };
                }
                DateTime utcNow = ReadUtcNow(db);
                DateTime businessDate = ToBusinessDate(utcNow);
                DailySignInDefinition definition = GetDailyDefinition(businessDate);
                // Verify the absence of history under the player row lock, even for a racing login.
                bool firstDay = newlyCreated && db.Ado.SqlQuery<int>(
                    "SELECT 1 FROM player_sign_in_record WHERE player_id=@playerId AND record_type=1 LIMIT 1",
                    new { playerId }).Count == 0;
                Player_sign_in_record existing = firstDay ? null : ReadDailyRecord(db, playerId, businessDate);
                if (existing != null)
                {
                    db.Ado.CommitTran();
                    transaction = false;
                    return new AutoSignInResult
                    {
                        Status = SignInStatus.Success,
                        Created = false,
                        BusinessDate = businessDate
                    };
                }

                ItemGrantResult grant = GM_ItemMgr.Instance.GrantRewardsLocked(
                    db, playerId, definition.Rewards);
                InsertSignRecord(db, playerId, businessDate, false, utcNow, grant);
                long lifetimeDays = firstDay ? 1 : CountLifetimeDays(db, playerId);
                UnlockMilestones(db, playerId, lifetimeDays, utcNow);
                db.Ado.CommitTran();
                transaction = false;
                committedQuantities = new Dictionary<int, long>(grant.Quantities);
                SyncCommitted(playerId, committedQuantities, grant);
                return new AutoSignInResult
                {
                    Status = SignInStatus.Success,
                    Created = true,
                    BusinessDate = businessDate,
                    Rewards = new Dictionary<int, long>(grant.Rewards)
                };
            }
            catch (Exception error)
            {
                if (transaction) TryRollback(db);
                InvalidateComponent(playerId);
                logger.Error(error, $"Automatic sign-in failed for player {playerId}.");
                return new AutoSignInResult
                {
                    Status = error is ItemRewardConfigurationException || error is OverflowException
                        ? SignInStatus.ConfigError
                        : SignInStatus.Failed
                };
            }
        }

        public SignInOperationResult MakeUp(MakeUpSignInCommand command)
        {
            if (command == null || command.PlayerId <= 0)
                return OperationFailure(SignInStatus.Invalid, command?.OperationId);
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(command.PlayerId);
            using (lease.Enter()) return MakeUpLocked(command);
        }

        private SignInOperationResult MakeUpLocked(MakeUpSignInCommand command)
        {
            for (int attempt = 0; ; attempt++)
            {
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                bool transaction = false;
                try
                {
                    db.Ado.BeginTran();
                    transaction = true;
                    if (!LockEligiblePlayer(db, command.PlayerId))
                    {
                        db.Ado.RollbackTran();
                        return OperationFailure(SignInStatus.LevelLocked, command.OperationId);
                    }
                    string target = command.TargetDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    string hash = OperationRequestHasher.Compute(MakeUpOperation, target);
                    SignInOperationResult previous = TryBeginOperation(
                        db, command.PlayerId, command.OperationId, MakeUpOperation, target, hash);
                    if (previous != null)
                    {
                        db.Ado.CommitTran();
                        transaction = false;
                        InvalidateComponent(command.PlayerId);
                        return previous;
                    }

                    DateTime utcNow = ReadUtcNow(db);
                    DateTime today = ToBusinessDate(utcNow);
                    DateTime targetDate = command.TargetDate.Date;
                    GM_TaskMgr.PendingProgress spending = default;
                    if (targetDate >= today || targetDate.Year != today.Year || targetDate.Month != today.Month)
                        return CompleteFailure(SignInStatus.DateNotEligible);
                    DailySignInDefinition definition = GetDailyDefinition(targetDate);
                    if (ReadDailyRecord(db, command.PlayerId, targetDate) != null)
                        return CompleteFailure(SignInStatus.AlreadySigned);

                    long costBalance = GM_ItemMgr.Instance.DeductItemLocked(db, command.PlayerId,
                        definition.MakeUpCostItemId, definition.MakeUpCostQuantity, ref spending, utcNow);
                    if (costBalance < 0)
                        return CompleteFailure(SignInStatus.CostNotEnough, definition.MakeUpCostItemId);
                    ItemGrantResult grant = GM_ItemMgr.Instance.GrantRewardsLocked(
                        db, command.PlayerId, definition.Rewards);
                    InsertSignRecord(db, command.PlayerId, targetDate, true, utcNow, grant);
                    long lifetimeDays = CountLifetimeDays(db, command.PlayerId);
                    UnlockMilestones(db, command.PlayerId, lifetimeDays, utcNow);
                    var balances = new Dictionary<int, long>(grant.Quantities);
                    if (!balances.ContainsKey(definition.MakeUpCostItemId))
                        balances[definition.MakeUpCostItemId] = costBalance;
                    var result = new SignInOperationResult
                    {
                        Status = SignInStatus.Success,
                        OperationId = command.OperationId,
                        Rewards = new Dictionary<int, long>(grant.Rewards),
                        GemInstances = grant.GemInstances,
                        ItemBalances = balances
                    };
                    CompleteOperation(db, command.PlayerId, command.OperationId, result, utcNow,
                        new ItemChangeSnapshot(definition.MakeUpCostItemId,
                            checked(costBalance + definition.MakeUpCostQuantity), costBalance));
                    db.Ado.CommitTran();
                    transaction = false;
                    spending.Publish(notifyClient: true);
                    SyncCommitted(command.PlayerId, balances, grant);
                    return result;

                    SignInOperationResult CompleteFailure(SignInStatus status, int missingItemId = 0)
                    {
                        var result = OperationFailure(status, command.OperationId, missingItemId);
                        CompleteOperation(db, command.PlayerId, command.OperationId, result, utcNow);
                        db.Ado.CommitTran();
                        transaction = false;
                        spending.Publish(notifyClient: true);
                        return result;
                    }
                }
                catch (IdempotentOperationConflictException)
                {
                    if (transaction) TryRollback(db);
                    return OperationFailure(SignInStatus.Conflict, command.OperationId);
                }
                catch (Exception error)
                {
                    if (DeadlockRetry.TryRollback(db, error, attempt)) continue;
                    if (transaction) TryRollback(db);
                    InvalidateComponent(command.PlayerId);
                    logger.Error(error, $"Make-up sign-in failed for player {command.PlayerId}.");
                    return OperationFailure(
                        error is ItemRewardConfigurationException || error is OverflowException
                            ? SignInStatus.ConfigError
                            : SignInStatus.Failed,
                        command.OperationId);
                }
            }
        }

        public SignInOperationResult ClaimMilestone(ClaimTotalSignInCommand command)
        {
            if (command == null || command.PlayerId <= 0 ||
                !milestones.TryGetValue(command.MilestoneId, out TotalSignInDefinition definition))
                return OperationFailure(SignInStatus.Invalid, command?.OperationId);
            using PlayerOperationLock.Lease lease = PlayerOperationLock.Acquire(command.PlayerId);
            using (lease.Enter()) return ClaimMilestoneLocked(command, definition);
        }

        private SignInOperationResult ClaimMilestoneLocked(
            ClaimTotalSignInCommand command, TotalSignInDefinition definition)
        {
            for (int attempt = 0; ; attempt++)
            {
                using var dbLease = DBService.Instance.RentGame();
                var db = dbLease.Client;
                bool transaction = false;
                try
                {
                    db.Ado.BeginTran();
                    transaction = true;
                    if (!LockEligiblePlayer(db, command.PlayerId))
                    {
                        db.Ado.RollbackTran();
                        return OperationFailure(SignInStatus.LevelLocked, command.OperationId);
                    }
                    string target = command.MilestoneId.ToString(CultureInfo.InvariantCulture);
                    string hash = OperationRequestHasher.Compute(ClaimOperation, target);
                    SignInOperationResult previous = TryBeginOperation(
                        db, command.PlayerId, command.OperationId, ClaimOperation, target, hash);
                    if (previous != null)
                    {
                        db.Ado.CommitTran();
                        transaction = false;
                        InvalidateComponent(command.PlayerId);
                        return previous;
                    }

                    DateTime utcNow = ReadUtcNow(db);
                    long lifetimeDays = CountLifetimeDays(db, command.PlayerId);
                    if (lifetimeDays < definition.TotalDays)
                        return CompleteFailure(SignInStatus.MilestoneLocked);
                    UnlockMilestones(db, command.PlayerId, lifetimeDays, utcNow);
                    Player_sign_in_milestone_claim claim = db.Ado.SqlQuery<Player_sign_in_milestone_claim>(
                        "SELECT * FROM player_sign_in_milestone_claim WHERE player_id=@playerId AND milestone_id=@milestoneId",
                        new { playerId = command.PlayerId, milestoneId = definition.ConfigId }).SingleOrDefault();
                    if (claim == null) throw new InvalidOperationException("Milestone claim was not created.");
                    if (claim.claim_status == 1)
                        return CompleteFailure(SignInStatus.MilestoneClaimed);

                    Dictionary<int, long> rewards = EconomicOperationPersistence.Deserialize<Dictionary<int, long>>(
                        claim.reward_snapshot_json);
                    ItemGrantResult grant = GM_ItemMgr.Instance.GrantRewardsLocked(db, command.PlayerId, rewards);
                    int updated = db.Ado.ExecuteCommand(
                        "UPDATE player_sign_in_milestone_claim SET claim_status=1,claimed_at=@now " +
                        "WHERE player_id=@playerId AND milestone_id=@milestoneId AND claim_status=0",
                        new { now = utcNow, playerId = command.PlayerId, milestoneId = definition.ConfigId });
                    if (updated != 1) throw new InvalidOperationException("Milestone claim state changed concurrently.");
                    var result = new SignInOperationResult
                    {
                        Status = SignInStatus.Success,
                        OperationId = command.OperationId,
                        Rewards = new Dictionary<int, long>(grant.Rewards),
                        GemInstances = grant.GemInstances,
                        ItemBalances = new Dictionary<int, long>(grant.Quantities)
                    };
                    CompleteOperation(db, command.PlayerId, command.OperationId, result, utcNow);
                    db.Ado.CommitTran();
                    transaction = false;
                    SyncCommitted(command.PlayerId, result.ItemBalances, grant);
                    return result;

                    SignInOperationResult CompleteFailure(SignInStatus status)
                    {
                        var result = OperationFailure(status, command.OperationId);
                        CompleteOperation(db, command.PlayerId, command.OperationId, result, utcNow);
                        db.Ado.CommitTran();
                        transaction = false;
                        return result;
                    }
                }
                catch (IdempotentOperationConflictException)
                {
                    if (transaction) TryRollback(db);
                    return OperationFailure(SignInStatus.Conflict, command.OperationId);
                }
                catch (Exception error)
                {
                    if (DeadlockRetry.TryRollback(db, error, attempt)) continue;
                    if (transaction) TryRollback(db);
                    InvalidateComponent(command.PlayerId);
                    logger.Error(error, $"Milestone claim failed for player {command.PlayerId}.");
                    return OperationFailure(
                        error is ItemRewardConfigurationException || error is OverflowException
                            ? SignInStatus.ConfigError
                            : SignInStatus.Failed,
                        command.OperationId);
                }
            }
        }

        private SignInSnapshotResult BuildSnapshot(
            DateTime businessDate,
            IReadOnlyList<Player_sign_in_record> records,
            IReadOnlyDictionary<int, Player_sign_in_milestone_claim> claims)
        {
            long lifetime = records.LongCount(record =>
                record.record_type == 1 && record.counts_toward_lifetime);
            int[] signedDays = records
                .Where(record => record.record_type == 1 && record.sign_date.HasValue &&
                                 record.sign_date.Value.Year == businessDate.Year &&
                                 record.sign_date.Value.Month == businessDate.Month)
                .Select(record => record.sign_date.Value.Day).Distinct().OrderBy(day => day).ToArray();
            SignInMilestoneSnapshot[] milestoneStates = milestones.Values
                .OrderBy(definition => definition.TotalDays)
                .Select(definition =>
                {
                    claims.TryGetValue(definition.ConfigId, out Player_sign_in_milestone_claim claim);
                    return new SignInMilestoneSnapshot
                    {
                        ConfigId = definition.ConfigId,
                        TotalDays = definition.TotalDays,
                        ClaimStatus = claim != null ? claim.claim_status : lifetime >= definition.TotalDays ? 0 : -1,
                        UnlockedAtUtc = claim?.unlocked_at,
                        ClaimedAtUtc = claim?.claimed_at
                    };
                }).ToArray();
            return new SignInSnapshotResult
            {
                Status = SignInStatus.Success,
                BusinessDate = businessDate,
                SignedDays = signedDays,
                LifetimeTotalDays = lifetime,
                Milestones = milestoneStates
            };
        }

        private DailySignInDefinition GetDailyDefinition(DateTime businessDate)
        {
            int template = usesLegacyTemplates
                ? GetTemplateMonth(businessDate.Year, businessDate.Month)
                : businessDate.Month;
            if (!dailyByTemplate.TryGetValue(template, out IReadOnlyDictionary<int, DailySignInDefinition> days) ||
                !days.TryGetValue(businessDate.Day, out DailySignInDefinition definition))
                throw new InvalidOperationException($"No sign-in reward for template {template}, day {businessDate.Day}.");
            return definition;
        }

        internal static int GetTemplateMonth(int year, int month) => month switch
        {
            1 => 1,
            2 => DateTime.IsLeapYear(year) ? 3 : 2,
            >= 3 and <= 12 => month + 1,
            _ => throw new ArgumentOutOfRangeException(nameof(month))
        };

        internal static DateTime ToBusinessDate(DateTime utc) => utc.Add(ChinaOffset).Date;

        private void UnlockMilestones(SqlSugarClient db, long playerId, long lifetimeDays, DateTime utcNow)
        {
            foreach (TotalSignInDefinition definition in milestones.Values
                         .Where(value => value.TotalDays <= lifetimeDays).OrderBy(value => value.TotalDays))
            {
                db.Ado.ExecuteCommand(
                    "INSERT IGNORE INTO player_sign_in_milestone_claim(" +
                    "player_id,milestone_id,milestone_days,claim_status,reward_snapshot_json,unlocked_at,claimed_at) " +
                    "VALUES(@playerId,@milestoneId,@milestoneDays,0,@rewards,@now,NULL)",
                    new
                    {
                        playerId,
                        milestoneId = definition.ConfigId,
                        milestoneDays = definition.TotalDays,
                        rewards = EconomicOperationPersistence.Serialize(definition.Rewards),
                        now = utcNow
                    });
            }
        }

        private static void InsertSignRecord(
            SqlSugarClient db, long playerId, DateTime signDate, bool isMakeUp, DateTime utcNow, ItemGrantResult grant)
        {
            int inserted = db.Ado.ExecuteCommand(
                "INSERT INTO player_sign_in_record(" +
                "player_id,record_type,sign_date,month_key,is_makeup,counts_toward_lifetime," +
                "monthly_reward_claimed,created_at,reward_snapshot_json) " +
                "VALUES(@playerId,1,@signDate,@monthKey,@isMakeUp,1,1,@now,@snapshot)",
                new
                {
                    playerId,
                    signDate = signDate.Date,
                    monthKey = signDate.ToString("yyyyMM", CultureInfo.InvariantCulture),
                    isMakeUp,
                    snapshot = grant.RewardSnapshot(),
                    now = utcNow
                });
            if (inserted != 1) throw new InvalidOperationException("Failed to insert sign-in record.");
        }

        // The caller locks the player row before reading or inserting their daily record.
        private static Player_sign_in_record ReadDailyRecord(SqlSugarClient db, long playerId, DateTime signDate) =>
            db.Ado.SqlQuery<Player_sign_in_record>(
                "SELECT * FROM player_sign_in_record WHERE player_id=@playerId " +
                "AND record_type=1 AND sign_date=@signDate",
                new { playerId, signDate = signDate.Date }).SingleOrDefault();

        private static long CountLifetimeDays(SqlSugarClient db, long playerId) =>
            db.Ado.SqlQuery<long>(
                "SELECT COUNT(*) FROM player_sign_in_record WHERE player_id=@playerId " +
                "AND record_type=1 AND counts_toward_lifetime=1",
                new { playerId }).Single();

        private static DateTime ReadUtcNow(SqlSugarClient db) =>
            DateTime.SpecifyKind(db.Ado.SqlQuery<DateTime>("SELECT UTC_TIMESTAMP(6)").Single(), DateTimeKind.Utc);

        private static bool LockEligiblePlayer(SqlSugarClient db, long playerId) =>
            db.Ado.SqlQuery<int>("SELECT baseLevel FROM player WHERE id=@playerId FOR UPDATE",
                new { playerId }).Single() >= RequiredBaseLevel;

        private static SignInOperationResult TryBeginOperation(
            SqlSugarClient db, long playerId, string operationId, byte operationType,
            string targetValue, string requestHash)
        {
            Player_sign_in_operation existing = db.Ado.SqlQuery<Player_sign_in_operation>(
                "SELECT * FROM player_sign_in_operation WHERE player_id=@playerId AND operation_id=@operationId",
                new { playerId, operationId }).SingleOrDefault();
            if (existing != null)
            {
                if (!string.Equals(existing.request_hash, requestHash, StringComparison.Ordinal))
                    throw new IdempotentOperationConflictException(operationId);
                return EconomicOperationPersistence.Deserialize<SignInOperationResult>(existing.response_json);
            }
            db.Ado.ExecuteCommand(
                "INSERT INTO player_sign_in_operation(" +
                "id,player_id,operation_id,operation_type,target_value,request_hash,result_status,response_json,created_at,completed_at) " +
                "VALUES(@id,@playerId,@operationId,@operationType,@targetValue,@requestHash,-1,'',UTC_TIMESTAMP(6),NULL)",
                new
                {
                    id = IdGenerator.GetNextId(), playerId, operationId, operationType,
                    targetValue, requestHash
                });
            return null;
        }

        private static void CompleteOperation(
            SqlSugarClient db, long playerId, string operationId,
            SignInOperationResult result, DateTime utcNow, ItemChangeSnapshot change = null)
        {
            int updated = db.Ado.ExecuteCommand(
                "UPDATE player_sign_in_operation SET result_status=@status,response_json=@response," +
                "item_changes_json=@changes,completed_at=@now " +
                "WHERE player_id=@playerId AND operation_id=@operationId",
                new
                {
                    status = (int)result.Status,
                    response = EconomicOperationPersistence.Serialize(result),
                    changes = change == null ? null : EconomicOperationPersistence.Serialize(new[] { change }),
                    now = utcNow,
                    playerId,
                    operationId
                });
            if (updated != 1) throw new InvalidOperationException("Failed to complete sign-in operation.");
        }

        private void SyncCommitted(long playerId, IReadOnlyDictionary<int, long> quantities, ItemGrantResult grant)
        {
            try
            {
                GM_ItemMgr.Instance.SyncCommittedGrant(playerId, grant, quantities);
                GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
                if (entity != null) ReloadSignInComponent(entity);
            }
            catch (Exception error)
            {
                GM_PlayerEntity itemEntity = GM_EntityMgr.Instance.Get(playerId);
                if (itemEntity != null)
                {
                    itemEntity.uItem.quantities = null;
                    itemEntity.uItem.usedItemIds = null;
                }
                InvalidateComponent(playerId);
                logger.Error(error, $"Failed to synchronize committed sign-in state for player {playerId}.");
            }
        }

        private static SignInOperationResult OperationFailure(
            SignInStatus status, string operationId, int missingItemId = 0) =>
            new() { Status = status, OperationId = operationId, MissingItemId = missingItemId };

        private static void TryRollback(SqlSugarClient db)
        {
            try { db.Ado.RollbackTran(); }
            catch { }
        }

        private static void InvalidateComponent(long playerId)
        {
            GM_PlayerEntity entity = GM_EntityMgr.Instance.Get(playerId);
            if (entity != null) SignInComponent.Invalidate(entity);
        }
    }
}
