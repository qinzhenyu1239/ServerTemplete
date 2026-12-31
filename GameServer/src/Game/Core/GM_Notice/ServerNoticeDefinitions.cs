using System;

namespace Game.Core.GM_Notice;

internal sealed record ServerNoticeBlock(string Type, string Text, string Key);

internal sealed record ServerNoticeData(long Id, long PublishNo, int Type, string TabTitle, string IconKey,
    string Title, ServerNoticeBlock[] Blocks, int SortOrder, string ScopeLabel, long StartMs, long EndMs,
    bool PopupOnEnter, bool PopupOnline, long ActivatedAtMs)
{
    // Each pull allocates new block arrays, even for unchanged announcements.
    internal bool SameContent(ServerNoticeData other) =>
        (this with { Blocks = other.Blocks }) == other && Blocks.AsSpan().SequenceEqual(other.Blocks);
}

internal sealed record ServerNoticeChange(string Epoch, long TargetVersion, string AttemptId);
internal sealed record ServerNoticePage(int Code, string Error, int ServerId, string Epoch, long Version,
    ServerNoticeData[] Items, string NextCursor, long ServerTimeMs);
internal sealed record ServerNoticeAck(int Code, string Error);

// Only complete snapshots are published. Version is local to Game and independent of Zone restarts.
internal sealed record ServerNoticeSnapshot(string Epoch, long SourceVersion, long Version, ServerNoticeData[] Items)
{
    internal bool Covers(ServerNoticeChange change) =>
        change != null && Epoch == change.Epoch && SourceVersion >= change.TargetVersion;
}

internal sealed record ServerNoticeRead(ServerNoticeSnapshot Snapshot, long OnlineSinceMs);
