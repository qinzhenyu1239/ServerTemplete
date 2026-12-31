using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Framework.Core.Net;
using Game.Core.GM_Config;
using Game.Core.GM_Notice;
using Game.Datas.Excels;
using Game.Datas.Messages;

namespace Game.Entries.Modules;

internal sealed class NoticeModule
{
    internal static readonly NoticeModule Instance = new(GM_NoticeMgr.Instance);
    private readonly GM_NoticeMgr manager;

    internal NoticeModule(GM_NoticeMgr manager) => this.manager = manager;

    internal static readonly string[] ZoneRoutes =
    [
        "/PullNotice", "/Internal/GetNoticeList", "/Internal/GetNoticeDetail", "/Internal/SaveNotice",
        "/Internal/PublishNotice", "/Internal/WithdrawNotice", "/Internal/GetNoticeSync", "/Internal/RetryNoticeSync",
        "/Internal/GetServerNotice", "/Internal/AckServerNotice"
    ];

    internal void Start() => manager.Start(GM_ConfigMgr.Instance.GetAll<HttpServerZone>()
        .Where(s => s.ID > 0).ToDictionary(s => s.ID, s => s.HttpWebsite));
    internal Task StopAsync() => manager.StopAsync();

    internal string PublicList(NoticePull request) => Respond(() =>
    {
        if (request == null || request.Version < 0) throw new NoticeException("INVALID_ARGUMENT");
        var page = manager.Read(0, request);
        return new
        {
            code = 1, page.Version, page.ServerTimeMs, page.NextCursor,
            items = page.Items.Select(entry =>
            {
                var item = entry.ForGame();
                return new { item.Id, item.PublishNo, item.Type, item.TabTitle, item.IconKey, item.Title,
                    item.Blocks, item.SortOrder, item.ScopeLabel, item.StartMs, item.EndMs, entry.Record.PopupBeforeLogin };
            })
        };
    });

    internal string Server(string action, ReqNoticeHttp req) => Respond(() =>
    {
        if (string.IsNullOrEmpty(req?.payload) || req.serverId <= 0 ||
            !GM_ServerNoticeMgr.VerifySync(action, req.serverId, req.payload, req.timestamp, req.nonce, req.signature) ||
            NoticeJson.Parse<NoticePull>(req.payload) is not { } pull)
            throw new NoticeException("FORBIDDEN", -403);
        if (action == "AckServerNotice")
        {
            manager.Ack(req.serverId, pull.Epoch, pull.AppliedVersion);
            return new { code = 1 };
        }
        if (action != "GetServerNotice") throw new NoticeException("INVALID_ARGUMENT");
        var page = manager.Read(req.serverId, pull);
        return new { code = 1, req.serverId, page.Epoch, page.Version, page.ServerTimeMs,
            items = page.Items.Select(item => item.ForGame()), page.NextCursor };
    });

    internal Task<string> Admin(string action, ReqNoticeHttp req)
    {
        if (string.IsNullOrEmpty(req?.payload) || req.serverId != 0 ||
            !HttpAdminAuth.Instance.Verify(action, $"0\n{req.payload}", req.timestamp, req.nonce, req.signature) ||
            NoticeJson.Parse<NoticeCommand>(req.payload) is not { } cmd)
            return Task.FromResult(Encode(new { code = -403, error = "FORBIDDEN" }));
        return Task.Run(() => Respond(() =>
        {
            switch (action)
            {
                case "GetNoticeList":
                    var page = manager.History(cmd);
                    return new { code = 1, items = page.Items.Select(entry => AdminItem(entry, true)), page.NextCursor };
                case "GetNoticeDetail":
                    return new { code = 1, notice = AdminItem(manager.Detail(cmd)) };
                case "GetNoticeSync":
                    var sync = manager.Progress(cmd);
                    return new { code = 1, manager.Epoch, sync.Items, sync.NextCursor };
                case "RetryNoticeSync":
                    if (!Guid.TryParseExact(cmd.OperationId, "N", out _)) throw new NoticeException("INVALID_ARGUMENT");
                    manager.Retry(cmd);
                    return new { code = 1 };
                case "SaveNotice":
                case "PublishNotice":
                case "WithdrawNotice":
                    var saved = manager.Save(action, cmd);
                    return new { code = 1, notice = AdminItem(saved.Notice), saved.AffectedCount, saved.Replayed };
                default: throw new NoticeException("INVALID_ARGUMENT");
            }
        }));
    }

    private static object AdminItem(NoticeEntry e, bool summary = false)
    {
        var r = e.Record;
        return new
        {
            r.Id, r.Revision, r.PublishNo, r.Status, r.CreateOperationId, r.LastOperationId,
            r.Type, r.TabTitle, r.IconKey, r.Title, blocks = summary ? Array.Empty<ServerNoticeBlock>() : e.Blocks,
            r.SortOrder, r.Scope, serverIds = e.Servers, r.ShowBeforeLogin, r.PopupBeforeLogin, r.PopupOnEnter, r.PopupOnline,
            startMs = e.Start, endMs = e.End, publishedMs = NoticeEntry.Ms(r.PublishedUtc),
            activatedAtMs = NoticeEntry.Ms(r.ActivatedUtc), updatedMs = NoticeEntry.Ms(r.UpdatedUtc)
        };
    }

    private static string Encode(object value) => JsonSerializer.Serialize(value, NoticeJson.Options);

    private static string Respond(Func<object> invoke)
    {
        try { return Encode(invoke()); }
        catch (NoticeException e) { return Encode(new { e.Code, error = e.Message }); }
        catch (Exception e)
        {
            NLog.LogManager.GetCurrentClassLogger().Error("Notice operation failed: {0}", e.GetType().Name);
            return Encode(new { code = -500, error = "INTERNAL_ERROR" });
        }
    }
}
