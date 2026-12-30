using Framework.Core.Net;
using Game.Core.GM_Task;
using System;
using System.Diagnostics;
using System.Threading;

namespace Game.Datas.GMEntities;

// One authenticated connection. Only confirmed packets advance the high-water mark.
internal sealed class OnlineTimeComponent(IdSession session, DateTime startedUtc, long startedAt,
    DateTime? firstUnlockUtc = null)
{
    private long closedAt;
    private long savedSeconds;
    private long version;
    private long nextLoginDayTicks;
    internal IdSession Session { get; } = session;
    internal DateTime StartedUtc { get; } = startedUtc;
    internal long StartedAt { get; } = startedAt;
    internal long SavedSeconds => Interlocked.Read(ref savedSeconds);
    internal long Version => Interlocked.Read(ref version);
    internal bool Closed => Interlocked.Read(ref closedAt) != 0;

    // Retry the exact same interval after an ambiguous COMMIT, even if more packets arrived.
    internal (long Through, ulong Target)? PendingCommit;

    internal void Close() =>
        Interlocked.CompareExchange(ref closedAt, Session.LastValidActivityTimestamp, 0);

    // Preserve sub-second precision for a packet immediately after business midnight.
    internal DateTime ConfirmedUtc
    {
        get
        {
            long end = Interlocked.Read(ref closedAt);
            if (end == 0) end = Session.LastValidActivityTimestamp;
            return end <= StartedAt ? StartedUtc : StartedUtc + Stopwatch.GetElapsedTime(StartedAt, end);
        }
    }

    internal long ConfirmedSeconds => (ConfirmedUtc - StartedUtc).Ticks / TimeSpan.TicksPerSecond;

    internal bool LoginDue(DateTime utc) => utc.Ticks >= Interlocked.Read(ref nextLoginDayTicks);

    internal void MarkLoginDay(DateTime utc) => Interlocked.Exchange(ref nextLoginDayTicks,
        (TaskConfiguration.BusinessDate(utc).AddDays(1) - TaskConfiguration.BusinessOffset).Ticks);

    internal bool Due(long through)
    {
        long saved = SavedSeconds;
        if (through <= saved) return false;
        if (through / 60 != saved / 60) return true;
        // A new daily/weekly period can have a different minute boundary than this login.
        DateTime before = StartedUtc.AddSeconds(saved);
        DateTime after = StartedUtc.AddSeconds(through);
        DateTime midnight = TaskConfiguration.BusinessDate(after) - TaskConfiguration.BusinessOffset;
        if (midnight > StartedUtc && (before < midnight && LoginDue(after) || MinuteChanged(midnight))) return true;
        // All gates expressed as hours since character creation share the same minute phase.
        return firstUnlockUtc is { } unlock && after >= unlock.AddMinutes(1) && MinuteChanged(unlock);

        bool MinuteChanged(DateTime origin) =>
            (before - origin).Ticks / TimeSpan.TicksPerMinute != (after - origin).Ticks / TimeSpan.TicksPerMinute;
    }

    internal void Commit(long through)
    {
        PendingCommit = null;
        Interlocked.Exchange(ref savedSeconds, through);
    }

    internal void NotifyChange() => Interlocked.Increment(ref version);
}
