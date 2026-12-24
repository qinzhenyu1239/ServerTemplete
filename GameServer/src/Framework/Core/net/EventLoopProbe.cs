using System;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Linq;
using System.Threading;
using DotNetty.Common.Concurrency;

namespace Framework.Core.Net;

[EventSource(Name = "GameServer-NetworkLoops")]
internal sealed class NetworkLoopEvents : EventSource
{
    internal static readonly NetworkLoopEvents Log = new();

    [Event(1)]
    public void Dispatch(long loop, long posted, long executed) => WriteEvent(1, loop, posted, executed);

    [Event(2)]
    public void Tick(long previous, long current) => WriteEvent(2, previous, current);
}

// An external EventPipe listener enables sampling. Keep at most one callback queued per loop.
internal sealed class EventLoopProbe : IDisposable
{
    private readonly object gate = new();
    private readonly Slot[] slots;
    private Timer timer;
    private long previous;
    private bool disposed;

    internal EventLoopProbe(IEventExecutorGroup group)
    {
        slots = group.Items.Select((loop, index) => new Slot(loop, index)).ToArray();
        NetworkLoopEvents.Log.EventCommandExecuted += Update;
        Update(null, null);
    }

    private void Update(object sender, EventCommandEventArgs args)
    {
        lock (gate)
        {
            if (disposed) return;
            if (NetworkLoopEvents.Log.IsEnabled())
                timer ??= new Timer(Sample, null, 50, 50);
            else
                Stop();
        }
    }

    private void Sample(object state)
    {
        lock (gate)
        {
            if (timer == null) return;
            long now = Stopwatch.GetTimestamp();
            NetworkLoopEvents.Log.Tick(previous, now);
            previous = now;
            foreach (Slot slot in slots) slot.Post();
        }
    }

    private void Stop()
    {
        timer?.Dispose();
        timer = null;
        previous = 0;
    }

    public void Dispose()
    {
        NetworkLoopEvents.Log.EventCommandExecuted -= Update;
        lock (gate)
        {
            disposed = true;
            Stop();
        }
    }

    private sealed class Slot(IEventExecutor loop, int index) : IRunnable
    {
        private long posted;

        internal void Post()
        {
            if (loop.IsShuttingDown || Interlocked.CompareExchange(ref posted, Stopwatch.GetTimestamp(), 0) != 0)
                return;
            try { loop.Execute(this); }
            catch (RejectedExecutionException) { Interlocked.Exchange(ref posted, 0); }
        }

        public void Run()
        {
            long now = Stopwatch.GetTimestamp();
            long start = Interlocked.Exchange(ref posted, 0);
            NetworkLoopEvents.Log.Dispatch(index, start, now);
        }
    }
}
