using DotNetty.Codecs.Http;
using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.HttpControllers;

[HttpController]
internal sealed class HttpServerNoticeController
{
    [HttpRequestMapping("/Internal/NoticeChanged")]
    public string NoticeChanged(IFullHttpRequest request) =>
        ServerNoticeModule.Instance.HandlerNoticeChanged(
            HttpMessageReader.Read<ReqNoticeHttp>(request, 65536, postOnly: true, strictModule: true));
}
