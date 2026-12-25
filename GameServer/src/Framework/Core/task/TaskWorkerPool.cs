using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Channels;

namespace Framework.Core.task
{
    public sealed record TaskWorkerMetrics(
        int WorkerCount,
        int ActiveWorkers,
        int QueuedTasks,
        int ActiveTasks,
        int ActiveSessionLanes,
        long RejectedTasks,
        long CompletedTasks,
        long QueueWaitP50Ms,
        long QueueWaitP95Ms,
        long QueueWaitP99Ms,
        long HandlerP50Ms,
        long HandlerP95Ms,
        long HandlerP99Ms);

    internal sealed class SessionTaskLane
    {
        internal SessionTaskLane(long key) => Key = key;
        internal long Key { get; }
        internal AbstractDistributeTask DispatchedTask;
        internal bool LimitedWrite;
        internal bool LightTask;
        internal Queue<AbstractDistributeTask> Tasks { get; } = new();
    }

    public partial class TaskWorkerPool
    {
        private const int DefaultQueueCapacityPerWorker = 256;
        private static readonly long[] LatencyBucketsMs = { 1, 2, 5, 10, 25, 50, 100, 250, 500, 1000, 2000, 5000 };
        public static readonly TaskWorkerPool Instance = new();
        internal Func<IDisposable> BeginWorkerScope { get; set; }

        private readonly object lifecycleGate = new();
        private sealed class Shard
        {
            internal readonly Dictionary<long, SessionTaskLane> Lanes = new();
        }

        private volatile Shard[] shards = Array.Empty<Shard>();
        private volatile SchedulerGroup scheduler;
        private int laneCount;
        private int queueLimit;
        private static Shard SelectShard(Shard[] table, long key) =>
            table[(int)((ulong)key % (uint)table.Length)];
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        private readonly long[] queueWaitHistogram = new long[LatencyBucketsMs.Length + 1];
        private readonly long[] handlerHistogram = new long[LatencyBucketsMs.Length + 1];
        private readonly long[] windowQueueWaitHistogram = new long[LatencyBucketsMs.Length + 1];
        private readonly long[] windowHandlerHistogram = new long[LatencyBucketsMs.Length + 1];
        private readonly long[] windowSchedulerLockWaitHistogram = new long[LatencyBucketsMs.Length + 1];
        private readonly long[] windowSchedulerLockHoldHistogram = new long[LatencyBucketsMs.Length + 1];
        private readonly ConcurrentDictionary<string, long[]> windowOperationHistograms = new();
        private Channel<SessionTaskLane> readyLanes;
        private CancellationTokenSource shutdown;
        private Timer metricsTimer;
        private readonly ManualResetEventSlim workersStopped = new(true);
        private int running;
        private int remainingWorkers;
        private int queuedTaskCount;
        private int activeTaskCount;
        private int queueCapacityPerWorker = DefaultQueueCapacityPerWorker;
        private long rejectedTaskCount;
        private long completedTaskCount;
        private int windowPeakQueuedTasks;
        private int windowPeakActiveTasks;

        public int ThreadCount { get; private set; }
        public int ActiveThreadCount;
        public long RejectedTaskCount => Interlocked.Read(ref rejectedTaskCount);
        internal long DeferredWriteCount => scheduler?.DeferredWrites ?? 0;
        public bool ThrowException;

