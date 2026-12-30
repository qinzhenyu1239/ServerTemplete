using System;
using System.Text.Json;
using System.Threading.Tasks;
using Framework.Core.Net;
using Game.Core.EntityMgr;
using Game.Datas.Messages;

namespace Game.Entries.Modules;

internal sealed class AccountAdminModule(HttpAdminAuth auth)
{
    public static AccountAdminModule Instance { get; } = new(HttpAdminAuth.Instance);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<string> GetAccountBasicInfo(ReqAdminGetAccountBasicInfo request)
    {
        if (request == null || request.serverId <= 0 || request.accountId < 0) return Error("invalid");
        string name = request.accountName ?? "";
        if (name.Length > 128 || (request.accountId == 0 ? string.IsNullOrWhiteSpace(name) : name.Length != 0))
            return Error("invalid");

        var lookup = new AdminAccountLookup(request.serverId, request.accountId, name);
        if (!auth.Verify(nameof(GetAccountBasicInfo), lookup.Payload, request.timestamp, request.nonce, request.signature))
            return Error("unauthorized");

        try
        {
            var data = await GM_AccountEntityMgr.Instance.ReadAccountForAdmin(lookup);
            return data == null ? Error("notFound") : JsonSerializer.Serialize(new { lookup.ServerId, data }, Json);
        }
        catch (Exception ex)
        {
            NLog.LogManager.GetCurrentClassLogger().Error(ex, "Admin account query failed");
            return Error("unavailable");
        }
    }

    private static string Error(string error) => JsonSerializer.Serialize(new { error });
}
