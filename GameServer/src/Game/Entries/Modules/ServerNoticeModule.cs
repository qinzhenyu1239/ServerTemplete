using System;
using System.Configuration;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Framework.Core.Net;
using Framework.Core.Serializer;
using Game.Core.GM_Notice;
using Game.Core.GM_Reconnect;
using Game.Datas.Messages;

namespace Game.Entries.Modules;

internal sealed class ServerNoticeModule
{
    public static ServerNoticeModule Instance { get; } = new();
    private GM_ServerNoticeMgr manager;
    private const int PageBytes = 40 * 1024;

    internal ServerNoticeModule(GM_ServerNoticeMgr manager = null) => this.manager = manager;

    public void Start(int serverId)
    {
        var service = new GM_ServerNoticeMgr(serverId, ConfigurationManager.AppSettings["NoticeServerZoneUrl"]);
        service.Start();
        Volatile.Write(ref manager, service);
    }

    public Task StopAsync() => Interlocked.Exchange(ref manager, null)?.StopAsync() ?? Task.CompletedTask;

    internal string HandlerNoticeChanged(ReqNoticeHttp request)
    {
        if (string.IsNullOrEmpty(request?.payload)) return Reply(-400, "invalid");
        if (!GM_ServerNoticeMgr.VerifySync("NoticeChanged", request.serverId, request.payload,
                request.timestamp, request.nonce, request.signature)) return Reply(-403, "unauthorized");
        var change = NoticeJson.Parse<ServerNoticeChange>(request.payload);
        if (change == null) return Reply(-400, "invalid");
        var service = Volatile.Read(ref manager);
        if (service == null) return Reply(-503, "notReady");
        if (service.ServerId != request.serverId) return Reply(-400, "wrongServer");
        if (string.IsNullOrWhiteSpace(change.Epoch) || change.TargetVersion < 1 ||
            string.IsNullOrWhiteSpace(change.AttemptId)) return Reply(-400, "invalid");
        _ = service.RefreshAsync(change);
        return Reply(1, null);
    }

    private static string Reply(int code, string error) => JsonSerializer.Serialize(new { code, error });

    internal ResNoticeList HandlerGetNoticeList(IdSession session, ReqNoticeList request, long playerId)
    {
        if (!GM_ReconnectMgr.IsCurrentPlayer(session, playerId) || !SessionMgr.Instance.IsCurrentConnection(session))
            return new() { code = (int)Respones.AccountIsNotLogin };
        int offset = 0;
        if (request == null || request.version < 0 ||
            !string.IsNullOrEmpty(request.cursor) && (request.version == 0 ||
                !int.TryParse(request.cursor, NumberStyles.None, CultureInfo.InvariantCulture, out offset) || offset <= 0))
            return new() { code = (int)Respones.InvalidParams };
        var read = Volatile.Read(ref manager)?.SubscribeAndRead(session);
        return Page(read, request.version, offset, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
    }

    internal static ResNoticeList Page(ServerNoticeRead read, long version, int offset, long now)
    {
        var snapshot = read?.Snapshot;
        if (snapshot == null) return new() { code = -503, serverTimeMs = now };
        if (offset > 0 && snapshot.Version != version)
            return new() { code = -409, version = snapshot.Version, serverTimeMs = now };
        if (offset > 0 && offset >= snapshot.Items.Length)
            return new() { code = (int)Respones.InvalidParams, serverTimeMs = now };

        var reply = new ResNoticeList { code = (int)Respones.OK, version = snapshot.Version, serverTimeMs = now };
        // Keep the cursor in snapshot coordinates so expiration cannot shift later pages.
        const int maxItems = 64;
        Span<int> positions = stackalloc int[maxItems];
        int textLength = 0;
        while (offset < snapshot.Items.Length && reply.items.Count < maxItems && textLength < PageBytes)
        {
            var item = snapshot.Items[offset++];
            if (item.StartMs > now || item.EndMs > 0 && item.EndMs <= now) continue;
            positions[reply.items.Count] = offset - 1;
            reply.items.Add(ToMessage(item, read.OnlineSinceMs));
            foreach (var block in item.Blocks) textLength += block.Text?.Length ?? block.Key?.Length ?? 0;
        }
        while (true)
        {
            reply.nextCursor = offset < snapshot.Items.Length ? offset.ToString(CultureInfo.InvariantCulture) : "";
            if (SerializerHelper.PBEncoder(reply) is { Length: <= PageBytes }) return reply;
            if (reply.items.Count < 2) return new() { code = (int)Respones.SystemErr, serverTimeMs = now };
            int keep = reply.items.Count / 2;
            offset = positions[keep];
            reply.items.RemoveRange(keep, reply.items.Count - keep);
        }
    }

    private static NoticeItem ToMessage(ServerNoticeData item, long sinceMs) => new()
    {
        id = item.Id, publishNo = item.PublishNo, type = item.Type, tabTitle = item.TabTitle,
        iconKey = item.IconKey, title = item.Title, sortOrder = item.SortOrder, scopeLabel = item.ScopeLabel,
        startMs = item.StartMs, endMs = item.EndMs, activatedAtMs = item.ActivatedAtMs,
        popupOnEnter = item.PopupOnEnter, popupOnline = item.PopupOnline && item.ActivatedAtMs >= sinceMs,
        blocks = item.Blocks.Select(b => new NoticeBlock { type = b.Type, text = b.Text, key = b.Key }).ToList()
    };
}
