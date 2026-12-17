using System;
using System.Text.Json;
using System.Threading.Tasks;
using Game.Core.GM_MailAdmin;
using Game.Core.GM_PlayerAdmin;
using Game.Datas.Messages;

namespace Game.Entries.Modules;

public sealed class MailAdminModule
{
    public static MailAdminModule Instance { get; } = new();
    public async Task<string> Handle(ReqAdminMail request)
    {
        var manager = GM_MailAdminMgr.Instance;
        try
        {
            if (request?.payload == null || !manager.VerifyAdmin(request.serverId, request.payload,
                request.timestamp, request.nonce, request.signature)) return Error("管理签名或区服不匹配");
            var c = JsonSerializer.Deserialize<MailDraft>(request.payload);
            if (c == null || string.IsNullOrWhiteSpace(c.Actor) || c.Actor.Length > 128 ||
                c.Page is < 1 or > 100000 || c.Target is < 0 or > 3) return Error("参数错误");
            if (c.Action == "items")
                return JsonSerializer.Serialize(GM_PlayerAdminMgr.GetItemOptions());
            if (c.Action == "send" && (!MailAdminRules.ValidDraft(c) ||
                Array.Exists(c.Rewards, r => !GM_PlayerAdminMgr.HasItem(r.ItemId))))
                return Error("请检查收件范围、邮件内容、有效期和附件配置");
            if (c.Action == "revoke" && c.MailId <= 0) return Error("无效邮件");
            if (c.Action == "list") return JsonSerializer.Serialize(await Task.Run(() => manager.List(c)));
            if (c.Action is not ("send" or "revoke")) return Error("未知操作");
            var result = await Task.Run(() => c.Action == "send" ? manager.Send(c) : manager.Revoke(c));
            return Reply(result);
        }
        catch (JsonException) { return Error("参数格式错误"); }
        catch (Exception e)
        {
            NLog.LogManager.GetCurrentClassLogger().Error(e, "MailAdmin failed");
            return Error("操作未确认，请使用原请求重试");
        }
    }
    internal static string Reply(MailAdminResult result) =>
        result.Error == null ? JsonSerializer.Serialize(new { id = result.MailId }) : Error(result.Error);

    private static string Error(string error) => JsonSerializer.Serialize(new { error });
}
