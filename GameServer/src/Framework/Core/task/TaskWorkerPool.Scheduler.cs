using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;

namespace Framework.Core.task
{
    public partial class TaskWorkerPool
    {
        // Each scheduler owns its lane dictionary. Workers only touch the dispatched task.
        private sealed class SchedulerGroup
        {
            private enum Kind { Submit, Completed, Stop }
            private readonly record struct Notice(Kind Kind, long Key, AbstractDistributeTask Task = null);

            private readonly TaskWorkerPool pool;
            private readonly Channel<Notice>[] inboxes;
            // Only admission counts are shared. A slot stays reserved until a worker starts.
            private readonly ConcurrentDictionary<long, int> waiting = new();
            private int remaining;
            private int admissions;
            private const int Closed = int.MinValue;
            private readonly HashSet<string> writes;
            private readonly Queue<SessionTaskLane> pendingWrites = new();
            private int availableWrites;
            private readonly HashSet<string> light;
            private readonly Queue<SessionTaskLane> pendingLight = new();
            private readonly Queue<SessionTaskLane> pendingReads = new();
            private readonly HashSet<string> quickQueries;
            private readonly Queue<SessionTaskLane> pendingQueries = new();
            private const int QueryBurst = 3;
            private int queryBudget = QueryBurst;
            private int freeWorkers, freeRegular;
            private bool preferLight = true;
            private long deferredWrites;
            internal long DeferredWrites => Interlocked.Read(ref deferredWrites);

            internal SchedulerGroup(TaskWorkerPool pool, int count, int writeLimit, IReadOnlyCollection<string> operations,
                int reserved, IReadOnlyCollection<string> lightOperations, IReadOnlyCollection<string> quickQueries)
            {
                this.pool = pool;
                availableWrites = writeLimit;
                if (reserved > 0)
                {
                    light = new HashSet<string>(lightOperations, StringComparer.Ordinal);
                    if (quickQueries is { Count: > 0 })
                        this.quickQueries = new HashSet<string>(quickQueries, StringComparer.Ordinal);
                    freeWorkers = pool.ThreadCount;
                    freeRegular = pool.ThreadCount - reserved;
                }
                if (writeLimit > 0) writes = new HashSet<string>(operations, StringComparer.Ordinal);
                remaining = count;
                inboxes = new Channel<Notice>[count];
                for (int i = 0; i < count; i++)
                {
                    // Submit is bounded by TryReserve. Completion must never need an admission slot.
                    // The sole reader blocks on its own scheduler thread. Complete
                    // its wait without queuing a second wakeup through ThreadPool.
                    inboxes[i] = Channel.CreateUnbounded<Notice>(
                        new UnboundedChannelOptions
                        {
                            SingleReader = true, SingleWriter = false, AllowSynchronousContinuations = true
                        });
                    var thread = new Thread(Run) { IsBackground = true, Name = $"GameScheduler-{i}" };
                    thread.Start(inboxes[i]);
                }
            }

            private ChannelWriter<Notice> Writer(long key) =>
                inboxes[(int)((ulong)key % (uint)inboxes.Length)].Writer;

            private bool ReserveSession(long key)
            {
                while (true)
                {
                    if (!waiting.TryGetValue(key, out int count))
                    {
                        if (waiting.TryAdd(key, 1)) return true;
                    }
                    else
                    {
                        if (count >= pool.queueCapacityPerWorker) return false;
                        if (waiting.TryUpdate(key, count + 1, count)) return true;
                    }
                }
            }

            internal void ReleaseSession(long key)
            {
                while (true)
                {
                    int count = waiting[key];
                    if (count == 1)
                    {
                        if (waiting.TryRemove(new KeyValuePair<long, int>(key, 1))) return;
                    }
                    else if (waiting.TryUpdate(key, count - 1, count)) return;
                }
            }

            internal bool Submit(AbstractDistributeTask task)
            {
                // The sign bit closes admission. The last in-flight producer posts the stop markers.
                int current;
                do
                {
                    current = Volatile.Read(ref admissions);
                    if (current < 0) return false;
                } while (Interlocked.CompareExchange(ref admissions, current + 1, current) != current);

                try
                {
                    long key = task.distributeKey;
                    if (!pool.TryReserve(out int count)) return pool.Reject();
                    if (!ReserveSession(key))
                    {
                        Interlocked.Decrement(ref pool.queuedTaskCount);
                        return pool.Reject();
                    }
                    task.MarkQueued();
                    if (!Writer(key).TryWrite(new Notice(Kind.Submit, key, task)))
                    {
                        ReleaseSession(key);
                        Interlocked.Decrement(ref pool.queuedTaskCount);
                        return pool.Reject();
                    }
                    UpdateMaximum(ref pool.windowPeakQueuedTasks, count);
                    return true;
                }
                finally
                {
                    if (Interlocked.Decrement(ref admissions) == Closed) PostStops();
                }
            }

            internal void Complete(long key) => Writer(key).TryWrite(new Notice(Kind.Completed, key));

            internal void Stop()
            {
                if (Interlocked.Add(ref admissions, Closed) == Closed) PostStops();
            }

            private void PostStops()
            {
                foreach (var inbox in inboxes) inbox.Writer.TryWrite(new Notice(Kind.Stop, 0));
            }

