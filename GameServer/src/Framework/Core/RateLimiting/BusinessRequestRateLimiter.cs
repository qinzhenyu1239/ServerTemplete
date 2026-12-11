using Framework.Core.Net;
using System;

namespace Framework.Core.RateLimiting
{
    internal sealed class BusinessRequestRateLimiter
    {
        internal const string ErrorMessage = "操作过于频繁，请稍后重试。";

        private readonly TokenBucketRateLimiter<long> playerLimiter;
        private readonly TokenBucketRateLimiter<string> ipLimiter;

        internal BusinessRequestRateLimiter()
        {
            var idleExpiration = TimeSpan.FromMinutes(10);
            playerLimiter = new(30, 6, idleExpiration);
            ipLimiter = new(100, 30, idleExpiration, StringComparer.Ordinal);
        }

        internal bool TryAcquire(IdSession session, long playerId)
        {
            if (!RateLimitSettings.Enabled) return true;
            if (!playerLimiter.TryAcquire(playerId)) return false;
            string ip = RequestRateLimiter.GetIp(session?.client);
            return string.IsNullOrWhiteSpace(ip) || ipLimiter.TryAcquire(ip);
        }
    }
}
