using System;
using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Threading;

// Link this source into the load client. Only one work item can be outstanding.
[EventSource(Name = "LoadClient-ThreadPool")]
internal sealed class ClientThreadPoolProbe : EventSource
{
    private readonly ManualResetEventSlim stop = new();
    private readonly Thread thread;
    private long posted;

    internal ClientThreadPoolProbe()
    {
        thread = new Thread(Sample) { IsBackground = true, Name = "Load client scheduling probe" };
        thread.Start();
    }

    [Event(1)]
    public void Dispatch(long worker, long start, long end) => WriteEvent(1, worker, start, end);

    [Event(2)]
    public void Tick(long previous, long current) => WriteEvent(2, previous, current);

    [NonEvent]
    private void Sample()
    {
        long previous = 0;
        while (!stop.Wait(20))
        {
            if (!IsEnabled()) { previous = 0; continue; }
            long now = Stopwatch.GetTimestamp();
            Tick(previous, now);
            previous = now;
            if (Interlocked.CompareExchange(ref posted, now, 0) != 0) continue;
            ThreadPool.UnsafeQueueUserWorkItem(static probe =>
            {
                long end = Stopwatch.GetTimestamp();
                long start = Interlocked.Exchange(ref probe.posted, 0);
                probe.Dispatch(Environment.CurrentManagedThreadId, start, end);
            }, this, preferLocal: false);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && thread.IsAlive)
        {
            stop.Set();
            thread.Join();
            stop.Dispose();
        }
        base.Dispose(disposing);
    }
}
