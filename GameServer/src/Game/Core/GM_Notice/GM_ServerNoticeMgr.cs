using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Framework.Core.Net;
using Framework.Core.Serializer;
using Game.Core.GM_OnlineTime;
using Game.Core.GM_Reconnect;
using Game.Datas.Messages;

namespace Game.Core.GM_Notice;

// A single service for the local Game. No player or announcement database access.
internal sealed class GM_ServerNoticeMgr
{
    private static readonly NLog.Logger Log = NLog.LogManager.GetCurrentClassLogger();
    private static readonly int[] StartupDelays = [0, 1, 3, 10];
    private static readonly HttpClient InternalHttpClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(4), MaxResponseContentBufferSize = 65536
    };
    private static readonly string SyncSecret = Environment.GetEnvironmentVariable("ZOMBIE_NOTICE_SYNC_SECRET")
        ?? ConfigurationManager.AppSettings["NoticeSyncSecret"] ?? "";
    private static readonly HttpAdminAuth SyncAuth = new(SyncSecret, TimeProvider.System);

    private sealed record Subscription(long PlayerId, string AuthSessionId, long SinceMs);
    private readonly ConditionalWeakTable<IdSession, Subscription> subscriptions = new();
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Func<string, long, string, CancellationToken, Task<ServerNoticePage>> fetch;
    private readonly Func<string, long, CancellationToken, Task<ServerNoticeAck>> acknowledge;
    private ServerNoticeSnapshot current;
    private ServerNoticeChange pending;
    private Task worker;
    private Task startup = Task.CompletedTask;
    private bool stopping;
    private long nextColdRead;

    internal int ServerId { get; }
    internal ServerNoticeSnapshot Current => Volatile.Read(ref current);

    internal GM_ServerNoticeMgr(int serverId, string zoneUrl) : this(serverId,
        (epoch, version, cursor, ct) => SendSyncAsync<ServerNoticePage>(zoneUrl,
            "GetServerNotice", serverId, new { epoch, version, cursor }, ct),
        (epoch, appliedVersion, ct) => SendSyncAsync<ServerNoticeAck>(zoneUrl,
            "AckServerNotice", serverId, new { epoch, appliedVersion }, ct))
    {
    }

    internal GM_ServerNoticeMgr(int serverId,
        Func<string, long, string, CancellationToken, Task<ServerNoticePage>> fetch,
        Func<string, long, CancellationToken, Task<ServerNoticeAck>> acknowledge)
    {
        ServerId = serverId;
        this.fetch = fetch;
        this.acknowledge = acknowledge;
    }

    // Game and ServerZone sign sync requests with a key independent of the admin API.
    internal static bool VerifySync(string action, int serverId, string payload, long timestamp, string nonce, string signature) =>
        SyncAuth.Verify(action, FormattableString.Invariant($"{serverId}\n{payload}"), timestamp, nonce, signature);

    internal static async Task<T> SendSyncAsync<T>(string baseUrl, string action, int serverId, object body, CancellationToken ct)
    {
        if (Encoding.UTF8.GetByteCount(SyncSecret) < 32)
            throw new ConfigurationErrorsException("NoticeSyncSecret requires at least 32 bytes.");
        var endpoint = new Uri(baseUrl.TrimEnd('/') + "/Internal/" + action, UriKind.Absolute);
        var request = new ReqNoticeHttp
        {
            serverId = serverId,
            payload = JsonSerializer.Serialize(body, NoticeJson.Options),
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            nonce = Guid.NewGuid().ToString("N")
        };
        var signed = FormattableString.Invariant($"{action}\n{serverId}\n{request.payload}\n{request.timestamp}\n{request.nonce}");
        request.signature = Convert.ToBase64String(HMACSHA256.HashData(Encoding.UTF8.GetBytes(SyncSecret), Encoding.UTF8.GetBytes(signed)));
        var packet = MessagePusher.PackMessage(request, 0) ?? throw new InvalidOperationException("Notice packet encoding failed.");
        var text = Convert.ToBase64String(packet);
        if (text.Length > 65536) throw new ArgumentException("Notice request is too large.");
        using var content = new StringContent(text, Encoding.UTF8, "text/plain");
        using var response = await InternalHttpClient.PostAsync(endpoint, content, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var data = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(data, NoticeJson.Options) ?? throw new JsonException("Empty notice response.");
    }

    internal void Start() => startup = InitializeAsync(lifetime.Token);

    private async Task InitializeAsync(CancellationToken ct)
    {
        foreach (int seconds in StartupDelays)
        {
            if (Current != null) break;
            if (seconds > 0) await Task.Delay(TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false);
            if (Current == null) await RefreshAsync().ConfigureAwait(false);
        }
    }

    internal async Task StopAsync()
    {
        Task running;
        lock (gate)
        {
            if (stopping) return;
            stopping = true;
            running = worker ?? Task.CompletedTask;
        }
        lifetime.Cancel();
        try { await Task.WhenAll(startup, running).ConfigureAwait(false); }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { lifetime.Dispose(); }
    }

    private static Subscription Subscribe(IdSession session) =>
        new(session.playerId, session.authSessionId, GM_OnlineTimeMgr.Instance.SessionStartedMs(session)
            ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

    internal ServerNoticeRead SubscribeAndRead(IdSession session)
    {
        // Register before taking the snapshot so a concurrent publication cannot be missed.
        var subscription = subscriptions.GetValue(session, Subscribe);
        if (subscription.PlayerId != session.playerId || subscription.AuthSessionId != session.authSessionId)
        {
            subscription = Subscribe(session);
            subscriptions.AddOrUpdate(session, subscription);
        }
        var snapshot = Current;
        if (snapshot == null && startup.IsCompleted)
        {
            // A crowd of players opening the panel during an outage must not fan out to ServerZone.
            lock (gate)
                if (Current == null && Environment.TickCount64 >= nextColdRead)
                {
                    nextColdRead = Environment.TickCount64 + 1000;
                    _ = RefreshAsync();
                }
        }
        return new(snapshot, subscription.SinceMs);
    }

    // Readers on a cold cache share one request. Only a change notification can queue a follow-up.
    internal Task RefreshAsync(ServerNoticeChange change = null)
    {
        lock (gate)
        {
            if (stopping) return Task.CompletedTask;
            if (change != null)
            {
                if (pending == null) pending = change;
                else if (pending.Epoch != change.Epoch)
                    pending = new("", 0, ""); // Epochs are unordered. Force a fresh authoritative pull.
                else if (pending.TargetVersion < change.TargetVersion) pending = change;
            }
            return worker ??= Task.Run(() => DrainAsync(lifetime.Token));
        }
    }

    private async Task DrainAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            ServerNoticeChange change;
            lock (gate)
            {
                change = pending;
                pending = null;
            }
            try
            {
                ServerNoticeSnapshot snapshot = Current;
                if (snapshot?.Covers(change) != true)
                {
                    var fetched = await FetchAsync(ct).ConfigureAwait(false);
                    lock (gate)
                    {
                        if (stopping) return;
                        if (pending != null && !fetched.Covers(pending))
                        {
                            // A late notification from the previous epoch cannot pick which
                            // version to install. Read the current head from Zone again.
                            if (pending.Epoch != fetched.Epoch) pending = null;
                            continue;
                        }
                        pending = null;
                        if (snapshot?.Epoch == fetched.Epoch && fetched.SourceVersion < snapshot.SourceVersion ||
                            change?.Epoch == fetched.Epoch && fetched.SourceVersion < change.TargetVersion)
                            throw new InvalidDataException("Obsolete announcement snapshot.");
                        Volatile.Write(ref current, fetched);
                    }
                    if (snapshot?.Version != fetched.Version) Broadcast(fetched.Version);
                    snapshot = fetched;
                }
                var ack = await acknowledge(snapshot.Epoch, snapshot.SourceVersion, ct).ConfigureAwait(false);
                if (ack?.Code != 1) throw new InvalidDataException($"Announcement ACK rejected ({ack?.Code}).");
                lock (gate)
                    if (snapshot.Covers(pending)) pending = null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                Log.Warn("Announcement refresh failed for server {0}: {1}", ServerId, e.GetType().Name);
            }
            lock (gate)
            {
                if (!stopping && pending != null) continue;
                worker = null;
                return;
            }
        }
    }

    private async Task<ServerNoticeSnapshot> FetchAsync(CancellationToken ct)
    {
        // A version change halfway through paging invalidates all staged items. Restart once.
        for (int pass = 0; pass < 2; pass++)
        {
            var items = new List<ServerNoticeData>();
            var ids = new HashSet<long>();
            var cursors = new HashSet<string>(StringComparer.Ordinal);
            string epoch = "", cursor = "";
            long version = 0;
            while (true)
            {
                var page = await fetch(epoch, version, cursor, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (page?.Code == -409) break;
                if (page?.Code != 1 || page.ServerId != ServerId || page.Items == null ||
                    string.IsNullOrWhiteSpace(page.Epoch) || page.Version < 1)
                    throw new InvalidDataException($"Invalid announcement page ({page?.Code}).");
                if (version > 0 && (page.Epoch != epoch || page.Version != version)) break;
                epoch = page.Epoch;
                version = page.Version;
                foreach (var item in page.Items)
                {
                    if (item == null || item.Id <= 0 || !ids.Add(item.Id) || !NoticeEntry.ValidBlocks(item.Blocks))
                        throw new InvalidDataException("Invalid announcement entry.");
                    items.Add(item);
                }
                cursor = page.NextCursor;
                if (string.IsNullOrEmpty(cursor))
                {
                    var old = Current;
                    bool same = old?.Items.Length == items.Count;
                    for (int i = 0; same && i < items.Count; i++)
                        same = old.Items[i].SameContent(items[i]);
                    return new(epoch, version, same ? old.Version : (old?.Version ?? 0) + 1,
                        same ? old.Items : items.ToArray());
                }
                if (page.Items.Length == 0 || !cursors.Add(cursor))
                    throw new InvalidDataException("Announcement pagination did not advance.");
            }
        }
        throw new InvalidDataException("Announcement version changed twice during refresh.");
    }

    private void Broadcast(long version)
    {
        var message = new ResNoticeChanged { version = version };
        foreach (var session in SessionMgr.Instance.OnlineSessions())
        {
            if (!subscriptions.TryGetValue(session, out var subscription) ||
                subscription.AuthSessionId != session.authSessionId ||
                !GM_ReconnectMgr.IsCurrentPlayer(session, subscription.PlayerId) ||
                !SessionMgr.Instance.IsCurrentConnection(session)) continue;
            try { MessagePusher.PushMessage(session, message, subscription.PlayerId, requestId: 0); }
            catch (Exception ex) { Log.Warn(ex, "Announcement notification failed."); }
        }
    }
}
