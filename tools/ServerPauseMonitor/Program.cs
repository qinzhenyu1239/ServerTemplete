using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Globalization;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Parsers;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
bool clientMode = args.FirstOrDefault() == "--client";
if (clientMode) args = args[1..];
if (args.Length < 3 || !int.TryParse(args[0], out int pid) || !int.TryParse(args[1], out int seconds) || seconds < 1)
{
    Console.Error.WriteLine("ServerPauseMonitor [--client] <pid> <seconds> <new-directory> [additionalPid ...]");
    return 2;
}

var processes = args.Skip(3).Select(int.Parse).Prepend(pid).Distinct().Select(Process.GetProcessById).ToArray();
var root = Directory.CreateDirectory(args[2]).FullName;
StreamWriter Csv(string file, string header)
{
    var writer = new StreamWriter(File.Open(Path.Combine(root, file), FileMode.CreateNew, FileAccess.Write, FileShare.Read));
    writer.WriteLine(header);
    return writer;
}

using var gc = Csv("collections.csv", "startTicks,number,generation,reason,type");
using var pauses = Csv("pauses.csv", "startTicks,suspendedTicks,restartingTicks,endTicks,pauseMs,suspendReason,number,generation,gcReason,type");
using var loops = Csv("loops.csv", "startTicks,endTicks,loop,delayMs");
using var cpu = Csv("cpu.csv", "startTicks,endTicks,pid,cpuMs,hostPercent,workingSetBytes");
long origin = Stopwatch.GetTimestamp();
File.WriteAllText(Path.Combine(root, "clock.txt"),
    $"{origin} {DateTime.UtcNow:O} {Stopwatch.Frequency} {Environment.ProcessorCount} {pid}");
double Ms(long ticks) => ticks * 1000d / Stopwatch.Frequency;

var providers = new[]
{
    new EventPipeProvider("Microsoft-Windows-DotNETRuntime", EventLevel.Informational,
        (long)ClrTraceEventParser.Keywords.GC),
    new EventPipeProvider(clientMode ? "LoadClient-ThreadPool" : "GameServer-NetworkLoops", EventLevel.Informational)
};
using var session = new DiagnosticsClient(pid).StartEventPipeSession(providers, requestRundown: false, circularBufferMB: 32);
using var source = new EventPipeEventSource(session.EventStream);
long start = 0, suspended = 0, restarting = 0;
string reason = "";
string? collection = null;
int ticks = 0, dispatches = 0;
// Keep raw QPC ticks to join with the game's Stopwatch request timestamps across processes.
#pragma warning disable CS0618
source.Clr.GCSuspendEEStart += e =>
{
    start = e.TimeStampQPC;
    suspended = restarting = 0;
    reason = e.Reason.ToString();
    collection = null;
};
source.Clr.GCSuspendEEStop += e => suspended = e.TimeStampQPC;
source.Clr.GCRestartEEStart += e => restarting = e.TimeStampQPC;
source.Clr.GCStart += e =>
{
    var fields = $"{e.Count},{e.Depth},{e.Reason},{e.Type}";
    gc.WriteLine($"{e.TimeStampQPC},{fields}");
    // A background collection may span many pauses. Only label a start observed in this pause.
    if (start != 0) collection = fields;
};
source.Clr.GCRestartEEStop += e =>
{
    if (start == 0) return;
    long end = e.TimeStampQPC;
    pauses.WriteLine($"{start},{suspended},{restarting},{end},{Ms(end - start):F3},{reason},{collection ?? ",,,"}");
    start = 0;
};
#pragma warning restore CS0618
source.Dynamic.All += e =>
{
    if (e.ProviderName != providers[1].Name) return;
    int id = (int)e.ID;
    if (id is not (1 or 2)) return;
    long loop = id == 1 ? Convert.ToInt64(e.PayloadValue(0)) : -1;
    long a = Convert.ToInt64(e.PayloadValue(id == 1 ? 1 : 0));
    long b = Convert.ToInt64(e.PayloadValue(id == 1 ? 2 : 1));
    if (id == 1) dispatches++; else ticks++;
    if (a == 0) return;
    double delay = Ms(b - a);
    loops.WriteLine($"{a},{b},{loop},{delay:F3}");
};

var reader = Task.Run(() => source.Process());
using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
var last = new Dictionary<int, (long At, TimeSpan Cpu)>();
try
{
    while (!reader.IsCompleted && !stop.IsCancellationRequested && !File.Exists(Path.Combine(root, "stop")))
    {
        foreach (var process in processes)
        {
            try
            {
                if (process.HasExited) continue;
                process.Refresh();
                var used = process.TotalProcessorTime;
                long now = Stopwatch.GetTimestamp();
                if (last.TryGetValue(process.Id, out var prev) && now > prev.At)
                {
                    double delta = (used - prev.Cpu).TotalMilliseconds;
                    double pct = 100 * delta / Ms(now - prev.At) / Environment.ProcessorCount;
                    cpu.WriteLine($"{prev.At},{now},{process.Id},{delta:F3},{pct:F2},{process.WorkingSet64}");
                }
                last[process.Id] = (now, used);
            }
            catch (InvalidOperationException) when (process.HasExited) { }
        }
        await Task.Delay(200);
    }
}
finally
{
    foreach (var process in processes) process.Dispose();
    if (!reader.IsCompleted) session.Stop();
}
await reader;
Console.WriteLine($"lost={source.EventsLost} ticks={ticks} dispatches={dispatches}");
return source.EventsLost == 0 && ticks > 0 && dispatches > 0 ? 0 : 1;
