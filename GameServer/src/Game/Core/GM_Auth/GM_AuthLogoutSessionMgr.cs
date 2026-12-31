using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Framework.Core.Net;
using Framework.Core.Serializer;
using Game.Core.EntityMgr;
using Game.Datas.Messages;

namespace Game.Core.GM_Auth
{
    public sealed partial class GM_AuthSessionMgr
    {
        private sealed class LogoutNotification
        {
            public string CancellationFile;
            public LoginSession Marker;
            public long TokenExpiresAt;
            public long Deadline;
            public long NextAttempt;
            public int Failures;
            public HashSet<int> Pending;
            public readonly SemaphoreSlim Gate = new(1, 1);
        }
        private readonly ConcurrentDictionary<string, LogoutNotification> logoutRecords = new();
        private CancellationTokenSource logoutRetryCancellation;
        private Task logoutRetryTask;

        public async Task<AuthOperationStatus> LogoutAsync(string accessToken, long accountId = 0, string refreshToken = null)
        {
            bool byRefresh = !string.IsNullOrEmpty(refreshToken);
            if (byRefresh ? accountId <= 0 || refreshToken.Length > 512 :
                string.IsNullOrWhiteSpace(accessToken) || accessToken.Length > 512)
                return AuthOperationStatus.InvalidAccessToken;
            string refreshHash = byRefresh ? HashToken(refreshToken) : null;
            string hash = byRefresh ? $"refresh:{accountId}:{refreshHash}" : HashToken(accessToken);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!logoutRecords.TryGetValue(hash, out LogoutNotification record))
            {
                LoginSession login = null;
                if (!byRefresh)
                {
                    if (!accessSessions.TryGetValue(hash, out login) || login.ExpiresAtUnixSeconds <= now)
                        return AuthOperationStatus.InvalidAccessToken;
                    accountId = login.AccountId;
                }
                LoginSessionCreationLock accountLock = RetainLoginSessionLock(accountId);
                try
                {
                    lock (accountLock.Sync)
                    {
                        if (!logoutRecords.TryGetValue(hash, out record))
                        {
                            now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                            currentSessions.TryGetValue(accountId, out LoginSession current);
                            if (byRefresh)
                            {
                                // Only the exact credential may revoke a persistent login. This also
                                // works when the access token expired or the login server restarted.
                                if (!GM_AccountEntityMgr.Instance.RevokeRefreshToken(accountId, refreshHash))
                                    return AuthOperationStatus.InvalidAccessToken;
                                if (current?.RefreshHash != refreshHash) return AuthOperationStatus.Success;
                                login = current;
                            }
                            else if (login.ExpiresAtUnixSeconds <= now)
                                return AuthOperationStatus.InvalidAccessToken;
                            bool isCurrent = ReferenceEquals(current, login);
                            if (!byRefresh && isCurrent && login.RefreshHash != null)
                                GM_AccountEntityMgr.Instance.RevokeRefreshToken(accountId, login.RefreshHash);
                            // A replaced login must never mint a barrier above the new login.
                            LoginSession marker = current;
                            if (isCurrent)
                            {
                                marker = RetireSessionLocked(login);
                            }
                            accessSessions.TryRemove(login.AccessHash, out _);
                            // Refresh-only logout may arrive long after the short access token expired.
                            long retryUntil = Math.Max(now + (long)ticketLifetime.TotalSeconds, login.ExpiresAtUnixSeconds);
                            record = new LogoutNotification
                            {
                                Marker = marker, TokenExpiresAt = retryUntil,
                                Deadline = retryUntil + (long)ticketLifetime.TotalSeconds,
                                NextAttempt = now,
                                Pending = marker == null ? new HashSet<int>() : new HashSet<int>(login.GameServerIds)
                            };
                            logoutRecords[hash] = record;
                        }
                    }
                }
                catch (Exception error)
                {
                    logger.Error(error, "Failed to revoke login for account {0}", accountId);
                    return AuthOperationStatus.Failed;
                }
                finally { ReleaseLoginSessionLock(accountId, accountLock); }
            }
            if (record.TokenExpiresAt <= now) return AuthOperationStatus.InvalidAccessToken;
            await record.Gate.WaitAsync();
            try
            {
                await NotifyPendingAsync(record, CancellationToken.None);
                return record.Pending.Count == 0 ? AuthOperationStatus.Success : AuthOperationStatus.NotificationPending;
            }
            finally { record.Gate.Release(); }
        }

