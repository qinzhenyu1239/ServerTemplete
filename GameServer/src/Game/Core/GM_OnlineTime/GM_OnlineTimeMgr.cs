using Framework.Core.Concurrency;
using Framework.Core.Net;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Config;
using Game.Core.GM_Task;
using Game.Datas.DBEntities;
using Game.Datas.GMEntities;
using NLog;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Game.Core.GM_OnlineTime;

public sealed class GM_OnlineTimeMgr
{
    public static GM_OnlineTimeMgr Instance { get; } = new();
    private static readonly Logger Log = LogManager.GetCurrentClassLogger();
    // The previous socket may still have a final write in flight when its replacement arrives.
    // Each queue is drained in connection order under the same lock as gameplay mutations.
    private readonly ConcurrentDictionary<long, ConcurrentQueue<OnlineTimeComponent>> tracked = new();
    private readonly object lifecycle = new();
    private CancellationTokenSource cancellation;
    private Task worker;

    internal void Start()
    {
        lock (lifecycle)
        {
            if (cancellation != null) return;
            cancellation = new();
            worker = RunAsync(cancellation.Token);
        }
    }

    internal void BeginSession(IdSession session)
    {
        long id = session.playerId;
        if (id <= 0) return;
        using var lease = PlayerOperationLock.Acquire(id);
        using var guard = lease.Enter();
        var player = GM_EntityMgr.Instance.Get(id);
        if (player == null) return;
        var startedUtc = DateTime.UtcNow;
        var startedAt = Stopwatch.GetTimestamp();
        var firstUnlock = GM_TaskMgr.Instance.FirstOnlineUnlock(player.uPlayer.playerInfo, startedUtc);
        lock (SessionMgr.Instance.BindingSync)
        lock (lifecycle)
        {
            if (cancellation == null || cancellation.IsCancellationRequested ||
                !SessionMgr.Instance.IsCurrentConnection(session) || player.uPlayer.s != session ||
                player.uOnlineTime?.Session == session) return;
            player.uOnlineTime?.Close();
            var state = new OnlineTimeComponent(session, startedUtc, startedAt, firstUnlock);
            Volatile.Write(ref player.uOnlineTime, state);
            tracked.GetOrAdd(id, static _ => new()).Enqueue(state);
        }
        // Never run SQL under either global gate. Failed writes stay queued for the
        // next timer tick or task read, without turning a successful login into a failure.
        try { FlushLocked(id); }
        catch (Exception ex) { Log.Error(ex, "Will retry login day for player {0}", id); }
    }

    private static OnlineTimeComponent Current(IdSession session)
    {
        if (session == null || session.playerId <= 0) return null;
        var player = GM_EntityMgr.Instance.Get(session.playerId);
        if (player == null) return null;
        var state = Volatile.Read(ref player.uOnlineTime);
        return state?.Session == session ? state : null;
    }

    // Never block a network callback or the heartbeat reservation on SQL.
    internal void EndSession(IdSession session) => Current(session)?.Close();
    internal long TaskVersion(IdSession session) => Current(session)?.Version ?? 0;
    internal long? SessionStartedMs(IdSession session) => Current(session) is { Closed: false } state
        ? new DateTimeOffset(state.StartedUtc).ToUnixTimeMilliseconds() : null;

    internal void SettleBeforeTaskRead(long playerId)
    {
        if (tracked.TryGetValue(playerId, out var queue) && IsDue(queue))
            Flush(playerId);
    }

    private static bool IsDue(ConcurrentQueue<OnlineTimeComponent> queue) =>
        queue.TryPeek(out var state) &&
        (state.Closed || state.LoginDue(state.ConfirmedUtc) || state.Due(state.ConfirmedSeconds));

    private async Task RunAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                FlushDue();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void FlushDue()
    {
        Parallel.ForEach(tracked.Where(pair => IsDue(pair.Value)),
            new ParallelOptions { MaxDegreeOfParallelism = 4 }, pair =>
            {
                try { Flush(pair.Key); }
                catch (Exception ex) { Log.Error(ex, "Will retry online settlement for player {0}", pair.Key); }
            });
    }

    private void Flush(long playerId)
    {
        using var lease = PlayerOperationLock.Acquire(playerId);
        using var guard = lease.Enter();
        FlushLocked(playerId);
    }

