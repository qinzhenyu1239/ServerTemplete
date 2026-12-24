using System;
using System.Configuration;
using System.Threading;
using Framework.Core.Net;
using Framework.Core.RateLimiting;
using NLog;

namespace Game.Core.GM_Auth;

// Called after ticket validation, inside the same binding gate that publishes the connection.
internal sealed class GameAdmission
{
    private readonly int onlineLimit, queueThreshold;
    private readonly TokenBucketRateLimiter<int> rate;
    private long full, busy, throttled;
    private static readonly Logger Log = LogManager.GetCurrentClassLogger();

    internal GameAdmission(int onlineLimit, int perSecond, int burst, int queueThreshold)
    {
        this.onlineLimit = onlineLimit;
        this.queueThreshold = queueThreshold;
        if (perSecond > 0)
            rate = new TokenBucketRateLimiter<int>(burst, perSecond, TimeSpan.FromMinutes(5));
    }

    internal static GameAdmission FromConfig()
    {
        static int Read(string key, int fallback = 0)
        {
            var value = ConfigurationManager.AppSettings[key];
            if (value == null) return fallback;
            if (int.TryParse(value, out int number) && number >= 0) return number;
            throw new ConfigurationErrorsException($"{key} must be a nonnegative integer.");
        }
        int rps = Read("GameLoginRatePerSecond");
        int burst = Read("GameLoginBurst", rps);
        if (rps > 0 && burst == 0)
            throw new ConfigurationErrorsException("GameLoginBurst must be positive when GameLoginRatePerSecond is enabled.");
        return new GameAdmission(Read("GameOnlineLimit"), rps, burst, Read("GameLoginQueueThreshold"));
    }

    internal bool TryEnter(SessionMgr sessions, long accountId, int queued)
    {
        if (!sessions.HasAdmissionSlot(accountId, onlineLimit)) return Reject(ref full, "capacity");
        if (queueThreshold > 0 && queued >= queueThreshold) return Reject(ref busy, "queue");
        if (rate != null && !rate.TryAcquire(0)) return Reject(ref throttled, "rate");
        return true;
    }

    private static bool Reject(ref long counter, string reason)
    {
        long total = Interlocked.Increment(ref counter);
        if (total == 1 || total % 100 == 0)
            Log.Warn($"Game admission rejected reason={reason} total={total}");
        return false;
    }
}
