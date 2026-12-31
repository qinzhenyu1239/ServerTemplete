using System;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.GM_Auth;
using Game.Datas.DBEntities;

namespace Game.Core.EntityMgr
{
    public sealed partial class GM_AccountEntityMgr
    {
        internal const int CancelledStatus = 2;

        internal AccountChangeStatus ChangeAccount(long accountId, string refreshHash,
            AccountChange change, string password, string newPassword)
        {
            var entity = Get(accountId);
            if (entity == null || string.IsNullOrEmpty(refreshHash)) return AccountChangeStatus.InvalidSession;
            lock (entity.syncRoot)
            {
                var account = entity.uAccount.accountInfo;
                if (account == null || account.is_guest != 0) return AccountChangeStatus.InvalidSession;
                if (account.status == CancelledStatus || account.cancelled_at.HasValue) return AccountChangeStatus.Cancelled;
                if (account.status != 0) return AccountChangeStatus.Frozen;
                if (!VerifyPassword(account, password)) return AccountChangeStatus.WrongPassword;
                bool cancel = change == AccountChange.Cancel;
                string nextHash = cancel ? null : UtilsHelper.Md5(newPassword);
                if (!cancel && nextHash == account.upwd) return AccountChangeStatus.SamePassword;

                // One atomic write. A concurrent login, password reset or freeze invalidates this request.
                const string where = ", refresh_token_hash=NULL, refresh_token_expire_at=NULL " +
                    "WHERE uid=@accountId AND status=0 AND cancelled_at IS NULL AND is_guest=0 " +
                    "AND upwd=@oldHash AND refresh_token_hash=@refreshHash";
                using var db = DBService.Instance.GetAuthInstance();
                var now = DateTime.UtcNow;
                var cancelledAt = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));
                int changed = cancel
                    ? db.Ado.ExecuteCommand("UPDATE account SET status=@status, cancelled_at=@cancelledAt" + where,
                        new { accountId, oldHash = account.upwd, refreshHash, status = CancelledStatus, cancelledAt })
                    : db.Ado.ExecuteCommand("UPDATE account SET upwd=@nextHash" + where,
                        new { accountId, oldHash = account.upwd, refreshHash, nextHash });
                if (changed != 1)
                {
                    entity.uAccount.accountInfo = null;
                    return AccountChangeStatus.InvalidSession;
                }

                if (cancel)
                {
                    account.status = CancelledStatus;
                    account.cancelled_at = cancelledAt;
                }
                else account.upwd = nextHash;
                account.refresh_token_hash = null;
                account.refresh_token_expire_at = null;
                return AccountChangeStatus.Success;
            }
        }

        // The conditional UPDATE is the authority even if another login process has
        // already rotated the credential in a different in-memory account cache.
        internal bool RotateRefreshToken(Account account, string previousHash, string nextHash, DateTime expiresUtc,
            string password)
        {
            long accountId = checked((long)account.uid);
            var entity = GetOrAddEntity(accountId);
            lock (entity.syncRoot)
            {
                // Compare the submitted password, never the cached hash: another Login process
                // may already have committed a password change.
                string passwordHash = previousHash == null ? UtilsHelper.Md5(password) : null;
                using var db = DBService.Instance.GetAuthInstance();
                const string update = "UPDATE account SET refresh_token_hash=@nextHash, refresh_token_expire_at=@expiresUtc " +
                    "WHERE uid=@accountId AND status=0 AND cancelled_at IS NULL AND is_guest=0 AND ";
                int changed = previousHash == null
                    ? db.Ado.ExecuteCommand(update + "upwd=@passwordHash",
                        new { accountId, nextHash, expiresUtc, passwordHash })
                    : db.Ado.ExecuteCommand(update + "refresh_token_hash=@previousHash AND refresh_token_expire_at>UTC_TIMESTAMP()",
                        new { accountId, nextHash, expiresUtc, previousHash });
                if (changed != 1)
                {
                    // If a previously valid credential failed its conditional write, refresh the
                    // affected account only, including a cancellation committed on another instance.
                    if (previousHash == null ? account.upwd == passwordHash : account.refresh_token_hash == previousHash)
                    {
                        var fresh = LoadAccountById(accountId);
                        entity.uAccount.accountInfo = fresh;
                        if (fresh != null)
                        {
                            account.status = fresh.status;
                            account.cancelled_at = fresh.cancelled_at;
                        }
                    }
                    return false;
                }
                if (entity.uAccount.accountInfo is { } cached)
                {
                    if (passwordHash != null) cached.upwd = passwordHash;
                    cached.refresh_token_hash = nextHash;
                    cached.refresh_token_expire_at = expiresUtc;
                }
                return true;
            }
        }

        // Signing a new game ticket must respect revocations made on any Login instance.
        // This check is only for issuing the ticket, never for gameplay packets or heartbeats.
        internal bool CanIssueAccountTicket(long accountId, string refreshHash)
        {
            using var auth = DBService.Instance.GetAuthInstance();
            return auth.Ado.GetInt("SELECT COUNT(*) FROM account WHERE uid=@accountId AND is_guest=0 " +
                "AND status=0 AND cancelled_at IS NULL AND refresh_token_hash=@refreshHash",
                new { accountId, refreshHash }) == 1;
        }

        internal bool RevokeRefreshToken(long accountId, string expectedHash)
        {
            // Logout also works after a restart, when no account or access token is cached.
            using var db = DBService.Instance.GetAuthInstance();
            if (db.Ado.ExecuteCommand(
                    "UPDATE account SET refresh_token_hash=NULL, refresh_token_expire_at=NULL " +
                    "WHERE uid=@accountId AND refresh_token_hash=@expectedHash",
                    new { accountId, expectedHash }) != 1) return false;
            if (accounts.TryGetValue(accountId, out var entity))
            {
                lock (entity.syncRoot)
                {
                    if (entity.uAccount.accountInfo is { } cached && cached.refresh_token_hash == expectedHash)
                    {
                        cached.refresh_token_hash = null;
                        cached.refresh_token_expire_at = null;
                    }
                }
            }
            return true;
        }
    }
}
