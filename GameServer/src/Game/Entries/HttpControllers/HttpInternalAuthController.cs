using DotNetty.Codecs.Http;
using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.HttpControllers
{
    [HttpController]
    internal sealed class HttpInternalAuthController
    {
        [HttpRequestMapping("/Internal/InvalidateAccountSession")]
        public object InvalidateAccountSession(IFullHttpRequest request)
            => HttpMessageReader.Read<ReqInvalidateAccountSession>(request, maxBytes: 4096) is { } message
                ? GameAuthModule.Instance.HandlerSessionInvalidation(message) : null;
    }
}
