using System;
using System.Collections.Generic;
using System.Linq;
using Framework.Core.Concurrency;
using Framework.Core.Idempotency;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.GM_BaseProgress;
using Game.Core.GM_Config;
using Game.Core.GM_Item;
using SqlSugar;

namespace Game.Core.GM_Return;

public sealed class GM_ReturnMgr
{
    public static GM_ReturnMgr Instance { get; } = new();
    private static readonly NLog.Logger Log = NLog.LogManager.GetCurrentClassLogger();
    private GM_ReturnMgr() { }

    internal ReturnLoginResult OnLogin(long playerId)
    {
        using var lease = PlayerOperationLock.Acquire(playerId);
        using (lease.Enter())
        {
            try
            {
                return Transact(playerId, (db, row) =>
                {
                    var now = DateTime.UtcNow;
                    var login = EvaluateLogin(row, now, GM_ConfigMgr.Instance.Current.ReturnRewards,
                        static () => IdGenerator.GetNextId());
                    if (row == null)
                    {
                        RequireOne(db.Ado.ExecuteCommand(
                            "INSERT INTO player_return (player_id,version,last_login_at) VALUES (@playerId,0,@now)",
                            new { playerId, now }));
                    }
                    else if (login.StartedNow)
                    {
                        var version = checked(row.Version + 1u);
                        var snapshot = EconomicOperationPersistence.Serialize(new ReturnSnapshot(login.Rewards));
                        RequireOne(db.Ado.ExecuteCommand(
                            "INSERT INTO player_return (player_id,version,last_login_at,return_id,return_at,reward_json) " +
                            "VALUES (@playerId,@version,@now,@returnId,@now,@snapshot)",
                            new { playerId, version, now, returnId = login.ReturnId, snapshot }));
                    }
                    else if (now.Ticks / 10 > row.LastLoginAt.Ticks / 10)
                    {
                        RequireOne(db.Ado.ExecuteCommand(
                            "UPDATE player_return SET last_login_at=@now WHERE player_id=@playerId AND version=@version",
                            new { playerId, version = row.Version, now }));
                    }
                    return login;
                });
            }
            catch (Exception error)
            {
                // A failed transaction leaves the previous baseline intact for the next login.
                Log.Error(error, $"Failed to record return login for player {playerId}.");
                return new(0, false);
            }
        }
    }

    internal static ReturnLoginResult EvaluateLogin(ReturnRow row, DateTime now,
        IReadOnlyList<ReturnItem> configured, Func<long> nextId)
    {
        if (row == null) return new(0, false);
        if (row.ReturnId > 0 && !row.IsClaimed)
            return new(row.ReturnId, false, row.ReadSnapshot().Items);
        if (now - row.LastLoginAt < TimeSpan.FromDays(30))
            return new(row.ReturnId, false);
        if (configured is not { Count: > 0 })
            throw new InvalidOperationException("Return rewards are not configured.");
        return new(nextId(), true, configured);
    }

    internal ReturnClaimResult Claim(long playerId, long returnId, string operationId)
    {
        using var lease = PlayerOperationLock.Acquire(playerId);
        using (lease.Enter())
        {
            try
            {
                var commit = Transact(playerId, (db, row) =>
                {
                    DateTime now = DateTime.UtcNow;
                    var claim = ClaimOnce(row, returnId, operationId,
                        items => GM_ItemMgr.Instance.GrantRewardsLocked(db, playerId, items, now));
                    if (claim.Grant != null)
                    {
                        RequireOne(db.Ado.ExecuteCommand(
                            "UPDATE player_return SET is_claimed=1,claimed_at=@now,reward_json=@snapshot " +
                            "WHERE player_id=@playerId AND version=@version AND return_id=@returnId AND is_claimed=0",
                            new { playerId, version = row.Version, returnId, now, snapshot = claim.SnapshotJson }));
                    }
                    return claim;
                });
                if (commit.Grant != null)
                    GM_ItemMgr.Instance.SyncCommittedGrant(playerId, commit.Grant, commit.Grant.Quantities);
                return commit.Result;
            }
            catch (Exception error)
            {
                GM_ItemMgr.InvalidateCommittedRewards(playerId);
                Log.Error(error, $"Failed to claim return {returnId} for player {playerId}.");
                return new(Respones.SystemErr);
            }
        }
    }

    internal sealed record ClaimCommit(ReturnClaimResult Result, ItemGrantResult Grant = null, string SnapshotJson = null);

    internal static ClaimCommit ClaimOnce(ReturnRow row, long returnId, string operationId,
        Func<IReadOnlyDictionary<int, long>, ItemGrantResult> grantRewards)
    {
        if (row == null || returnId <= 0 || row.ReturnId != returnId)
            return new(new(Respones.ReturnUnavailable));
        var snapshot = row.ReadSnapshot();
        if (snapshot.Receipt is { } previous)
            return previous.OperationId == operationId
                ? new(new(Respones.OK, previous))
                : new(new(Respones.ReturnUnavailable));

        var grant = grantRewards(snapshot.Items.ToDictionary(item => item.ItemId, item => item.Quantity));
        var receipt = new ReturnReceipt(operationId, grant.Rewards, grant.Overflow);
        return new(new(Respones.OK, receipt), grant,
            EconomicOperationPersistence.Serialize(snapshot with { Receipt = receipt }));
    }

    private static void RequireOne(int affected)
    {
        if (affected != 1) throw new InvalidOperationException("Return record was not updated.");
    }

    private static T Transact<T>(long playerId, Func<SqlSugarClient, ReturnRow, T> action)
    {
        for (int attempt = 0; ; attempt++)
        {
            using var lease = DBService.Instance.RentGame();
            var db = lease.Client;
            try
            {
                db.Ado.BeginTran();
                // Serialize the first insert as well as grants across game server processes.
                GM_BaseProgressMgr.Instance.LockBaseLevel(db, playerId);
                // Older versions are history only, even for a replay of a previous claim.
                var row = db.Ado.SqlQuery<ReturnRow>(
                    "SELECT version AS Version,last_login_at AS LastLoginAt,return_id AS ReturnId," +
                    "is_claimed AS IsClaimed,reward_json AS RewardJson FROM player_return " +
                    "WHERE player_id=@playerId ORDER BY version DESC LIMIT 1 FOR UPDATE",
                    new { playerId }).SingleOrDefault();
                var result = action(db, row);
                db.Ado.CommitTran();
                return result;
            }
            catch (Exception error)
            {
                if (DeadlockRetry.TryRollback(db, error, attempt)) continue;
                if (db.Ado.Transaction != null) db.Ado.RollbackTran();
                throw;
            }
        }
    }
}
