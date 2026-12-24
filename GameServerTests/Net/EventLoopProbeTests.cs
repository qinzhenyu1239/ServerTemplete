using System.Diagnostics.Tracing;
using DotNetty.Transport.Channels;
using Framework.Core.Net;

namespace GameServerTests.Net;

public sealed class EventLoopProbeTests
{
    [Fact]
    public async Task ListenerCanAttachToRunningGroupAndMeasureAStalledLoop()
    {
        var group = new MultithreadEventLoopGroup(1);
        using var probe = new EventLoopProbe(group);
        using var listener = new ProbeListener();
        using var release = new ManualResetEventSlim();
        try
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            group.GetNext().Execute(() =>
            {
                entered.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(10));
            });
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            listener.EnableEvents(NetworkLoopEvents.Log, EventLevel.Informational);
            await listener.Tick.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.Delay(150);
            release.Set();
            var (posted, executed) = await listener.Dispatch.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(posted, executed).TotalMilliseconds >= 90);
            listener.DisableEvents(NetworkLoopEvents.Log);
        }
        finally
        {
            release.Set();
            probe.Dispose();
            await group.ShutdownGracefullyAsync(TimeSpan.Zero, TimeSpan.FromSeconds(2));
        }
    }

    private sealed class ProbeListener : EventListener
    {
        internal readonly TaskCompletionSource Tick = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<(long, long)> Dispatch = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.EventId == 2 && (long)e.Payload![0]! > 0) Tick.TrySetResult();
            if (e.EventId == 1) Dispatch.TrySetResult(((long)e.Payload![1]!, (long)e.Payload[2]!));
        }
    }
}
