using Framework.Core.task;
using System.Collections.Generic;
using System.Threading;

namespace GameServerTests.Concurrency;

public sealed class TaskWorkerPoolTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void AddTask_RejectsWhenTheSelectedWorkerQueueIsFull(int schedulers)
    {
        var pool = new TaskWorkerPool();
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        using var queuedCompleted = new ManualResetEventSlim(false);

        try
        {
            pool.Start(1, 1, schedulerThreadCount: schedulers);
            Assert.True(pool.AddTask(new ActionTask(1, () =>
            {
                started.Set();
                release.Wait();
            })));
            Assert.True(started.Wait(TimeSpan.FromSeconds(2)));

            Assert.True(pool.AddTask(new ActionTask(1, queuedCompleted.Set)));
            Assert.False(pool.AddTask(new ActionTask(1, () => { })));
            Assert.Equal(1, pool.RejectedTaskCount);

            release.Set();
            Assert.True(queuedCompleted.Wait(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            release.Set();
            pool.Stop();
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Worker_ContinuesAfterAHandlerThrows(int schedulers)
    {
        var pool = new TaskWorkerPool();
        using var completed = new ManualResetEventSlim(false);

        try
        {
            pool.Start(1, 2, schedulerThreadCount: schedulers);
            Assert.True(pool.AddTask(new ActionTask(1,
                () => throw new InvalidOperationException("forced"))));
            Assert.True(pool.AddTask(new ActionTask(1, completed.Set)));

            Assert.True(completed.Wait(TimeSpan.FromSeconds(2)));
            Assert.Equal(1, pool.ActiveThreadCount);
        }
        finally
        {
            pool.Stop();
        }
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(64, 0)]
    [InlineData(1, 1)]
    [InlineData(1, 3)]
    public void DifferentSessionsRunInParallelWhileEachSessionRemainsSequential(int shards, int schedulers)
    {
        var pool = new TaskWorkerPool();
        using var firstStarted = new ManualResetEventSlim(false);
        using var releaseFirst = new ManualResetEventSlim(false);
        using var secondCompleted = new ManualResetEventSlim(false);
        var sameSessionOrder = new List<int>();
        var orderGate = new object();

        try
        {
            pool.Start(2, 8, shards, schedulers);
            Assert.True(pool.AddTask(new ActionTask(1, () =>
            {
                firstStarted.Set();
                releaseFirst.Wait();
                lock (orderGate) sameSessionOrder.Add(1);
            })));
            Assert.True(firstStarted.Wait(TimeSpan.FromSeconds(2)));
            Assert.True(pool.AddTask(new ActionTask(1, () =>
            {
                lock (orderGate) sameSessionOrder.Add(2);
            })));
            Assert.True(pool.AddTask(new ActionTask(2, secondCompleted.Set)));

            Assert.True(secondCompleted.Wait(TimeSpan.FromSeconds(2)));
            releaseFirst.Set();
            Assert.True(SpinWait.SpinUntil(() => pool.GetMetrics().CompletedTasks == 3,
                TimeSpan.FromSeconds(2)));

            Assert.Equal(new[] { 1, 2 }, sameSessionOrder);
            Assert.Equal(0, pool.GetMetrics().QueuedTasks);
            Assert.Equal(0, pool.GetMetrics().ActiveTasks);
        }
        finally
        {
            releaseFirst.Set();
            pool.Stop();
        }
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(64, 0)]
    [InlineData(1, 1)]
    [InlineData(1, 3)]
    [InlineData(3, 0)]
    public void ConcurrentProducersRespectGlobalLimitAndRestart(int shards, int schedulers)
    {
        var pool = new TaskWorkerPool();
        using var release = new ManualResetEventSlim();
        using var active = new CountdownEvent(2);
        try
        {
            pool.Start(2, 8, shards, schedulers);
            foreach (long key in new[] { long.MinValue, -1L })
                Assert.True(pool.AddTask(new ActionTask(key, () => { active.Signal(); release.Wait(); })));
            Assert.True(active.Wait(TimeSpan.FromSeconds(5)));
            int accepted = 0;
            System.Threading.Tasks.Parallel.For(0, 256, key =>
            {
                if (pool.AddTask(new ActionTask(key, () => { })))
                    Interlocked.Increment(ref accepted);
            });
            Assert.Equal(16, accepted);
            Assert.Equal(16, pool.GetMetrics().QueuedTasks);
            Assert.Equal(240, pool.RejectedTaskCount);
            release.Set();
            Assert.True(SpinWait.SpinUntil(() => pool.GetMetrics().CompletedTasks == 18, 5000));
            Assert.Equal(0, pool.GetMetrics().ActiveSessionLanes);
            pool.Stop();
            Assert.False(pool.AddTask(new ActionTask(0, () => { })));
            pool.Start(1, 1, 2);
            Assert.True(pool.AddTask(new ActionTask(0, () => { })));
            Assert.True(SpinWait.SpinUntil(() => pool.GetMetrics().CompletedTasks == 1, 5000));
        }
        finally
        {
            release.Set();
            pool.Stop();
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void IndependentSchedulerDrainsAllSessionsInOrderOnStop(int schedulers)
    {
        var pool = new TaskWorkerPool();
        var counters = new int[32];
        int errors = 0;
        pool.Start(8, 1024, schedulerThreadCount: schedulers);
        try
        {
            System.Threading.Tasks.Parallel.For(0, counters.Length, key =>
            {
                for (int i = 0; i < 200; i++)
                {
                    int expected = i;
                    Assert.True(pool.AddTask(new ActionTask(key, () =>
                    {
                        if (Interlocked.Increment(ref counters[key]) != expected + 1)
                            Interlocked.Increment(ref errors);
                    })));
                }
            });
        }
        finally { pool.Stop(); }
        Assert.Equal(0, errors);
        Assert.All(counters, count => Assert.Equal(200, count));
        Assert.Equal(6400, pool.GetMetrics().CompletedTasks);
        Assert.Equal(0, pool.GetMetrics().ActiveSessionLanes);
        Assert.Equal(0, pool.ActiveThreadCount);
    }

    [Fact]
    public void SameSessionLimitDoesNotPreventOtherSessionsFromSubmitting()
    {
        var pool = new TaskWorkerPool();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var other = new ManualResetEventSlim();
        pool.Start(2, 1, schedulerThreadCount: 1);
        try
        {
            Assert.True(pool.AddTask(new ActionTask(1, () => { started.Set(); release.Wait(); })));
            Assert.True(started.Wait(5000));
            Assert.True(pool.AddTask(new ActionTask(1, () => { })));
            Assert.False(pool.AddTask(new ActionTask(1, () => { })));
            Assert.True(pool.AddTask(new ActionTask(2, other.Set)));
            Assert.True(other.Wait(5000));
        }
        finally
        {
            release.Set();
            pool.Stop();
        }
        Assert.Equal(3, pool.GetMetrics().CompletedTasks);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void WriteLimitIsSharedAcrossSchedulersAndDoesNotBlockUnrelatedReads(int reserved)
    {
        var pool = new TaskWorkerPool();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var read = new ManualResetEventSlim();
        var order = new List<int>();
        pool.Start(2 + reserved, schedulerThreadCount: 2, writeConcurrencyLimit: 1, writeOperations: new[] { "write" },
            lightTaskReservedWorkers: reserved, lightOperations: new[] { "heartbeat" });
        try
        {
            Assert.True(pool.AddTask(new ActionTask(1, () =>
            {
                started.Set();
                release.Wait();
                throw new InvalidOperationException("test failed write");
            }) { OperationName = "write" }));
            Assert.True(started.Wait(5000));
            Assert.True(pool.AddTask(new ActionTask(2, () => order.Add(1)) { OperationName = "write" }));
            Assert.True(SpinWait.SpinUntil(() => pool.DeferredWriteCount == 1, 5000));
            Assert.True(pool.AddTask(new ActionTask(2, () => order.Add(2))));
            Assert.True(pool.AddTask(new ActionTask(4, read.Set)));
            Assert.True(read.Wait(5000));
            Assert.Empty(order);
            Assert.Equal(2, pool.GetMetrics().QueuedTasks);
        }
        finally
        {
            release.Set();
            pool.Stop();
        }
        Assert.Equal(new[] { 1, 2 }, order);
        Assert.Equal(4, pool.GetMetrics().CompletedTasks);
        Assert.Equal(0, pool.GetMetrics().ActiveSessionLanes);
    }

    [Fact]
    public void LightHeadRunsDuringSaturationWithoutPassingAnEarlierSameSessionWrite()
    {
        var pool = new TaskWorkerPool();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var heartbeat = new ManualResetEventSlim();
        var order = new List<int>();
        pool.Start(2, schedulerThreadCount: 2, writeConcurrencyLimit: 1, writeOperations: new[] { "write" },
            lightTaskReservedWorkers: 1, lightOperations: new[] { "heartbeat" });
        try
        {
            Assert.True(pool.AddTask(new ActionTask(1, () => { started.Set(); release.Wait(); })));
            Assert.True(started.Wait(5000));
            Assert.True(pool.AddTask(new ActionTask(2, () => order.Add(1)) { OperationName = "write" }));
            Assert.True(SpinWait.SpinUntil(() => pool.DeferredWriteCount == 1, 5000));
            Assert.True(pool.AddTask(new ActionTask(2, () => order.Add(2)) { OperationName = "heartbeat" }));
            Assert.True(pool.AddTask(new ActionTask(4, heartbeat.Set) { OperationName = "heartbeat" }));
            Assert.True(heartbeat.Wait(5000));
            Assert.Empty(order);
        }
        finally { release.Set(); pool.Stop(); }
        Assert.Equal(new[] { 1, 2 }, order);
        Assert.Equal(4, pool.GetMetrics().CompletedTasks);
    }

    [Fact]
    public void OlderEligibleWritePrecedesNewReadsWhileHeartbeatKeepsItsSlot()
    {
        var pool = new TaskWorkerPool();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var heartbeat = new ManualResetEventSlim();
        var order = new List<string>();
        pool.Start(2, schedulerThreadCount: 1, writeConcurrencyLimit: 1, writeOperations: new[] { "write" },
            lightTaskReservedWorkers: 1, lightOperations: new[] { "heartbeat" });
        try
        {
            Assert.True(pool.AddTask(new ActionTask(1, () => { started.Set(); release.Wait(); })));
            Assert.True(started.Wait(5000));
            Assert.True(pool.AddTask(new ActionTask(2, () => order.Add("write")) { OperationName = "write" }));
            Assert.True(pool.AddTask(new ActionTask(3, () => order.Add("read")) { OperationName = "read" }));
            Assert.True(pool.AddTask(new ActionTask(4, heartbeat.Set) { OperationName = "heartbeat" }));
            Assert.True(heartbeat.Wait(5000));
            Assert.Empty(order);
        }
        finally { release.Set(); pool.Stop(); }
        Assert.Equal(new[] { "write", "read" }, order);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void QuickQueriesShareRegularSlotsWithoutStarvingWritesOrBypassingSessionOrder(int writeLimit)
    {
        var pool = new TaskWorkerPool();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var heartbeat = new ManualResetEventSlim();
        var order = new List<string>();
        pool.Start(2, schedulerThreadCount: 1, writeConcurrencyLimit: writeLimit, writeOperations: new[] { "write" },
            lightTaskReservedWorkers: 1, lightOperations: new[] { "heartbeat" }, quickQueries: new[] { "query" });
        try
        {
            Assert.True(pool.AddTask(new ActionTask(1, () => { started.Set(); release.Wait(); })));
            Assert.True(started.Wait(5000));
            Assert.True(pool.AddTask(new ActionTask(2, () => order.Add("write")) { OperationName = "write" }));
            Assert.True(pool.AddTask(new ActionTask(2, () => order.Add("same")) { OperationName = "query" }));
            for (int i = 3; i <= 7; i++)
                Assert.True(pool.AddTask(new ActionTask(i, () => order.Add("query")) { OperationName = "query" }));
            // One scheduler processes these submissions in order. Only the reserved slot is free.
            Assert.True(pool.AddTask(new ActionTask(8, heartbeat.Set) { OperationName = "heartbeat" }));
            Assert.True(heartbeat.Wait(5000));
            Assert.Empty(order);
        }
        finally { release.Set(); pool.Stop(); }
        Assert.Equal(new[] { "query", "query", "query", "write", "query", "query", "same" }, order);
    }

    [Fact]
    public void InvalidLightReservationCannotBlockAllRegularTasks()
    {
        var pool = new TaskWorkerPool();
        Assert.Throws<ArgumentOutOfRangeException>(() => pool.Start(2, lightTaskReservedWorkers: 2));
        Assert.Throws<ArgumentException>(() => pool.Start(2, lightTaskReservedWorkers: 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void WriteLimitDrainsAcrossShardsAndPreservesCapacity(int reserved)
    {
        var pool = new TaskWorkerPool();
        int active = 0, violations = 0;
        pool.Start(8, schedulerThreadCount: 3, writeConcurrencyLimit: 2, writeOperations: new[] { "write" },
            lightTaskReservedWorkers: reserved, lightOperations: new[] { "heartbeat" });
        try
        {
            for (int i = 0; i < 500; i++)
                Assert.True(pool.AddTask(new ActionTask(i % 25, () =>
                {
                    if (Interlocked.Increment(ref active) > 2) Interlocked.Increment(ref violations);
                    Thread.SpinWait(4000);
                    Interlocked.Decrement(ref active);
                }) { OperationName = "write" }));
        }
        finally { pool.Stop(); }
        Assert.Equal(0, violations);
        Assert.Equal(500, pool.GetMetrics().CompletedTasks);
        Assert.Equal(0, pool.GetMetrics().QueuedTasks);
    }

    [Fact]
    public void InvalidWriteLimitsAreRejectedBeforeStartup()
    {
        var pool = new TaskWorkerPool();
        Assert.Throws<ArgumentOutOfRangeException>(() => pool.Start(2, schedulerThreadCount: 1, writeConcurrencyLimit: 3));
        Assert.Throws<ArgumentException>(() => pool.Start(2, writeConcurrencyLimit: 1, writeOperations: new[] { "write" }));
        Assert.Throws<ArgumentException>(() => pool.Start(2, schedulerThreadCount: 1, writeConcurrencyLimit: 1));
    }

    private sealed class ActionTask : AbstractDistributeTask
    {
        private readonly Action action;

        internal ActionTask(long key, Action action)
        {
            distributeKey = key;
            this.action = action;
        }

        public override void DoAction() => action();
    }
}
