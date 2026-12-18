using System.Threading.Tasks;
using DotNetty.Codecs.Http;
using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.HttpControllers;

[HttpController]
internal sealed class HttpConfigAdminController
{
    private static ReqAdminConfig Read(IFullHttpRequest request) =>
        HttpMessageReader.Read<ReqAdminConfig>(request, 16 * 1024 * 1024, true, true);

    [HttpRequestMapping("/Internal/GetConfigList")]
    public Task<string> GetConfigList(IFullHttpRequest request) =>
        ConfigAdminModule.Instance.Handle(nameof(GetConfigList), Read(request));

    [HttpRequestMapping("/Internal/GetConfigData")]
    public Task<string> GetConfigData(IFullHttpRequest request) =>
        ConfigAdminModule.Instance.Handle(nameof(GetConfigData), Read(request));

    [HttpRequestMapping("/Internal/ValidateConfig")]
    public Task<string> ValidateConfig(IFullHttpRequest request) =>
        ConfigAdminModule.Instance.Handle(nameof(ValidateConfig), Read(request));

    [HttpRequestMapping("/Internal/PublishConfig")]
    public Task<string> PublishConfig(IFullHttpRequest request) =>
        ConfigAdminModule.Instance.Handle(nameof(PublishConfig), Read(request));

    [HttpRequestMapping("/Internal/RollbackConfig")]
    public Task<string> RollbackConfig(IFullHttpRequest request) =>
        ConfigAdminModule.Instance.Handle(nameof(RollbackConfig), Read(request));

    [HttpRequestMapping("/Internal/GetConfigOperation")]
    public Task<string> GetConfigOperation(IFullHttpRequest request) =>
        ConfigAdminModule.Instance.Handle(nameof(GetConfigOperation), Read(request));
}
