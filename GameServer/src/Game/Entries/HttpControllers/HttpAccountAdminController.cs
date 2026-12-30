using System.Threading.Tasks;
using DotNetty.Codecs.Http;
using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.HttpControllers;

[HttpController]
internal sealed class HttpAccountAdminController
{
    [HttpRequestMapping("/Internal/GetAccountBasicInfo")]
    public Task<string> GetAccountBasicInfo(IFullHttpRequest request) =>
        AccountAdminModule.Instance.GetAccountBasicInfo(
            HttpMessageReader.Read<ReqAdminGetAccountBasicInfo>(request, maxBytes: 8192, postOnly: true, strictModule: true));
}
