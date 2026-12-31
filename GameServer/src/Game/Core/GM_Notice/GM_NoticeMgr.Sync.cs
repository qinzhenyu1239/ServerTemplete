using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Row = Game.Datas.DBEntities.Notice;

namespace Game.Core.GM_Notice;

internal sealed partial class GM_NoticeMgr
{
    private sealed class Delivery
    {
        public NoticeList Target;
        public long Ack, LastAckMs;
        public int Attempts;
        public string LastError = "";
        public string State = "pending";
        public CancellationTokenSource Round;
    }

    private readonly object gate = new();
    private readonly TimeProvider clock;
    private readonly Func<int, ServerNoticeChange, CancellationToken, Task<bool>> send;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<int, Delivery> deliveries = new();
    private readonly HashSet<Task> sends = new();
    private IReadOnlyDictionary<int, string> zones;
    private NoticeList login;
    private volatile bool ready, stopping;
    private ITimer boundary;
    private Task initialization = Task.CompletedTask;
    internal string Epoch { get; } = Guid.NewGuid().ToString("N");
    private static readonly int[] Backoff = [0, 1, 3, 10];

    internal void Start(IReadOnlyDictionary<int, string> servers)
    {
        zones = servers;
        boundary = clock.CreateTimer(_ => OnBoundary(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        initialization = Task.Run(async () =>
        {
            foreach (int seconds in Backoff)
            {
                if (seconds != 0) await Task.Delay(TimeSpan.FromSeconds(seconds), clock, lifetime.Token);
                if (stopping) return;
                try
                {
                    lock (writeLock)
                    {
                        if (stopping) return;
                        using var db = open();
                        var now = clock.GetUtcNow().UtcDateTime;
                        var rows = db.Queryable<Row>().Where(x => x.Status == 1 && (x.EndUtc == null || x.EndUtc > now)).ToList();
                        published.Clear();
                        foreach (var row in rows)
                        {
                            try { published.Add(row.Id, NoticeEntry.From(row)); }
                            catch (Exception ex) when (ex is JsonException or NoticeException)
                            { Log.Error("Skipping invalid notice {0}", row.Id); }
                        }
                        Rebuild();
                        Log.Info("ServerZone notice service ready, {0} active/scheduled.", published.Count);
                        return;
                    }
                }
                catch (Exception e) { Log.Warn("Cannot load global notices: {0}", e.GetType().Name); }
            }
        });
    }

    internal async Task StopAsync()
    {
        stopping = true;
        lifetime.Cancel();
        if (boundary != null) await boundary.DisposeAsync();
        try { await initialization; } catch (OperationCanceledException) { }
        Task[] pending;
        lock (writeLock)
        lock (gate) pending = sends.ToArray();
        await Task.WhenAll(pending);
    }

    private void OnBoundary()
    {
        lock (writeLock)
        {
            if (stopping) return;
            try { Rebuild(); }
            catch (Exception ex) { Log.Error(ex, "Notice boundary failed"); }
        }
    }

    // Called by a committed write, startup or one scheduled boundary. Diffing the complete
    // views includes both old and new recipients when the scope shrinks or changes.
    private int Rebuild()
    {
        var now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        foreach (var item in published.Values.Where(x => x.End != 0 && x.End <= now).ToArray())
            published.Remove(item.Record.Id);
        var items = published.Values.Where(n => n.Visible(now))
            .OrderByDescending(n => n.Record.SortOrder).ThenByDescending(n => n.Start).ThenByDescending(n => n.Record.Id).ToArray();
        var next = published.Values.Select(x => x.Start > now ? x.Start : x.End)
            .Where(t => t > now).DefaultIfEmpty(0).Min();
        int changed = 0;
        lock (gate)
        {
            if (stopping) return 0;
            var visible = items.Where(n => n.Record.ShowBeforeLogin).ToArray();
            if (login == null || !login.Items.SequenceEqual(visible)) login = new((login?.Version ?? 0) + 1, visible);
            foreach (int id in zones.Keys)
            {
                var forServer = items.Where(n => n.Targets(id)).ToArray();
                if (!deliveries.TryGetValue(id, out var d)) deliveries.Add(id, d = new());
                if (d.Target != null && d.Target.Items.SequenceEqual(forServer)) continue;
                d.Target = new((d.Target?.Version ?? 0) + 1, forServer);
                d.Attempts = 0;
                Begin(id, d, false);
                changed++;
            }
            ready = true;
        }
        if (!stopping) boundary.Change(next == 0 ? Timeout.InfiniteTimeSpan :
            TimeSpan.FromMilliseconds(Math.Clamp(next - clock.GetUtcNow().ToUnixTimeMilliseconds(), 1, 4294967294)),
            Timeout.InfiniteTimeSpan);
        return changed;
    }

    internal NoticeSlice Read(int id, NoticePull request)
    {
        NoticeList list;
        lock (gate)
        {
            if (!ready || stopping) throw new NoticeException("NOT_READY", -503);
            list = id == 0 ? login : deliveries.TryGetValue(id, out var delivery)
                ? delivery.Target : throw new NoticeException("INVALID_SCOPE");
        }
        int offset = 0;
        if (!string.IsNullOrEmpty(request.Cursor))
        {
            if (request.Version != list.Version || !request.Cursor.StartsWith(Epoch + ".", StringComparison.Ordinal)
                || id > 0 && request.Epoch != Epoch) throw new NoticeException("VERSION_CHANGED", -409);
            if (!int.TryParse(request.Cursor.AsSpan(Epoch.Length + 1), out offset) || offset < 0 || offset >= list.Items.Length)
                throw new NoticeException("INVALID_CURSOR");
        }
        var items = new List<NoticeEntry>();
        long now = clock.GetUtcNow().ToUnixTimeMilliseconds();
        int bytes = 512;
        while (offset < list.Items.Length)
        {
            var item = list.Items[offset];
            if (item.Visible(now))
            {
                int cost = JsonSerializer.SerializeToUtf8Bytes(item.ForGame(), NoticeJson.Options).Length + 32;
                if (bytes + cost > 40960 && items.Count > 0) break;
                bytes += cost;
                items.Add(item);
            }
            offset++;
        }
        return new(Epoch, list.Version, now, items.ToArray(), offset < list.Items.Length ? $"{Epoch}.{offset}" : "");
    }

    internal void Ack(int id, string epoch, long version)
    {
        lock (gate)
        {
            if (epoch != Epoch || !deliveries.TryGetValue(id, out var d) || version != d.Target.Version)
                throw new NoticeException("VERSION_CHANGED", -409);
            d.Ack = version;
            d.LastAckMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
            d.State = "confirmed";
            d.LastError = "";
            d.Round?.Cancel();
        }
    }

    internal NoticePage<NoticeSyncInfo> Progress(NoticeCommand request)
    {
        lock (gate)
        {
            if (!ready) throw new NoticeException("NOT_READY", -503);
            int after = 0;
            if (!string.IsNullOrEmpty(request.Cursor) && (!int.TryParse(request.Cursor, out after) || after < 0))
                throw new NoticeException("INVALID_CURSOR");
            var result = deliveries.Where(x => x.Key > after && (!(request.ServerId > 0) || x.Key == request.ServerId))
                .OrderBy(x => x.Key).Take(101).Select(x => new NoticeSyncInfo(x.Key, x.Value.Target.Version, x.Value.Ack,
                    x.Value.Attempts, x.Value.LastError, x.Value.State, x.Value.LastAckMs)).ToList();
            var next = result.Count > 100 ? result[99].ServerId.ToString() : "";
            return new(result.Take(100).ToArray(), next);
        }
    }

    internal void Retry(NoticeCommand request)
    {
        lock (gate)
        {
            if (stopping || request.Epoch != Epoch || request.ServerId is not int id ||
                !deliveries.TryGetValue(id, out var d) || d.Target.Version != request.ExpectedTargetVersion || d.State != "failed")
                throw new NoticeException("VERSION_CHANGED", -409);
            Begin(id, d, true);
        }
    }

    private void Begin(int id, Delivery d, bool manual)
    {
        d.Round?.Cancel();
        d.State = "pending";
        d.LastError = "";
        var cts = d.Round = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var version = d.Target.Version;
        var task = Task.Run(() => DeliverAsync(id, version, d, manual, cts));
        sends.Add(task);
        _ = task.ContinueWith(done =>
        {
            lock (gate)
            {
                sends.Remove(done);
                if (ReferenceEquals(cts, d.Round)) d.Round = null;
                cts.Dispose();
            }
            if (done.IsFaulted) Log.Error(done.Exception, "Notice delivery failed");
        }, TaskScheduler.Default);
    }

    private async Task DeliverAsync(int id, long version, Delivery d, bool manual, CancellationTokenSource round)
    {
        var ct = round.Token;
        try
        {
            for (int i = 0; i < (manual ? 1 : Backoff.Length); i++)
            {
                if (i > 0) await Task.Delay(TimeSpan.FromSeconds(Backoff[i]), clock, ct);
                lock (gate)
                {
                    if (ct.IsCancellationRequested || !ReferenceEquals(round, d.Round)) return;
                    if (!manual) d.Attempts++;
                }
                string error;
                try
                {
                    bool accepted = await send(id, new(Epoch, version, Guid.NewGuid().ToString("N")), ct);
                    // HTTP success only means accepted. A separate ACK after the last page cancels this wait.
                    if (accepted) await Task.Delay(TimeSpan.FromSeconds(8), clock, ct);
                    error = accepted ? "ACK_TIMEOUT" : "REJECTED";
                }
                catch (Exception ex) when (!ct.IsCancellationRequested) { error = ex.GetType().Name; }
                lock (gate)
                {
                    if (ct.IsCancellationRequested || !ReferenceEquals(round, d.Round)) return;
                    d.LastError = error;
                    if (manual || i == Backoff.Length - 1)
                    {
                        d.State = "failed";
                        Log.Warn("Notice update unconfirmed, server={0} version={1} error={2}", id, version, error);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task<bool> NotifyAsync(int id, ServerNoticeChange change, CancellationToken ct)
    {
        var reply = await GM_ServerNoticeMgr.SendSyncAsync<ServerNoticeAck>(zones[id], "NoticeChanged", id, change, ct);
        return reply.Code == 1;
    }
}