        public void Start(int threadNum, int queueCapacityPerWorker = DefaultQueueCapacityPerWorker, int shardCount = 1,
            int schedulerThreadCount = 0, int writeConcurrencyLimit = 0,
            IReadOnlyCollection<string> writeOperations = null,
            int lightTaskReservedWorkers = 0, IReadOnlyCollection<string> lightOperations = null,
            IReadOnlyCollection<string> quickQueries = null)
        {
            threadNum = Math.Clamp(threadNum, 1, 1000);
            if (queueCapacityPerWorker <= 0)
                throw new ArgumentOutOfRangeException(nameof(queueCapacityPerWorker));

            lock (lifecycleGate)
            {
                if (Volatile.Read(ref running) != 0)
                    throw new InvalidOperationException("Task worker pool is already running.");

                if (!workersStopped.IsSet)
                    throw new InvalidOperationException("Previous workers are still stopping.");
                if (shardCount is < 1 or > 4096)
                    throw new ArgumentOutOfRangeException(nameof(shardCount));
                if (schedulerThreadCount is < 0 or > 64)
                    throw new ArgumentOutOfRangeException(nameof(schedulerThreadCount));
                if (writeConcurrencyLimit < 0 || writeConcurrencyLimit > threadNum)
                    throw new ArgumentOutOfRangeException(nameof(writeConcurrencyLimit));
                if (writeConcurrencyLimit > 0 && (schedulerThreadCount == 0 || writeOperations is not { Count: > 0 }))
                    throw new ArgumentException("A write limit requires independent scheduling and named write operations.");
                if (lightTaskReservedWorkers < 0 || lightTaskReservedWorkers >= threadNum)
                    throw new ArgumentOutOfRangeException(nameof(lightTaskReservedWorkers));
                if (lightTaskReservedWorkers > 0 && (schedulerThreadCount == 0 || lightOperations is not { Count: > 0 }))
                    throw new ArgumentException("Reserved workers require independent scheduling and light operations.");
                queueLimit = checked(threadNum * queueCapacityPerWorker);
                var table = new Shard[shardCount];
                for (int i = 0; i < table.Length; i++) table[i] = new Shard();
                laneCount = 0;
                queuedTaskCount = 0;
                activeTaskCount = 0;
                rejectedTaskCount = 0;
                completedTaskCount = 0;
                Array.Clear(queueWaitHistogram);
                Array.Clear(handlerHistogram);
                Array.Clear(windowQueueWaitHistogram);
                Array.Clear(windowHandlerHistogram);
                Array.Clear(windowSchedulerLockWaitHistogram);
                Array.Clear(windowSchedulerLockHoldHistogram);
                windowOperationHistograms.Clear();
                windowPeakQueuedTasks = 0;
                windowPeakActiveTasks = 0;
                // Readers are dedicated threads blocking on AsTask(). Only signal the
                // waiter inline. Handlers still run in the worker loop, never on a writer.
                readyLanes = Channel.CreateUnbounded<SessionTaskLane>(
                    new UnboundedChannelOptions
                    {
                        SingleReader = false, SingleWriter = false, AllowSynchronousContinuations = true
                    });
                shutdown = new CancellationTokenSource();
                remainingWorkers = threadNum;
                workersStopped.Reset();
                shards = table;

                ThreadCount = threadNum;
                this.queueCapacityPerWorker = queueCapacityPerWorker;
                scheduler = schedulerThreadCount == 0 ? null :
                    new SchedulerGroup(this, schedulerThreadCount, writeConcurrencyLimit, writeOperations,
                        lightTaskReservedWorkers, lightOperations, quickQueries);
                Volatile.Write(ref running, 1);
                metricsTimer = new Timer(_ =>
                {
                    TaskWorkerMetrics metrics = GetMetrics();
                    long[] windowQueue = DrainHistogram(windowQueueWaitHistogram);
                    long[] windowHandler = DrainHistogram(windowHandlerHistogram);
                    long[] lockWait = DrainHistogram(windowSchedulerLockWaitHistogram);
                    long[] lockHold = DrainHistogram(windowSchedulerLockHoldHistogram);
                    string operationMetrics = FormatOperationMetrics();
                    if (writeConcurrencyLimit > 0)
                        logger.Info("Task scheduler writeLimit={0} deferredWritesTotal={1}",
                            writeConcurrencyLimit, DeferredWriteCount);
                    int peakQueued = Interlocked.Exchange(ref windowPeakQueuedTasks, 0);
                    int peakActive = Interlocked.Exchange(ref windowPeakActiveTasks, 0);
                    logger.Info(
                        "Task scheduler 10s metrics workers={0} activeWorkers={1} queued={2} peakQueued={3} active={4} peakActive={5} lanes={6} rejected={7} completed={8} queueWaitP50/P95/P99={9}/{10}/{11}ms handlerP50/P95/P99={12}/{13}/{14}ms schedulerLockWaitP95={15}ms schedulerLockHoldP95={16}ms operations=[{17}]",
                        metrics.WorkerCount, metrics.ActiveWorkers, metrics.QueuedTasks,
                        peakQueued, metrics.ActiveTasks, peakActive, metrics.ActiveSessionLanes,
                        metrics.RejectedTasks, metrics.CompletedTasks,
                        Percentile(windowQueue, 0.50), Percentile(windowQueue, 0.95), Percentile(windowQueue, 0.99),
                        Percentile(windowHandler, 0.50), Percentile(windowHandler, 0.95), Percentile(windowHandler, 0.99),
                        Percentile(lockWait, 0.95), Percentile(lockHold, 0.95), operationMetrics);
                }, null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
                for (int index = 0; index < threadNum; index++)
                {
                    var workerThread = new Thread(ThreadRun)
                    {
                        IsBackground = true,
                        Name = $"GameTaskWorker-{index}"
                    };
                    workerThread.Start((readyLanes, shutdown.Token));
                }
            }
        }

        private void ThreadRun(object state)
        {
            var worker = ((Channel<SessionTaskLane> Channel, CancellationToken Token))state;
            SchedulerGroup group = scheduler;
            Interlocked.Increment(ref ActiveThreadCount);
            try
            {
                using var scope = BeginWorkerScope?.Invoke();
                while (true)
                {
                    SessionTaskLane lane;
                    try
                    {
                        lane = worker.Channel.Reader.ReadAsync(worker.Token)
                            .AsTask().GetAwaiter().GetResult();
                    }
                    catch (OperationCanceledException) when (worker.Token.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (ChannelClosedException)
                    {
                        break;
                    }

                    AbstractDistributeTask task;
                    Shard shard = null;
                    if (group != null)
                    {
                        task = lane.DispatchedTask;
                        lane.DispatchedTask = null;
                        group.ReleaseSession(lane.Key);
                        Interlocked.Decrement(ref queuedTaskCount);
                        Interlocked.Increment(ref activeTaskCount);
                    }
                    else
                    {
                        shard = SelectShard(shards, lane.Key);
                        long lockEntered = EnterSchedulerGate(shard);
                        try
                        {
                            if (lane.Tasks.Count == 0) continue;
                            task = lane.Tasks.Dequeue();
                            Interlocked.Decrement(ref queuedTaskCount);
                            Interlocked.Increment(ref activeTaskCount);
                        }
                        finally
                        {
                            ExitSchedulerGate(shard, lockEntered);
                        }
                    }

                    long handlerStart = Stopwatch.GetTimestamp();
                    double queueWaitMs = task.GetQueueWaitMilliseconds(handlerStart);
                    RecordLatency(queueWaitHistogram, queueWaitMs);
                    RecordLatency(windowQueueWaitHistogram, queueWaitMs);
                    UpdateMaximum(ref windowPeakActiveTasks, Volatile.Read(ref activeTaskCount));
                    try
                    {
                        ExecuteTask(task);
                    }
                    finally
                    {
                        long handlerEnd = Stopwatch.GetTimestamp();
                        double handlerMs = Stopwatch.GetElapsedTime(handlerStart, handlerEnd).TotalMilliseconds;
                        RecordLatency(handlerHistogram, handlerMs);
                        RecordLatency(windowHandlerHistogram, handlerMs);
                        string operation = task.OperationName;
                        if (!string.IsNullOrEmpty(operation))
                        {
                            long[] histogram = windowOperationHistograms.GetOrAdd(
                                operation, _ => new long[LatencyBucketsMs.Length + 1]);
                            RecordLatency(histogram, handlerMs);
                        }
                        if (group != null)
                        {
                            Interlocked.Decrement(ref activeTaskCount);
                            group.Complete(lane.Key);
                        }
                        else CompleteLane(shard, lane);
                    }
                }
            }
            catch (Exception exception)
            {
                logger.Error(exception, "Task worker stopped unexpectedly.");
            }
            finally
            {
                Interlocked.Decrement(ref ActiveThreadCount);
                if (Interlocked.Decrement(ref remainingWorkers) == 0)
                    workersStopped.Set();
            }
        }

        private void CompleteLane(Shard shard, SessionTaskLane lane)
        {
            long completionLockEntered = EnterSchedulerGate(shard);
            try
            {
                Interlocked.Decrement(ref activeTaskCount);
                if (lane.Tasks.Count == 0)
                {
                    shard.Lanes.Remove(lane.Key);
                    Interlocked.Decrement(ref laneCount);
                }
                else if (!readyLanes.Writer.TryWrite(lane))
                {
                    logger.Error("Task scheduler failed to reschedule a session lane.");
                }
            }
            finally
            {
                ExitSchedulerGate(shard, completionLockEntered);
                Interlocked.Increment(ref completedTaskCount);
            }
        }

        private void ExecuteTask(AbstractDistributeTask task)
        {
            try
            {
                task.DoAction();
            }
            catch (Exception exception)
            {
                logger.Error(
                    "Message handler exception:{0}, {1}, {2}, {3}",
                    exception.InnerException,
                    exception.Message,
                    exception.Source,
                    exception.StackTrace);
            }
        }

        private static void RecordLatency(long[] histogram, double elapsedMilliseconds)
        {
            int bucket = 0;
            while (bucket < LatencyBucketsMs.Length && elapsedMilliseconds > LatencyBucketsMs[bucket])
                bucket++;
            Interlocked.Increment(ref histogram[bucket]);
        }

        private long EnterSchedulerGate(Shard shard)
        {
            long waitStarted = Stopwatch.GetTimestamp();
            Monitor.Enter(shard);
            RecordLatency(windowSchedulerLockWaitHistogram,
                Stopwatch.GetElapsedTime(waitStarted).TotalMilliseconds);
            return Stopwatch.GetTimestamp();
        }

        private void ExitSchedulerGate(Shard shard, long enteredAt)
        {
            RecordLatency(windowSchedulerLockHoldHistogram,
                Stopwatch.GetElapsedTime(enteredAt).TotalMilliseconds);
            Monitor.Exit(shard);
        }

        private static void UpdateMaximum(ref int target, int value)
        {
            int current;
            while (value > (current = Volatile.Read(ref target)) &&
                   Interlocked.CompareExchange(ref target, value, current) != current)
            {
            }
        }

        private static long[] DrainHistogram(long[] histogram)
        {
            var snapshot = new long[histogram.Length];
            for (int index = 0; index < histogram.Length; index++)
                snapshot[index] = Interlocked.Exchange(ref histogram[index], 0);
            return snapshot;
        }

        private string FormatOperationMetrics()
        {
            var summaries = new List<string>();
            foreach (KeyValuePair<string, long[]> entry in windowOperationHistograms)
            {
                long[] snapshot = DrainHistogram(entry.Value);
                long total = 0;
                foreach (long count in snapshot) total += count;
                if (total == 0) continue;
                summaries.Add($"{entry.Key}:n={total},p95={Percentile(snapshot, 0.95)}ms,p99={Percentile(snapshot, 0.99)}ms");
            }
            summaries.Sort(StringComparer.Ordinal);
            return string.Join(";", summaries);
        }

        private static long Percentile(long[] histogram, double percentile)
        {
            long total = 0;
            foreach (long count in histogram) total += count;
            if (total == 0) return 0;
            long target = (long)Math.Ceiling(total * percentile);
            long cumulative = 0;
            for (int index = 0; index < histogram.Length; index++)
            {
                cumulative += Interlocked.Read(ref histogram[index]);
                if (cumulative >= target)
                    return index < LatencyBucketsMs.Length ? LatencyBucketsMs[index] : LatencyBucketsMs[^1] + 1;
            }
            return LatencyBucketsMs[^1] + 1;
        }

        internal int QueueDepth => Volatile.Read(ref queuedTaskCount);

        public TaskWorkerMetrics GetMetrics()
        {
            int lanes = Volatile.Read(ref laneCount);
            return new TaskWorkerMetrics(
                ThreadCount,
                Volatile.Read(ref ActiveThreadCount),
                Volatile.Read(ref queuedTaskCount),
                Volatile.Read(ref activeTaskCount),
                lanes,
                Interlocked.Read(ref rejectedTaskCount),
                Interlocked.Read(ref completedTaskCount),
                Percentile(queueWaitHistogram, 0.50),
                Percentile(queueWaitHistogram, 0.95),
                Percentile(queueWaitHistogram, 0.99),
                Percentile(handlerHistogram, 0.50),
                Percentile(handlerHistogram, 0.95),
                Percentile(handlerHistogram, 0.99));
        }

        public void Stop()
        {
            lock (lifecycleGate)
            {
                if (Interlocked.Exchange(ref running, 0) == 0) return;
                metricsTimer?.Dispose();
                if (scheduler != null)
                    scheduler.Stop();
                else
                {
                    // Wait for in-flight admissions before closing the ready queue.
                    foreach (Shard shard in shards)
                        lock (shard) { }
                    readyLanes.Writer.TryComplete();
                    shutdown.Cancel();
                }
                ThreadCount = 0;
                if (!workersStopped.Wait(TimeSpan.FromSeconds(5)))
                    logger.Warn("Timed out waiting for task workers to stop.");
                else
                    shutdown.Dispose();
            }
        }

        private bool TryReserve(out int count)
        {
            int current;
            do
            {
                current = Volatile.Read(ref queuedTaskCount);
                count = current + 1;
                if (current >= queueLimit) return false;
            } while (Interlocked.CompareExchange(ref queuedTaskCount, count, current) != current);
            return true;
        }

        public bool AddTask(AbstractDistributeTask task)
        {
            if (task == null || Volatile.Read(ref running) == 0) return false;
            SchedulerGroup group = scheduler;
            if (group != null) return group.Submit(task);
            Shard[] table = shards;
            long key = task.distributeKey;
            Shard shard = SelectShard(table, key);
            long lockEntered = EnterSchedulerGate(shard);
            try
            {
                if (Volatile.Read(ref running) == 0 || table != shards || scheduler != null) return false;
                shard.Lanes.TryGetValue(key, out SessionTaskLane lane);
                if ((lane == null || lane.Tasks.Count < queueCapacityPerWorker) &&
                    TryReserve(out int count))
                {
                    if (lane == null)
                    {
                        lane = new SessionTaskLane(key);
                        shard.Lanes.Add(key, lane);
                        Interlocked.Increment(ref laneCount);
                        // Workers acquire this shard before accessing the queue.
                        if (!readyLanes.Writer.TryWrite(lane))
                        {
                            shard.Lanes.Remove(key);
                            Interlocked.Decrement(ref laneCount);
                            Interlocked.Decrement(ref queuedTaskCount);
                            return false;
                        }
                    }
                    task.MarkQueued();
                    lane.Tasks.Enqueue(task);
                    UpdateMaximum(ref windowPeakQueuedTasks, count);
                    return true;
                }
            }
            finally
            {
                ExitSchedulerGate(shard, lockEntered);
            }
            return Reject();
        }

        private bool Reject()
        {
            long rejected = Interlocked.Increment(ref rejectedTaskCount);
            if (rejected == 1 || rejected % 100 == 0)
                logger.Warn($"Task queue is full; rejectedTasks={rejected}.");
            return false;
        }
    }
}
