using System.Threading.Tasks;
using DotNetty.Codecs.Http;
using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.HttpControllers
{
    [HttpController]
    internal sealed class HttpServerAdminController
    {
        [HttpRequestMapping("/Internal/GetServerStatus")]
        public Task<string> Get(IFullHttpRequest request) =>
            ServerAdminModule.Instance.HandlerGetServerStatus(
                HttpMessageReader.Read<ReqGetServerStatus>(request, maxBytes: 8192, postOnly: true, strictModule: true));

        [HttpRequestMapping("/Internal/SetServerStatus")]
        public Task<string> Set(IFullHttpRequest request) =>
            ServerAdminModule.Instance.HandlerSetServerStatus(
                HttpMessageReader.Read<ReqSetServerStatus>(request, maxBytes: 8192, postOnly: true, strictModule: true));
    }
}
