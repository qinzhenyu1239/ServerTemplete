using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Game.Core.EntityMgr;

namespace Game.Core.GM_Auth;

public sealed partial class GM_AuthSessionMgr
{
    private string cancellationDirectory;

    internal async Task<AccountChangeStatus> ChangeAccountAsync(string token, AccountChange change,
        string password, string newPassword)
    {
        var validation = ValidateAccessToken(token);
        if (!validation.IsSuccess) return AccountChangeStatus.InvalidSession;
        long accountId = validation.AccountId;
        LogoutNotification notification;
        var accountLock = RetainLoginSessionLock(accountId);
        try
        {
            lock (accountLock.Sync)
            {
                if (!currentSessions.TryGetValue(accountId, out var login) ||
                    login.SessionId != validation.SessionId || login.RefreshHash == null ||
                    login.ExpiresAtUnixSeconds <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                    return AccountChangeStatus.InvalidSession;

                string pending = change == AccountChange.Cancel ? PrepareCancellation(accountId) : null;
                var status = GM_AccountEntityMgr.Instance.ChangeAccount(accountId, login.RefreshHash,
                    change, password, newPassword);
                if (status != AccountChangeStatus.Success)
                {
                    if (status is AccountChangeStatus.InvalidSession or AccountChangeStatus.Cancelled or AccountChangeStatus.Frozen)
                        accessSessions.TryRemove(login.AccessHash, out _);
                    if (pending != null) ClearCancellationFile(pending);
                    return status;
                }

                // The database already cleared the refresh hash. A second conditional logout
                // would find no matching credential, so retire the session directly.
                var marker = RetireSessionLocked(login);
                accessSessions.TryRemove(login.AccessHash, out _);
                notification = QueueAccountInvalidation(marker, pending, login.GameServerIds);
            }
        }
        catch (Exception ex)
        {
            logger.Error(ex, "Account update failed for account {0}", accountId);
            return AccountChangeStatus.Failed;
        }
        finally { ReleaseLoginSessionLock(accountId, accountLock); }

        // A delivery failure after commit must never prompt a second password change or cancellation.
        await notification.Gate.WaitAsync();
        try { await NotifyPendingAsync(notification, CancellationToken.None); }
        catch (Exception ex) { logger.Warn(ex, "Session invalidation queued for account {0}", accountId); }
        finally { notification.Gate.Release(); }
        return AccountChangeStatus.Success;
    }

    private LogoutNotification QueueAccountInvalidation(LoginSession marker, string file, HashSet<int> issued = null)
    {
        // A previous device may still be connected to another zone after a login restart.
        var targets = new HashSet<int>(gameSessionNotificationUrls.Keys);
        if (issued != null) targets.UnionWith(issued);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var record = new LogoutNotification
        {
            Marker = marker, CancellationFile = file, Pending = targets, NextAttempt = now,
            TokenExpiresAt = now + (long)ticketLifetime.TotalSeconds,
            Deadline = file != null ? long.MaxValue : now + (long)(accessLifetime + ticketLifetime).TotalSeconds
        };
        logoutRecords["account:" + marker.SessionId] = record;
        return record;
    }

    // An empty file names the account, never a credential. Write before committing, then
    // check the authoritative cancellation timestamp when replaying after a crash.
    internal void RecoverAccountCancellations(string directory = null)
    {
        cancellationDirectory = directory ?? Path.Combine(AppContext.BaseDirectory, "Data", "PendingAccountCancellations");
        if (!Directory.Exists(cancellationDirectory)) return;
        foreach (string path in Directory.EnumerateFiles(cancellationDirectory, "*.pending"))
        {
            if (!long.TryParse(Path.GetFileNameWithoutExtension(path), NumberStyles.None,
                    CultureInfo.InvariantCulture, out long id) || id <= 0) continue;
            var account = GM_AccountEntityMgr.Instance.GetAccountById(id);
            if (account?.cancelled_at == null)
            {
                ClearCancellationFile(path);
                continue;
            }
            QueueAccountInvalidation(new LoginSession
            {
                AccountId = id, SessionId = CreateRandomToken(), SessionVersion = long.MaxValue
            }, path);
        }
    }

    private string PrepareCancellation(long id)
    {
        if (cancellationDirectory == null) return null;
        Directory.CreateDirectory(cancellationDirectory);
        string path = Path.Combine(cancellationDirectory, id.ToString(CultureInfo.InvariantCulture) + ".pending");
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        file.Flush(true);
        return path;
    }

    private void ClearCancellationFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Warn(ex, "An acknowledged account cancellation will be retried on restart.");
        }
    }
}
