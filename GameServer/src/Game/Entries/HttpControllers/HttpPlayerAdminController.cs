using System.Threading.Tasks;
using DotNetty.Codecs.Http;
using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.HttpControllers;

[HttpController]
internal sealed class HttpPlayerAdminController
{
    [HttpRequestMapping("/Internal/MailAdmin")]
    public Task<string> MailAdmin(IFullHttpRequest request) =>
        MailAdminModule.Instance.Handle(HttpMessageReader.Read<ReqAdminMail>(request,
            maxBytes: 65536, postOnly: true, strictModule: true));

    [HttpRequestMapping("/Internal/SearchPlayer")]
    public Task<string> SearchPlayer(IFullHttpRequest request) =>
        PlayerAdminModule.Instance.SearchPlayer(
            HttpMessageReader.Read<ReqAdminSearchPlayer>(request, maxBytes: 8192, postOnly: true, strictModule: true));

    [HttpRequestMapping("/Internal/GetPlayerBasicInfo")]
    public Task<string> GetPlayerBasicInfo(IFullHttpRequest request) =>
        PlayerAdminModule.Instance.GetPlayerBasicInfo(
            HttpMessageReader.Read<ReqAdminGetPlayerBasicInfo>(request, maxBytes: 8192, postOnly: true, strictModule: true));

    [HttpRequestMapping("/Internal/GetPlayerSkills")]
    public Task<string> GetPlayerSkills(IFullHttpRequest request) =>
        PlayerAdminModule.Instance.GetPlayerSkills(
            HttpMessageReader.Read<ReqAdminGetPlayerSkills>(request, maxBytes: 8192, postOnly: true, strictModule: true));

    [HttpRequestMapping("/Internal/GetPlayerTraps")]
    public Task<string> GetPlayerTraps(IFullHttpRequest request) =>
        PlayerAdminModule.Instance.GetPlayerTraps(
            HttpMessageReader.Read<ReqAdminGetPlayerTraps>(request, maxBytes: 8192, postOnly: true, strictModule: true));

    [HttpRequestMapping("/Internal/GetPlayerEquipment")]
    public Task<string> GetPlayerEquipment(IFullHttpRequest request) =>
        PlayerAdminModule.Instance.GetPlayerEquipment(
            HttpMessageReader.Read<ReqAdminGetPlayerEquipment>(request, maxBytes: 8192, postOnly: true, strictModule: true));

    [HttpRequestMapping("/Internal/GetPlayerTower")]
    public Task<string> GetPlayerTower(IFullHttpRequest request) =>
        PlayerAdminModule.Instance.GetPlayerTower(
            HttpMessageReader.Read<ReqAdminGetPlayerTower>(request, maxBytes: 8192, postOnly: true, strictModule: true));

    [HttpRequestMapping("/Internal/GetPlayerTowerTransitions")]
    public Task<string> GetPlayerTowerTransitions(IFullHttpRequest request) =>
        PlayerAdminModule.Instance.GetPlayerTowerTransitions(
            HttpMessageReader.Read<ReqAdminGetPlayerTowerTransitions>(request, maxBytes: 8192, postOnly: true, strictModule: true));

    [HttpRequestMapping("/Internal/GetPlayerTalents")]
    public Task<string> GetPlayerTalents(IFullHttpRequest request) =>
        PlayerAdminModule.Instance.GetPlayerTalents(
            HttpMessageReader.Read<ReqAdminGetPlayerTalents>(request, maxBytes: 8192, postOnly: true, strictModule: true));

    [HttpRequestMapping("/Internal/GetPlayerResources")]
    public Task<string> GetPlayerResources(IFullHttpRequest request) =>
        PlayerAdminModule.Instance.GetPlayerResources(
            HttpMessageReader.Read<ReqAdminGetPlayerResources>(request, maxBytes: 8192, postOnly: true, strictModule: true));

    [HttpRequestMapping("/Internal/GetPlayerIncome")]
    public Task<string> GetPlayerIncome(IFullHttpRequest request) =>
        PlayerAdminModule.Instance.GetPlayerIncome(
            HttpMessageReader.Read<ReqAdminGetPlayerIncome>(request, maxBytes: 8192, postOnly: true, strictModule: true));

    [HttpRequestMapping("/Internal/GetPlayerAtlas")]
    public Task<string> GetPlayerAtlas(IFullHttpRequest request) =>
        PlayerAdminModule.Instance.GetPlayerAtlas(
            HttpMessageReader.Read<ReqAdminGetPlayerAtlas>(request, maxBytes: 8192, postOnly: true, strictModule: true));
}
