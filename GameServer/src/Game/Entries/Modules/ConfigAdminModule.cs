using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Game.Core.GM_Config;
using Game.Datas.Messages;

namespace Game.Entries.Modules;

internal sealed class ConfigAdminModule
{
    public static ConfigAdminModule Instance { get; } = new();
    public async Task<string> Handle(string route, ReqAdminConfig req)
    {
        var manager = GM_ConfigAdminMgr.Instance;
        if (req?.payload == null || !manager.Verify(route, req.serverId, req.payload, req.timestamp, req.nonce, req.signature))
            return Error("管理签名或区服不匹配");
        try
        {
            var command = JsonSerializer.Deserialize<ConfigCommand>(req.payload);
            if (command == null) return Error("参数无效");
            return await Task.Run(() => JsonSerializer.Serialize(manager.Execute(route, command)));
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or FormatException
            or ArgumentException or JsonException or OverflowException or EndOfStreamException
            or System.Collections.Generic.KeyNotFoundException)
        {
            return Error(e.Message);
        }
        catch (Exception e)
        {
            NLog.LogManager.GetCurrentClassLogger().Error(e, "Config operation failed");
            return JsonSerializer.Serialize(new { unknown = true, error = "执行结果待核对" });
        }
    }
    private static string Error(string error) => JsonSerializer.Serialize(new { error });
}