    private void FlushLocked(long playerId)
    {
        if (!tracked.TryGetValue(playerId, out var queue)) return;
        using var pin = GM_ConfigMgr.Instance.Pin();
        var player = GM_EntityMgr.Instance.Get(playerId);
        while (queue.TryPeek(out var state))
        {
            bool closed = state.Closed;
            DateTime confirmed = state.ConfirmedUtc;
            long through = (confirmed - state.StartedUtc).Ticks / TimeSpan.TicksPerSecond;
            // A login is a qualifying event even if the socket closes before the first heartbeat.
            if (state.LoginDue(state.StartedUtc))
                Save(playerId, player, state, 0, state.StartedUtc);
            // Finish an uncertain write first, then catch up to this request's confirmed
            // cutoff. A claim immediately after recovery must see all complete minutes.
            if (state.PendingCommit is { } pending)
                Save(playerId, player, state, pending.Through, state.StartedUtc.AddSeconds(pending.Through));
            if (state.LoginDue(confirmed) || through > state.SavedSeconds && (closed || state.Due(through)))
                Save(playerId, player, state, through, confirmed);
            if (!closed) return;
            if (player?.uOnlineTime == state) Volatile.Write(ref player.uOnlineTime, null);
            queue.TryDequeue(out _);
        }
        tracked.TryRemove(playerId, out _);
    }

    private static void Save(long id, GM_PlayerEntity entity, OnlineTimeComponent state, long through, DateTime confirmed)
    {
        long from = state.SavedSeconds;
        bool loginDue = state.LoginDue(confirmed);
        if (through <= from && !loginDue) return;
        var start = state.StartedUtc;
        var before = start.AddSeconds(from);
        var after = start.AddSeconds(through);
        using var db = DBService.Instance.GetGameInstance();
        GM_TaskMgr.PendingProgress progress = default;
        GM_TaskMgr.PendingProgress login = default;
        ulong total;
        bool recovered;
        db.Ado.BeginTran();
        try
        {
            var player = db.Ado.SqlQuery<Player>(
                "SELECT id,online_seconds,createTime,baseLevel FROM player WHERE id=@id FOR UPDATE", new { id }).Single();
            recovered = state.PendingCommit is { } pending && player.online_seconds >= pending.Target;
            total = player.online_seconds;
            if (loginDue)
                login = GM_TaskMgr.Instance.ApplyLoginDayLocked(db, player, confirmed);
            if (!recovered && through > from)
            {
                total = checked(total + (ulong)(through - from));
                if (db.Ado.ExecuteCommand(
                    "UPDATE player SET online_seconds=@total WHERE id=@id AND online_seconds=@previous",
                    new { id, total, previous = player.online_seconds }) != 1)
                    throw new InvalidOperationException("Online time changed during settlement.");
                progress = GM_TaskMgr.Instance.ApplyOnlineTimeLocked(db, player, start, before, after);
                state.PendingCommit = (through, total);
            }
            db.Ado.CommitTran();
        }
        catch
        {
            try { db.Ado.RollbackTran(); }
            catch (Exception error) { Log.Error(error, "Online time rollback failed for player {0}", id); }
            GM_TaskMgr.Instance.InvalidateTaskComponent(id);
            throw;
        }

        state.Commit(through);
        if (loginDue) state.MarkLoginDay(confirmed);
        if (entity?.uPlayer.playerInfo is { } info) info.online_seconds = total;
        if (recovered) GM_TaskMgr.Instance.InvalidateTaskComponent(id);
        else
        {
            progress.Publish();
            login.Publish();
        }
        // The first packet after midnight can precede the next whole play-time second.
        // Use the day we actually settled to notify the client exactly once.
        if (recovered || progress.Count > 0 || login.Count > 0 || loginDue && confirmed > start)
            entity?.uOnlineTime?.NotifyChange();
    }

    internal async Task StopAsync()
    {
        lock (lifecycle)
        {
            if (cancellation == null) return;
            cancellation.Cancel();
        }
        await worker.ConfigureAwait(false);
        foreach (var queue in tracked.Values)
            foreach (var state in queue) state.Close();
        for (int attempt = 0; attempt < 3 && !tracked.IsEmpty; attempt++) FlushDue();
        if (!tracked.IsEmpty) Log.Error("Uncommitted online time for {0} players on shutdown", tracked.Count);
        lock (lifecycle)
        {
            cancellation.Dispose();
            cancellation = null;
        }
    }
}
