using Framework.Core.task;
using System.Collections.Generic;
using System.Threading;

namespace GameServerTests.Concurrency;

public sealed class TaskWorkerPoolTests
{
    [Fact]
    public void AddTask_RejectsWhenTheSelectedWorkerQueueIsFull()
    {
        var pool = new TaskWorkerPool();
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        using var queuedCompleted = new ManualResetEventSlim(false);

        try
        {
            pool.Start(1, 1);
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

    [Fact]
    public void Worker_ContinuesAfterAHandlerThrows()
    {
        var pool = new TaskWorkerPool();
        using var completed = new ManualResetEventSlim(false);

        try
        {
            pool.Start(1, 2);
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
    [InlineData(1)]
    [InlineData(64)]
    public void DifferentSessionsRunInParallelWhileEachSessionRemainsSequential(int shards)
    {
        var pool = new TaskWorkerPool();
        using var firstStarted = new ManualResetEventSlim(false);
        using var releaseFirst = new ManualResetEventSlim(false);
        using var secondCompleted = new ManualResetEventSlim(false);
        var sameSessionOrder = new List<int>();
        var orderGate = new object();

        try
        {
            pool.Start(2, 8, shards);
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
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(64)]
    public void ConcurrentProducersRespectGlobalLimitAndRestart(int shards)
    {
        var pool = new TaskWorkerPool();
        using var release = new ManualResetEventSlim();
        using var active = new CountdownEvent(2);
        try
        {
            pool.Start(2, 8, shards);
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
