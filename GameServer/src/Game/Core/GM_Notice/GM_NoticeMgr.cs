using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Game.Core.Db;
using SqlSugar;
using Row = Game.Datas.DBEntities.Notice;

namespace Game.Core.GM_Notice;

// ServerZone owns the only writable copy. The live projection contains current and scheduled notices.
// Administrative history stays in MySQL. Player requests never call the database.
internal sealed partial class GM_NoticeMgr
{
    internal static readonly GM_NoticeMgr Instance = new();
    private static readonly NLog.Logger Log = NLog.LogManager.GetCurrentClassLogger();
    private readonly Func<SqlSugarClient> open;
    private readonly object writeLock = new();
    private readonly Dictionary<long, NoticeEntry> published = new();

    internal GM_NoticeMgr(Func<SqlSugarClient> open = null, TimeProvider clock = null,
        Func<int, ServerNoticeChange, System.Threading.CancellationToken, System.Threading.Tasks.Task<bool>> send = null)
    {
        this.open = open ?? DBService.Instance.GetGlobalInstance;
        this.clock = clock ?? TimeProvider.System;
        this.send = send ?? NotifyAsync;
    }

    internal NoticeEntry Detail(NoticeCommand request)
    {
        if (request.NoticeId <= 0 && !Guid.TryParseExact(request.CreateOperationId, "N", out _))
            throw new NoticeException("INVALID_ARGUMENT");
        using var db = open();
        var row = request.NoticeId > 0 ? db.Queryable<Row>().First(x => x.Id == request.NoticeId)
            : db.Queryable<Row>().First(x => x.CreateOperationId == request.CreateOperationId);
        return row == null ? throw new NoticeException("NOT_FOUND", -404) : NoticeEntry.From(row);
    }

    internal NoticePage<NoticeEntry> History(NoticeCommand request)
    {
        if (request.Status is < 0 or > 2 || request.Keyword?.Length > 128 || request.ServerId < 0)
            throw new NoticeException("INVALID_ARGUMENT");
        long before = long.MaxValue;
        if (!string.IsNullOrEmpty(request.Cursor) && (!long.TryParse(request.Cursor, out before) || before <= 0))
            throw new NoticeException("INVALID_CURSOR");
        using var db = open();
        var query = db.Queryable<Row>().Where(x => x.Id < before);
        if (request.Status.HasValue)
        {
            var status = (byte)request.Status.Value;
            query = query.Where(x => x.Status == status);
        }
        if (!string.IsNullOrWhiteSpace(request.Keyword))
            query = query.Where(x => x.Title.Contains(request.Keyword) || x.TabTitle.Contains(request.Keyword));
        if (request.ServerId > 0)
            query = query.Where("(Scope=0 OR JSON_CONTAINS(ServerIds, @target))",
                new { target = request.ServerId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) });

