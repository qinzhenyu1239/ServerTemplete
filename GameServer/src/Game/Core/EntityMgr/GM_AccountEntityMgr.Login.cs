using System;
using Game.Core.Db;
using Game.Datas.DBEntities;

namespace Game.Core.EntityMgr
{
    public sealed partial class GM_AccountEntityMgr
    {
        // The conditional UPDATE is the authority even if another login process has
        // already rotated the credential in a different in-memory account cache.
        internal bool RotateRefreshToken(Account account, string previousHash, string nextHash, DateTime expiresUtc)
        {
            long accountId = checked((long)account.uid);
            var entity = GetOrAddEntity(accountId);
            lock (entity.syncRoot)
            {
                using var db = DBService.Instance.GetAuthInstance();
                const string update = "UPDATE account SET refresh_token_hash=@nextHash, refresh_token_expire_at=@expiresUtc " +
                    "WHERE uid=@accountId AND status=0 AND is_guest=0 AND ";
                int changed = previousHash == null
                    ? db.Ado.ExecuteCommand(update + "upwd=@passwordHash",
                        new { accountId, nextHash, expiresUtc, passwordHash = account.upwd })
                    : db.Ado.ExecuteCommand(update + "refresh_token_hash=@previousHash AND refresh_token_expire_at>UTC_TIMESTAMP()",
                        new { accountId, nextHash, expiresUtc, previousHash });
                if (changed != 1) return false;
                if (entity.uAccount.accountInfo is { } cached)
                {
                    cached.refresh_token_hash = nextHash;
                    cached.refresh_token_expire_at = expiresUtc;
                }
                return true;
            }
        }

        internal bool RevokeRefreshToken(long accountId, string expectedHash)
        {
            // Logout also works after a restart, when no account or access token is cached.
            using var db = DBService.Instance.GetAuthInstance();
            if (db.Ado.ExecuteCommand(
                    "UPDATE account SET refresh_token_hash=NULL, refresh_token_expire_at=NULL " +
                    "WHERE uid=@accountId AND refresh_token_hash=@expectedHash",
                    new { accountId, expectedHash }) != 1) return false;
            if (accounts.TryGetValue(accountId, out var entity))
            {
                lock (entity.syncRoot)
                {
                    if (entity.uAccount.accountInfo is { } cached && cached.refresh_token_hash == expectedHash)
                    {
                        cached.refresh_token_hash = null;
                        cached.refresh_token_expire_at = null;
                    }
                }
            }
            return true;
        }
    }
}
