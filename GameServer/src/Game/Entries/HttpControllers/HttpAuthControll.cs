using DotNetty.Codecs.Http;
using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;
using System.Threading.Tasks;

namespace Game.Entries.HttpControllers
{
    [HttpController]
    class HttpAuthController
    {
        [HttpRequestMapping("/ReqGuestLogin")]
        public object DoGuestLoginAction(IFullHttpRequest request) =>
            HttpMessageReader.Read<ReqGuestLogin>(request) is { } message ? AuthModule.Instance.HandlerReqGuestLogin(message) : null;

        [HttpRequestMapping("/ReqRegisterUser")]
        public object DoReqRegisterUserAction(IFullHttpRequest request) =>
            HttpMessageReader.Read<ReqRegisterUser>(request) is { } message ? AuthModule.Instance.HandlerReqRegisterUser(message) : null;

        [HttpRequestMapping("/ReqUserLogin")]
        public async Task<object> DoUserLoginAction(IFullHttpRequest request)
            => HttpMessageReader.Read<ReqUserLogin>(request) is { } message ? await AuthModule.Instance.HandlerReqUserLoginAsync(message) : null;

        [HttpRequestMapping("/ReqUserLogout")]
        public async Task<object> DoUserLogout(IFullHttpRequest request) =>
            HttpMessageReader.Read<ReqUserLogout>(request) is { } message ? await AuthModule.Instance.HandlerReqUserLogoutAsync(message) : null;

        [HttpRequestMapping("/ReqChangePassword")]
        public async Task<object> DoChangePassword(IFullHttpRequest request) =>
            HttpMessageReader.Read<ReqChangePassword>(request, postOnly: true, strictModule: true) is { } message
                ? await AuthModule.Instance.HandlerReqChangePasswordAsync(message) : null;

        [HttpRequestMapping("/ReqCancelAccount")]
        public async Task<object> DoCancelAccount(IFullHttpRequest request) =>
            HttpMessageReader.Read<ReqCancelAccount>(request, postOnly: true, strictModule: true) is { } message
                ? await AuthModule.Instance.HandlerReqCancelAccountAsync(message) : null;

        [HttpRequestMapping("/ReqGuestUpgrade")]
        public object DoReqGuestUpgrade(IFullHttpRequest request) =>
            HttpMessageReader.Read<ReqGuestUpgrade>(request) is { } message ? AuthModule.Instance.HandlerReqGuestUpgrade(message) : null;

        [HttpRequestMapping("/ReqIssueGameTicket")]
        public object DoReqIssueGameTicket(IFullHttpRequest request) =>
            HttpMessageReader.Read<ReqIssueGameTicket>(request) is { } message ? AuthModule.Instance.HandlerReqIssueGameTicket(message) : null;
    }
}