            private void Run(object state)
            {
                var inbox = (Channel<Notice>)state;
                var lanes = new Dictionary<long, SessionTaskLane>();
                bool draining = false;
                // Keep accepting completion notices until all accepted tasks have finished.
                while (!draining || lanes.Count != 0)
                {
                    if (!inbox.Reader.TryRead(out var notice))
                        notice = inbox.Reader.ReadAsync().AsTask().GetAwaiter().GetResult();

                    if (notice.Kind == Kind.Stop)
                    {
                        draining = true;
                        continue;
                    }

                    if (notice.Kind == Kind.Submit)
                    {
                        if (lanes.TryGetValue(notice.Key, out var existing))
                        {
                            existing.Tasks.Enqueue(notice.Task);
                            continue;
                        }
                        var lane = new SessionTaskLane(notice.Key);
                        lanes.Add(notice.Key, lane);
                        Interlocked.Increment(ref pool.laneCount);
                        Dispatch(lane, notice.Task);
                    }
                    else
                    {
                        var lane = lanes[notice.Key];
                        if (light != null) ReleaseSlot(lane);
                        else if (lane.LimitedWrite) ReleaseWrite();
                        if (lane.Tasks.TryDequeue(out var next))
                            Dispatch(lane, next);
                        else
                        {
                            lanes.Remove(notice.Key);
                            Interlocked.Decrement(ref pool.laneCount);
                        }
                        Interlocked.Increment(ref pool.completedTaskCount);
                    }
                }

                if (Interlocked.Decrement(ref remaining) == 0)
                    pool.readyLanes.Writer.TryComplete();
            }

            private void Dispatch(SessionTaskLane lane, AbstractDistributeTask task)
            {
                lane.DispatchedTask = task;
                lane.LimitedWrite = writes?.Contains(task.OperationName) == true;
                if (light != null)
                {
                    lane.LightTask = !lane.LimitedWrite && light.Contains(task.OperationName);
                    lock (pendingWrites)
                    {
                        if (lane.LimitedWrite)
                        {
                            if (availableWrites == 0 || freeRegular == 0 || freeWorkers == 0)
                                Interlocked.Increment(ref deferredWrites);
                            pendingWrites.Enqueue(lane);
                        }
                        else if (lane.LightTask) pendingLight.Enqueue(lane);
                        else if (quickQueries?.Contains(task.OperationName) == true) pendingQueries.Enqueue(lane);
                        else pendingReads.Enqueue(lane);
                        DispatchReady();
                    }
                    return;
                }
                if (lane.LimitedWrite)
                {
                    // Only the lane head competes for a slot. Later tasks on the same
                    // session cannot bypass it, and no worker blocks waiting for capacity.
                    lock (pendingWrites)
                    {
                        if (availableWrites == 0)
                        {
                            pendingWrites.Enqueue(lane);
                            Interlocked.Increment(ref deferredWrites);
                            return;
                        }
                        availableWrites--;
                    }
                }
                pool.readyLanes.Writer.TryWrite(lane);
            }

            private void ReleaseSlot(SessionTaskLane lane)
            {
                lock (pendingWrites)
                {
                    freeWorkers++;
                    if (!lane.LightTask) freeRegular++;
                    if (lane.LimitedWrite) availableWrites++;
                    DispatchReady();
                }
            }

            // Called under the shared gate. Only session heads are eligible. Limit the
            // ready channel too, so a backlog cannot hide the reserved capacity.
            private void DispatchReady()
            {
                while (freeWorkers > 0)
                {
                    bool canWrite = freeRegular > 0 && availableWrites > 0 && pendingWrites.Count > 0;
                    bool canRead = freeRegular > 0 && pendingReads.Count > 0;
                    SessionTaskLane next;
                    bool canQuery = freeRegular > 0 && pendingQueries.Count > 0;
                    if (pendingLight.Count > 0 && (preferLight || !(canRead || canWrite || canQuery)))
                    {
                        next = pendingLight.Dequeue();
                        preferLight = false;
                    }
                    // Queries share regular slots only. Under contention give the
                    // oldest eligible ordinary task at least one turn in four.
                    else if (canQuery && (queryBudget > 0 || !(canRead || canWrite)))
                    {
                        next = pendingQueries.Dequeue();
                        if (queryBudget > 0) queryBudget--;
                        freeRegular--;
                        preferLight = true;
                    }
                    else if (canRead || canWrite)
                    {
                        queryBudget = QueryBurst;
                        // Don't make an older write alternate with newly arrived reads
                        // after it has already waited for a write permit. A hard cap
                        // still applies, and only the head of a session can compete.
                        bool write = canWrite && (!canRead ||
                            pendingWrites.Peek().DispatchedTask.QueuedTimestamp <=
                            pendingReads.Peek().DispatchedTask.QueuedTimestamp);
                        next = write ? pendingWrites.Dequeue() : pendingReads.Dequeue();
                        if (write) availableWrites--;
                        freeRegular--;
                        preferLight = true;
                    }
                    else break;
                    freeWorkers--;
                    pool.readyLanes.Writer.TryWrite(next);
                }
            }

            private void ReleaseWrite()
            {
                SessionTaskLane next;
                lock (pendingWrites)
                {
                    if (!pendingWrites.TryDequeue(out next))
                    {
                        availableWrites++;
                        return;
                    }
                }
                // Transfer the slot directly to the oldest waiting session, across shards.
                pool.readyLanes.Writer.TryWrite(next);
            }
        }
    }
}
