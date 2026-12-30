using System;
using System.Text;

namespace Game.Core.EntityMgr;

internal readonly record struct AdminAccountLookup(int ServerId, long AccountId, string AccountName)
{
    public string Payload => FormattableString.Invariant(
        $"{ServerId}\n{AccountId}\n{Convert.ToBase64String(Encoding.UTF8.GetBytes(AccountName))}");
}

internal sealed record AdminAccountInfo(long AccountId, string AccountName, int AccountStatus, bool Guest);
