using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Row = Game.Datas.DBEntities.Notice;

namespace Game.Core.GM_Notice;

internal static class NoticeJson
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        MaxDepth = 12,
        NumberHandling = JsonNumberHandling.Strict
    };

    internal static T Parse<T>(string json) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(json, Options); }
        catch (JsonException) { return null; }
    }
}

internal sealed record NoticeCommand
{
    public string OperationId { get; init; }
    public string CreateOperationId { get; init; }
    public long NoticeId { get; init; }
    public long ExpectedRevision { get; init; }
    public NoticeForm Notice { get; init; }
    public string Keyword { get; init; }
    public int? Status { get; init; }
    public int? ServerId { get; init; }
    public string Cursor { get; init; }
    public string Epoch { get; init; }
    public long ExpectedTargetVersion { get; init; }
}

internal sealed record NoticeForm(int Type, string TabTitle, string IconKey, string Title, ServerNoticeBlock[] Blocks,
    int SortOrder, int Scope, int[] ServerIds, bool ShowBeforeLogin, bool PopupBeforeLogin, bool PopupOnEnter,
    bool PopupOnline, long StartMs, long EndMs);

internal sealed record NoticePull(long Version, string Cursor, string Epoch = null, long AppliedVersion = 0);

internal sealed record NoticeEntry(Row Record, int[] Servers, ServerNoticeBlock[] Blocks)
{
    internal long Start => Ms(Record.StartUtc);
    internal long End => Ms(Record.EndUtc);
    internal bool Visible(long now) => Record.Status == 1 && Start <= now && (End == 0 || End > now);
    internal bool Targets(int serverId) => Record.Scope == 0 || Servers.Contains(serverId);
    internal string Label => Record.Scope == 0 ? "全服" : $"仅 {string.Join("、", Servers)} 服";

    internal static long Ms(DateTime? date) => date.HasValue
        ? new DateTimeOffset(DateTime.SpecifyKind(date.Value, DateTimeKind.Utc)).ToUnixTimeMilliseconds() : 0;

    internal static NoticeEntry From(Row row)
    {
        var ids = JsonSerializer.Deserialize<int[]>(row.ServerIds, NoticeJson.Options);
        var blocks = JsonSerializer.Deserialize<ServerNoticeBlock[]>(row.BodyJson, NoticeJson.Options);
        if (row.Scope > 1 || ids == null || (row.Scope == 1) != (ids.Length > 0)
            || ids.Any(id => id <= 0) || !ValidBlocks(blocks))
            throw new NoticeException("INVALID_CONTENT");
        return new(row, ids, blocks);
    }

    internal static bool Resource(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 128
        && !value.Any(c => char.IsControl(c) || c is ':' or '/' or '\\' or '.' or '?' or '#');

    internal static bool ValidBlocks(ServerNoticeBlock[] blocks) =>
        blocks is { Length: > 0 and <= 100 } && blocks.All(b => b != null && (b.Type switch
        {
            "text" => !string.IsNullOrWhiteSpace(b.Text) && string.IsNullOrEmpty(b.Key),
            "image" => Resource(b.Key) && string.IsNullOrEmpty(b.Text),
            _ => false
        })) && blocks.Any(b => b.Type == "text");

    internal ServerNoticeData ForGame() => new(Record.Id, Record.PublishNo, Record.Type, Record.TabTitle,
        Record.IconKey, Record.Title, Blocks, Record.SortOrder, Label, Start, End,
        Record.PopupOnEnter, Record.PopupOnline, Ms(Record.ActivatedUtc));
}

internal sealed class NoticeException(string error, int code = -400) : Exception(error)
{
    internal int Code { get; } = code;
}

internal sealed record NoticeList(long Version, NoticeEntry[] Items);
internal sealed record NoticeSlice(string Epoch, long Version, long ServerTimeMs, NoticeEntry[] Items, string NextCursor);
internal sealed record NoticeSaved(NoticeEntry Notice, int AffectedCount, bool Replayed);
internal sealed record NoticeSyncInfo(int ServerId, long TargetVersion, long AckVersion,
    int AttemptCount, string LastError, string State, long LastAckMs);
internal sealed record NoticePage<T>(IReadOnlyList<T> Items, string NextCursor);
