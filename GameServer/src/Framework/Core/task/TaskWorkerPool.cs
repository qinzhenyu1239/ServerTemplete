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
        internal Queue<AbstractDistributeTask> Tasks { get; } = new();
    }

    public class TaskWorkerPool
    {
        private const int DefaultQueueCapacityPerWorker = 256;
        private static readonly long[] LatencyBucketsMs = { 1, 2, 5, 10, 25, 50, 100, 250, 500, 1000, 2000, 5000 };
        public static readonly TaskWorkerPool Instance = new();

        private readonly object lifecycleGate = new();
        private readonly object schedulerGate = new();
        private readonly NLog.Logger logger = NLog.LogManager.GetCurrentClassLogger();
        private readonly long[] queueWaitHistogram = new long[LatencyBucketsMs.Length + 1];
        private readonly long[] handlerHistogram = new long[LatencyBucketsMs.Length + 1];
        private readonly long[] windowQueueWaitHistogram = new long[LatencyBucketsMs.Length + 1];
        private readonly long[] windowHandlerHistogram = new long[LatencyBucketsMs.Length + 1];
        private readonly long[] windowSchedulerLockWaitHistogram = new long[LatencyBucketsMs.Length + 1];
        private readonly long[] windowSchedulerLockHoldHistogram = new long[LatencyBucketsMs.Length + 1];
        private readonly ConcurrentDictionary<string, long[]> windowOperationHistograms = new();
        private Dictionary<long, SessionTaskLane> sessionLanes = new();
        private Channel<SessionTaskLane> readyLanes;
        private CancellationTokenSource shutdown;
        private Timer metricsTimer;
        private readonly ManualResetEventSlim workersStopped = new(true);
        private int running;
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
        public bool ThrowException;

        public void Start(int threadNum, int queueCapacityPerWorker = DefaultQueueCapacityPerWorker)
        {
            threadNum = Math.Clamp(threadNum, 1, 1000);
            if (queueCapacityPerWorker <= 0)
                throw new ArgumentOutOfRangeException(nameof(queueCapacityPerWorker));

            lock (lifecycleGate)
            {
                if (Volatile.Read(ref running) != 0)
                    throw new InvalidOperationException("Task worker pool is already running.");

                lock (schedulerGate)
                {
                    sessionLanes = new Dictionary<long, SessionTaskLane>();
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
                    readyLanes = Channel.CreateUnbounded<SessionTaskLane>(
                        new UnboundedChannelOptions { SingleReader = false, SingleWriter = false });
                    shutdown = new CancellationTokenSource();
                    workersStopped.Reset();
                }

                ThreadCount = threadNum;
                this.queueCapacityPerWorker = queueCapacityPerWorker;
                Volatile.Write(ref running, 1);
                metricsTimer = new Timer(_ =>
                {
                    TaskWorkerMetrics metrics = GetMetrics();
                    long[] windowQueue = DrainHistogram(windowQueueWaitHistogram);
                    long[] windowHandler = DrainHistogram(windowHandlerHistogram);
                    long[] lockWait = DrainHistogram(windowSchedulerLockWaitHistogram);
                    long[] lockHold = DrainHistogram(windowSchedulerLockHoldHistogram);
                    string operationMetrics = FormatOperationMetrics();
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
            Interlocked.Increment(ref ActiveThreadCount);
            try
            {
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
                    long lockEntered = EnterSchedulerGate();
                    try
                    {
                        if (lane.Tasks.Count == 0) continue;
                        task = lane.Tasks.Dequeue();
                        queuedTaskCount--;
                        activeTaskCount++;
                    }
                    finally
                    {
                        ExitSchedulerGate(lockEntered);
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
                        Interlocked.Increment(ref completedTaskCount);
                        long completionLockEntered = EnterSchedulerGate();
                        try
                        {
                            activeTaskCount--;
                            if (lane.Tasks.Count == 0)
                            {
                                sessionLanes.Remove(lane.Key);
                            }
                            else if (!readyLanes.Writer.TryWrite(lane))
                            {
                                logger.Error("Task scheduler failed to reschedule a session lane.");
                            }
                        }
                        finally
                        {
                            ExitSchedulerGate(completionLockEntered);
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                logger.Error(exception, "Task worker stopped unexpectedly.");
            }
            finally
            {
                if (Interlocked.Decrement(ref ActiveThreadCount) == 0)
                    workersStopped.Set();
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

        private long EnterSchedulerGate()
        {
            long waitStarted = Stopwatch.GetTimestamp();
            Monitor.Enter(schedulerGate);
            RecordLatency(windowSchedulerLockWaitHistogram,
                Stopwatch.GetElapsedTime(waitStarted).TotalMilliseconds);
            return Stopwatch.GetTimestamp();
        }

        private void ExitSchedulerGate(long enteredAt)
        {
            RecordLatency(windowSchedulerLockHoldHistogram,
                Stopwatch.GetElapsedTime(enteredAt).TotalMilliseconds);
            Monitor.Exit(schedulerGate);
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

        public TaskWorkerMetrics GetMetrics()
        {
            int lanes;
            lock (schedulerGate) lanes = sessionLanes.Count;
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
                readyLanes.Writer.TryComplete();
                metricsTimer?.Dispose();
                shutdown.Cancel();
                ThreadCount = 0;
            }
            if (!workersStopped.Wait(TimeSpan.FromSeconds(5)))
                logger.Warn("Timed out waiting for task workers to stop.");
            else
                shutdown.Dispose();
        }

        public bool AddTask(AbstractDistributeTask task)
        {
            if (task == null || Volatile.Read(ref running) == 0) return false;
            long lockEntered = EnterSchedulerGate();
            try
            {
                if (Volatile.Read(ref running) == 0) return false;
                if (queuedTaskCount >= ThreadCount * queueCapacityPerWorker ||
                    (sessionLanes.TryGetValue(task.distributeKey, out SessionTaskLane existingLane) &&
                     existingLane.Tasks.Count >= queueCapacityPerWorker))
                {
                    long rejected = Interlocked.Increment(ref rejectedTaskCount);
                    if (rejected == 1 || rejected % 100 == 0)
                        logger.Warn($"Task queue is full; rejectedTasks={rejected}.");
                    return false;
                }

                long key = task.distributeKey;
                if (!sessionLanes.TryGetValue(key, out SessionTaskLane lane))
                {
                    lane = new SessionTaskLane(key);
                    sessionLanes.Add(key, lane);
                    if (!readyLanes.Writer.TryWrite(lane))
                    {
                        sessionLanes.Remove(key);
                        return false;
                    }
                }
                task.MarkQueued();
                lane.Tasks.Enqueue(task);
                queuedTaskCount++;
                UpdateMaximum(ref windowPeakQueuedTasks, queuedTaskCount);
                return true;
            }
            finally
            {
                ExitSchedulerGate(lockEntered);
            }
        }
    }
}
