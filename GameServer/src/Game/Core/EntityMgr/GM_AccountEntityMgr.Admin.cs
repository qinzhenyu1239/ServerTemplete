using System.Threading.Tasks;
using Game.Core.Db;
using Game.Datas.DBEntities;

namespace Game.Core.EntityMgr;

public sealed partial class GM_AccountEntityMgr
{
    internal async Task<AdminAccountInfo> ReadAccountForAdmin(AdminAccountLookup lookup)
    {
        // Admins need current committed status even if another Login process changed the account.
        // Never replace a complete login entity with this limited projection.
        using var auth = DBService.Instance.GetAuthInstance();
        var query = auth.Queryable<Account>();
        if (lookup.AccountId > 0)
        {
            ulong uid = checked((ulong)lookup.AccountId);
            query = query.Where(a => a.uid == uid);
        }
        else
        {
            string name = lookup.AccountName;
            query = query.Where(a => a.uname == name);
        }

        var row = await query.Select(a => new Account
        {
            uid = a.uid, uname = a.uname, status = a.status, is_guest = a.is_guest
        }).FirstAsync().ConfigureAwait(false);
        if (row == null || row.uid == 0 || row.uid > long.MaxValue) return null;
        return new AdminAccountInfo(checked((long)row.uid), row.uname, row.status, row.is_guest == 1);
    }
}