        private LoginSession RetireSessionLocked(LoginSession login)
        {
            long version = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var marker = new LoginSession
            {
                AccountId = login.AccountId, SessionId = CreateRandomToken(),
                SessionVersion = sessionVersions.AddOrUpdate(login.AccountId, version,
                    (_, previous) => Math.Max(version, previous + 1)),
                ExpiresAtUnixSeconds = login.ExpiresAtUnixSeconds
            };
            // Keep the version barrier; this marker has no access token.
            currentSessions[login.AccountId] = marker;
            return marker;
        }

        private async Task NotifyPendingAsync(LogoutNotification record, CancellationToken cancellation)
        {
            int[] targets = record.Pending.ToArray();
            bool[] results = await Task.WhenAll(targets.Select(id => SendLogoutNotificationAsync(record.Marker, id, cancellation)));
            for (int i = 0; i < targets.Length; i++)
                if (results[i]) record.Pending.Remove(targets[i]);
            if (record.Pending.Count > 0)
            {
                int delay = record.Failures++ switch { 0 => 1, 1 => 2, 2 => 5, _ => 10 };
                record.NextAttempt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + delay;
            }
            else if (record.CancellationFile != null)
                ClearCancellationFile(record.CancellationFile);
        }

        private async Task<bool> SendLogoutNotificationAsync(LoginSession marker, int serverId, CancellationToken cancellation)
        {
            if (!gameSessionNotificationUrls.TryGetValue(serverId, out string url)) return false;
            long timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string nonce = CreateRandomToken();
            var request = new ReqInvalidateAccountSession
            {
                accountId = marker.AccountId, sessionId = marker.SessionId, sessionVersion = marker.SessionVersion,
                timestamp = timestamp, nonce = nonce,
                signature = Convert.ToBase64String(ComputeHmac(InvalidationPurpose +
                    BuildInvalidationUnsignedBody(marker.AccountId, marker.SessionVersion, marker.SessionId, timestamp, nonce)))
            };
            byte[] packet = MessagePusher.PackMessage(request, 0);
            if (packet == null) return false;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                using var content = new StringContent(Convert.ToBase64String(packet), Encoding.UTF8, "text/plain");
                using HttpResponseMessage response = await InternalHttpClient.PostAsync(url, content, timeout.Token);
                return response.IsSuccessStatusCode && await response.Content.ReadAsStringAsync(timeout.Token) == "OK";
            }
            catch (Exception exception)
            {
                logger.Warn(exception, $"Logout notification pending: account[{marker.AccountId}] server[{serverId}]");
                return false;
            }
        }

        private void StartLogoutNotificationRetryLoop()
        {
            StopLogoutRetries();
            logoutRetryCancellation = new CancellationTokenSource();
            logoutRetryTask = RetryLogoutsAsync(logoutRetryCancellation.Token);
        }
        public void StopLogoutRetries() => logoutRetryCancellation?.Cancel();
        public async Task StopLogoutRetriesAsync()
        {
            StopLogoutRetries();
            if (logoutRetryTask != null) await logoutRetryTask;
        }

        private async Task RetryLogoutsAsync(CancellationToken cancellation)
        {
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
                while (await timer.WaitForNextTickAsync(cancellation))
                    await Task.WhenAll(logoutRecords.Select(pair => RetryLogoutAsync(pair.Key, pair.Value, cancellation)));
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        }
        private async Task RetryLogoutAsync(string hash, LogoutNotification record, CancellationToken cancellation)
        {
            if (!await record.Gate.WaitAsync(0, cancellation)) return;
            try
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (now >= record.Deadline)
                {
                    if (record.Pending.Count > 0)
                        logger.Error($"Logout cleanup deadline exceeded: account[{record.Marker.AccountId}] servers[{string.Join(",", record.Pending)}]");
                    logoutRecords.TryRemove(hash, out _);
                }
                else if (record.Pending.Count == 0 && now >= record.TokenExpiresAt)
                    logoutRecords.TryRemove(hash, out _);
                else if (record.Pending.Count > 0 && now >= record.NextAttempt)
                    await NotifyPendingAsync(record, cancellation);
            }
            finally { record.Gate.Release(); }
        }
    }
}
