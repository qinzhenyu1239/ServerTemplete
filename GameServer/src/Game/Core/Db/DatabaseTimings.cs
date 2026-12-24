using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using SqlSugar;
using Framework.Core.Concurrency;

namespace Game.Core.Db;

// Opt-in. Never capture SQL text, parameters, connection strings or activity tags.
internal sealed class DatabaseTimings : IDisposable
{
    private enum Stage { Client, Open, Execute, Read, Commit, Rollback, SqlPrepare, CloseTail, PlayerWait, SessionReset, Request }
    private const string TimingKey = "Game.DatabaseTimings";
    private readonly AsyncLocal<Request> request = new();
    private readonly AsyncLocal<Command> command = new();
    private readonly ConcurrentDictionary<string, Group> groups = new();
    private readonly ActivityListener listener;
    private readonly Timer timer;
    private readonly Action<string> report;
    private readonly object flushGate = new();
    private TimeSpan previousPause = GC.GetTotalPauseDuration();
    private long previousContentions = Monitor.LockContentionCount;
    private long previousTimestamp = Stopwatch.GetTimestamp();
    private readonly int[] previousCollections = { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    internal DatabaseTimings(Action<string> report = null)
    {
        this.report = report ?? (line => Logger.Info(line));
        listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "MySqlConnector",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.PropagationData,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.PropagationData,
            ActivityStarted = Started,
            ActivityStopped = Stopped
        };
        ActivitySource.AddActivityListener(listener);
        PlayerOperationLock.WaitMeasured += PlayerWait;
        timer = new Timer(_ => Flush(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
    }

    private Group For(string name) => groups.GetOrAdd(name, static _ => new Group());
    private Group Current => request.Value?.Group ?? For("Other");

    internal IDisposable BeginRequest(string operation) => new Request(this, For(operation ?? "Other"));

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SqlSugarClient, ClientProbe> Probes = new();

    // Mark only immediately executed queries. Includes parameter building up to SqlSugar's before-execute hook.
    internal static SqlSugarClient BeginSql(SqlSugarClient db)
    {
        if (Probes.TryGetValue(db, out var probe))
            probe.PrepareStart = Stopwatch.GetTimestamp();
        return db;
    }

    private void PlayerWait(long start, long end) => Record(Stage.PlayerWait, start, end, request.Value);

    internal void RecordReset(long start) => Record(Stage.SessionReset, start);

    internal static void DetachRequest(SqlSugarClient db)
    {
        if (!Probes.TryGetValue(db, out var probe)) return;
        probe.Scope = null;
        probe.PrepareStart = probe.DriverEnd = 0;
    }

    private sealed class ClientProbe
    {
        private readonly DatabaseTimings owner;
        private System.Data.Common.DbConnection connection;
        internal long PrepareStart;
        internal long DriverEnd;
        internal bool InTransaction;
        internal Request Scope;

        internal ClientProbe(DatabaseTimings owner) => this.owner = owner;

        internal void Before(SqlSugarClient db)
        {
            long now = Stopwatch.GetTimestamp();
            Scope = owner.request.Value;
            if (PrepareStart != 0)
            {
                owner.Record(Stage.SqlPrepare, PrepareStart, now, Scope);
                PrepareStart = 0;
            }
            DriverEnd = 0;
            InTransaction = db.Ado.Transaction != null;
            if (db.Ado.Connection is System.Data.Common.DbConnection current && current != connection)
            {
                if (connection != null) connection.StateChange -= StateChanged;
                connection = current;
                connection.StateChange += StateChanged;
            }
        }

        private void StateChanged(object sender, System.Data.StateChangeEventArgs args)
        {
            if (args.CurrentState != System.Data.ConnectionState.Closed) return;
            long end = Stopwatch.GetTimestamp();
            long start = InTransaction ? Scope?.TransactionEnd ?? 0 : DriverEnd;
            // Do not count time holding an open transaction as connection return.
            if (DriverEnd != 0 && start >= DriverEnd && end >= start)
                owner.Record(Stage.CloseTail, start, end, Scope);
            DriverEnd = 0;
            Scope = null;
        }
    }

    internal void Attach(SqlSugarClient db, long started)
    {
        Record(Stage.Client, started);
        var probe = Probes.GetValue(db, _ => new ClientProbe(this));
        db.Aop.OnLogExecuting = (_, _) =>
        {
            probe.Before(db);
            command.Value = new Command(probe);
        };
        db.Aop.OnLogExecuted = (_, _) =>
        {
            // For a reader SqlSugar returns before MySqlConnector ends Execute.
            // For scalar/non-query commands the driver has already ended Execute.
            var current = command.Value;
            if (current != null) current.ReaderReturned = Stopwatch.GetTimestamp();
            command.Value = null;
        };
        db.Aop.OnError = _ =>
        {
            probe.PrepareStart = 0;
            command.Value = null;
            Interlocked.Increment(ref Current.Errors);
        };
    }

    private void Started(Activity activity)
    {
        Stage? stage = activity.OperationName switch
        {
            "Open" => Stage.Open,
            "Execute" => Stage.Execute,
            "Commit" => Stage.Commit,
            "Rollback" => Stage.Rollback,
            _ => null
        };
        if (stage.HasValue)
            activity.SetCustomProperty(TimingKey, new SpanTiming(this, stage.Value, request.Value,
                stage == Stage.Execute ? command.Value : null, Stopwatch.GetTimestamp()));
    }

    private void Stopped(Activity activity)
    {
        long end = Stopwatch.GetTimestamp();
        if (activity.GetCustomProperty(TimingKey) is not SpanTiming span || span.Owner != this) return;
        if (span.Command != null) span.Command.Probe.DriverEnd = end;
        if (span.Request != null && span.Stage is Stage.Commit or Stage.Rollback)
            span.Request.TransactionEnd = end;
        long split = span.Command?.ReaderReturned ?? 0;
        if (split > span.Start && split <= end)
        {
            Record(Stage.Execute, span.Start, split, span.Request);
            Record(Stage.Read, split, end, span.Request);
        }
        else Record(span.Stage, span.Start, end, span.Request);
    }

    private void Record(Stage stage, long start) =>
        Record(stage, start, Stopwatch.GetTimestamp(), request.Value);

    private void Record(Stage stage, long start, long end, Request scope)
    {
        long ticks = end - start;
        (scope?.Group ?? For("Other")).Histograms[(int)stage].Add(ticks);
        if (scope != null) Interlocked.Add(ref scope.Ticks[(int)stage], ticks);
    }

    private sealed record Command(ClientProbe Probe) { internal long ReaderReturned; }
    private sealed record SpanTiming(DatabaseTimings Owner, Stage Stage, Request Request, Command Command, long Start);

    private sealed class Request : IDisposable
    {
        private readonly DatabaseTimings owner;
        private readonly Request previous;
        private readonly long start = Stopwatch.GetTimestamp();
        internal readonly Group Group;
        internal long TransactionEnd;
        internal readonly long[] Ticks = new long[(int)Stage.Request + 1];

        internal Request(DatabaseTimings owner, Group group)
        {
            this.owner = owner;
            Group = group;
            previous = owner.request.Value;
            owner.request.Value = this;
        }

        public void Dispose()
        {
            owner.request.Value = previous;
            if (Ticks[(int)Stage.Client] == 0 && Ticks[(int)Stage.Execute] == 0 && Ticks[(int)Stage.Open] == 0
                && Ticks[(int)Stage.PlayerWait] == 0 && Ticks[(int)Stage.SqlPrepare] == 0)
                return;
            long elapsed = Stopwatch.GetTimestamp() - start;
            Group.Histograms[(int)Stage.Request].Add(elapsed);
            Ticks[(int)Stage.Request] = elapsed;
            // Keep one correlated sample per handler per window, without logging on worker threads.
            if (elapsed >= Stopwatch.Frequency / 10)
                Interlocked.CompareExchange(ref Group.SlowSample, Ticks, null);
        }
    }

    private sealed class Group
    {
        internal readonly Histogram[] Histograms = Array.ConvertAll(Enum.GetValues<Stage>(), _ => new Histogram());
        internal long Errors;
        internal long[] SlowSample;
    }

    private sealed class Histogram
    {
        private static readonly double[] BoundsMs =
            { 0.1, 0.25, 0.5, 1, 2, 5, 10, 20, 50, 100, 150, 200, 250, 300, 350, 400, 500, 750, 1000, 2000, 5000 };
        private readonly long[] buckets = new long[BoundsMs.Length + 1];

        internal void Add(long ticks)
        {
            int i = Array.BinarySearch(BoundsMs, Milliseconds(ticks));
            Interlocked.Increment(ref buckets[i < 0 ? ~i : i]);
        }

        internal string Drain(Stage stage)
        {
            var counts = new long[buckets.Length];
            long total = 0;
            for (int i = 0; i < counts.Length; i++)
                total += counts[i] = Interlocked.Exchange(ref buckets[i], 0);
            if (total == 0) return null;
            string Percentile(double fraction)
            {
                long rank = (long)Math.Ceiling(total * fraction);
                for (int i = 0; i < BoundsMs.Length; i++)
                    if ((rank -= counts[i]) <= 0) return BoundsMs[i].ToString(CultureInfo.InvariantCulture);
                return ">5000";
            }
            return $"{stage}[n={total},p50/p95/p99={Percentile(.50)}/{Percentile(.95)}/{Percentile(.99)}]";
        }
    }

    private static double Milliseconds(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    internal void Flush()
    {
        lock (flushGate)
        {
            // Process totals overlap request timings and must not be added to them.
            var now = Stopwatch.GetTimestamp();
            var pause = GC.GetTotalPauseDuration();
            long contentions = Monitor.LockContentionCount;
            int[] collections = new int[3];
            for (int i = 0; i < collections.Length; i++)
            {
                int current = GC.CollectionCount(i);
                collections[i] = current - previousCollections[i];
                previousCollections[i] = current;
            }
            report(FormattableString.Invariant($"DB runtime windowMs={Milliseconds(now - previousTimestamp):F1} gcPauseMs={(pause - previousPause).TotalMilliseconds:F3} gen0/1/2={collections[0]}/{collections[1]}/{collections[2]} monitorContentions={contentions - previousContentions}"));
            previousPause = pause;
            previousContentions = contentions;
            previousTimestamp = now;
            foreach (var (name, group) in groups)
            {
                var parts = new List<string>();
                long errors = Interlocked.Exchange(ref group.Errors, 0);
                var sample = Interlocked.Exchange(ref group.SlowSample, null);
                for (int i = 0; i < group.Histograms.Length; i++)
                {
                    var value = group.Histograms[i].Drain((Stage)i);
                    if (value != null) parts.Add(value);
                }
                if (sample != null)
                {
                    var values = new string[sample.Length];
                    for (int i = 0; i < sample.Length; i++)
                        values[i] = FormattableString.Invariant($"{(Stage)i}={Milliseconds(sample[i]):F3}");
                    parts.Add($"slowSampleMs[{string.Join(",", values)}]");
                }
                if (parts.Count != 0 || errors != 0)
                    report($"DB timing operation={name} errors={errors} bucketUpperMs {string.Join(" ", parts)}");
            }
        }
    }

    public void Dispose()
    {
        timer.Dispose();
        PlayerOperationLock.WaitMeasured -= PlayerWait;
        listener.Dispose();
        Flush();
    }
}