        // Limit both count and bytes (a large target list also counts towards the HTTP budget).
        var rows = query.OrderByDescending(x => x.Id).Take(21).ToList();
        var items = new List<NoticeEntry>();
        var size = 0;
        foreach (var row in rows)
        {
            var entry = NoticeEntry.From(row);
            size += 1100 + Encoding.UTF8.GetByteCount(row.ServerIds) +
                Encoding.UTF8.GetByteCount(row.Title + row.IconKey + row.TabTitle) * 2;
            if (items.Count >= 20 || size > 40000 && items.Count != 0) break;
            items.Add(entry);
        }
        return new(items, items.Count < rows.Count ? items[^1].Record.Id.ToString() : "");
    }

    internal NoticeSaved Save(string action, NoticeCommand request)
    {
        if (!Guid.TryParseExact(request.OperationId, "N", out var operation) || operation == Guid.Empty || request.NoticeId < 0 ||
            request.NoticeId == 0 && (action != "SaveNotice" || request.ExpectedRevision != 0))
            throw new NoticeException("INVALID_ARGUMENT");
        var hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { action, request }, NoticeJson.Options)));
        lock (writeLock)
        {
            if (!ready || stopping) throw new NoticeException("NOT_READY", -503);
            using var db = open();
            db.Ado.BeginTran();
            NoticeEntry saved;
            try
            {
                var existing = request.NoticeId > 0
                    ? db.Queryable<Row>().First(x => x.Id == request.NoticeId)
                    : db.Queryable<Row>().First(x => x.CreateOperationId == request.OperationId);
                if (request.NoticeId > 0 && existing == null) throw new NoticeException("NOT_FOUND", -404);
                if (existing != null && (existing.LastOperationId == request.OperationId ||
                                         existing.CreateOperationId == request.OperationId))
                {
                    var expected = existing.CreateOperationId == request.OperationId ? existing.CreateRequestHash : existing.LastRequestHash;
                    if (expected != hash) throw new NoticeException("OPERATION_CONFLICT", -409);
                    var replay = NoticeEntry.From(existing);
                    db.Ado.CommitTran();
                    return new(replay, 0, true);
                }
                if (existing != null && existing.Revision != request.ExpectedRevision)
                    throw new NoticeException("REVISION_CONFLICT", -409);

                var row = BuildRow(action, request, existing, hash);
                if (existing == null)
                {
                    row.Id = db.Insertable(row).IgnoreColumns(x => x.Id).ExecuteReturnBigIdentity();
                    if (row.Id <= 0) throw new InvalidOperationException("Missing notice identity");
                }
                else if (db.Updateable(row).IgnoreColumns(x => x.Id)
                         .Where(x => x.Id == request.NoticeId && x.Revision == request.ExpectedRevision).ExecuteCommand() != 1)
                    throw new NoticeException("REVISION_CONFLICT", -409);
                saved = NoticeEntry.From(row);
                db.Ado.CommitTran();
            }
            catch
            {
                db.Ado.RollbackTran();
                throw;
            }

            if (saved.Record.Status == 1) published[saved.Record.Id] = saved;
            else published.Remove(saved.Record.Id);
            return new(saved, Rebuild(), false);
        }
    }

    private Row BuildRow(string action, NoticeCommand cmd, Row existing, string hash)
    {
        var nowMs = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var now = DateTimeOffset.FromUnixTimeMilliseconds(nowMs).UtcDateTime;
        var row = existing ?? new Row { CreatedUtc = now, CreateOperationId = cmd.OperationId, CreateRequestHash = hash };
        row.Revision++;
        row.LastOperationId = cmd.OperationId;
        row.LastRequestHash = hash;
        row.UpdatedUtc = now;
        if (action == "WithdrawNotice")
        {
            if (row.Status != 1) throw new NoticeException("INVALID_STATUS");
            row.Status = 2;
            return row;
        }
        var publish = action == "PublishNotice";
        if (!publish && (action != "SaveNotice" || row.Status == 1)) throw new NoticeException("INVALID_STATUS");
        var form = cmd.Notice ?? throw new NoticeException("INVALID_ARGUMENT");
        if (form.Type is < 1 or > 4 || string.IsNullOrWhiteSpace(form.TabTitle) || form.TabTitle.Length > 32 ||
            string.IsNullOrWhiteSpace(form.Title) || form.Title.Length > 128 ||
            !string.IsNullOrEmpty(form.IconKey) && !NoticeEntry.Resource(form.IconKey) || !NoticeEntry.ValidBlocks(form.Blocks))
            throw new NoticeException("INVALID_CONTENT");
        if (form.Scope is < 0 or > 1 || form.Scope == 0 && form.ServerIds is not { Length: 0 } ||
            form.Scope == 1 && (form.ServerIds is not { Length: > 0 } ||
            form.ServerIds.Any(x => !zones.ContainsKey(x)))) throw new NoticeException("INVALID_SCOPE");
        var ids = form.Scope == 0 ? Array.Empty<int>() : form.ServerIds.Distinct().OrderBy(x => x).ToArray();
        var start = form.StartMs == 0 ? nowMs : form.StartMs;
        if (start < 0 || start > 253402300799999 || form.EndMs > 253402300799999 ||
            form.EndMs != 0 && (form.EndMs <= start || publish && form.EndMs <= nowMs))
            throw new NoticeException("INVALID_TIME");
        row.Type = (byte)form.Type;
        row.TabTitle = form.TabTitle.Trim();
        row.Title = form.Title.Trim();
        row.IconKey = form.IconKey ?? "";
        row.BodyJson = JsonSerializer.Serialize(form.Blocks, NoticeJson.Options);
        row.SortOrder = form.SortOrder;
        row.Scope = (byte)form.Scope;
        row.ServerIds = JsonSerializer.Serialize(ids);
        row.ShowBeforeLogin = form.Scope == 0 || form.ShowBeforeLogin;
        row.PopupBeforeLogin = row.ShowBeforeLogin && form.PopupBeforeLogin;
        row.PopupOnEnter = form.PopupOnEnter;
        row.PopupOnline = form.PopupOnline;
        row.StartUtc = DateTimeOffset.FromUnixTimeMilliseconds(start).UtcDateTime;
        row.EndUtc = form.EndMs == 0 ? null : DateTimeOffset.FromUnixTimeMilliseconds(form.EndMs).UtcDateTime;
        if (publish)
        {
            if (row.Status != 1)
            {
                row.PublishNo++;
                row.PublishedUtc = now;
                row.ActivatedUtc = null;
            }
            if (!row.ActivatedUtc.HasValue || row.ActivatedUtc > now)
                row.ActivatedUtc = row.StartUtc > now ? row.StartUtc : now;
        }
        row.Status = publish ? (byte)1 : (byte)0;
        var display = NoticeEntry.From(row).ForGame();
        if (JsonSerializer.SerializeToUtf8Bytes(display with { Id = long.MaxValue }, NoticeJson.Options).Length > 16384)
            throw new NoticeException("TOO_LARGE", -413);
        return row;
    }
}
