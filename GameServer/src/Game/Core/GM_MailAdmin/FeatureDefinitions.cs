using System;
using System.Linq;

namespace Game.Core.GM_MailAdmin;

public sealed record MailDraft(string Action, int Target, long PlayerId, string Title, string Body,
    long SendTime, int Days, bool ExistingOnly, string Operation, MailPrize[] Rewards,
    long MailId = 0, int Page = 1, string Filter = "", string Actor = "", long From = 0, long Until = 0);
public sealed record MailPrize(int ItemId, long Quantity);

public sealed class MailReport
{
    public long Id { get; set; }
    public int Target { get; set; }
    public long PlayerId { get; set; }
    public string Title { get; set; }
    public string Body { get; set; }
    public long SendTime { get; set; }
    public long ExpireTime { get; set; }
    public long RevokedAt { get; set; }
    public string Actor { get; set; }
    public string RevokedBy { get; set; }
    public long Reads { get; set; }
    public long Claims { get; set; }
    public MailPrize[] Rewards { get; set; }
}

internal sealed record MailAdminResult(long MailId = 0, string Error = null);

internal static class MailAdminRules
{
    public static bool ValidDraft(MailDraft c) =>
        c.Target is >= 1 and <= 3 && (c.Target == 1 ? c.PlayerId > 0 : c.PlayerId == 0) &&
        c.Days is >= 1 and <= 365 && c.SendTime is >= 0 and <= 253370764799 &&
        Guid.TryParseExact(c.Operation, "N", out _) && !string.IsNullOrWhiteSpace(c.Title) &&
        c.Title.Length <= 128 && c.Body != null && c.Body.Length <= 4000 &&
        c.Rewards is { Length: <= 64 } && c.Rewards.All(x => x is { ItemId: > 0, Quantity: > 0 }) &&
        c.Rewards.Select(x => x.ItemId).Distinct().Count() == c.Rewards.Length;
}

internal sealed class MailClaimReceipt
{
    public string RecordId { get; set; }
    public string Detail { get; set; }
    public string Snapshot { get; set; }
}
