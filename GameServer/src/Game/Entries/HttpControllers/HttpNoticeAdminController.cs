using System.Text;
using System.Threading.Tasks;
using DotNetty.Codecs.Http;
using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Core.GM_Notice;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.HttpControllers;

[HttpController]
internal sealed class HttpNoticeAdminController
{
    private static ReqNoticeHttp Read(IFullHttpRequest request) =>
        HttpMessageReader.Read<ReqNoticeHttp>(request, 65536, postOnly: true, strictModule: true);

    [HttpRequestMapping("/PullNotice")]
    public string PullNotice(IFullHttpRequest request) => NoticeModule.Instance.PublicList(ReadPublic(request));

    private static NoticePull ReadPublic(IFullHttpRequest request)
    {
        if (request?.Method != HttpMethod.Post || request.Content.ReadableBytes > 1024) return null;
        if (request.Content.ReadableBytes == 0) return new(0, "");
        var json = request.Content.ToString(request.Content.ReaderIndex, request.Content.ReadableBytes, Encoding.UTF8);
        return NoticeJson.Parse<NoticePull>(json);
    }

    [HttpRequestMapping("/Internal/GetNoticeList")]
    public Task<string> GetNoticeList(IFullHttpRequest request) =>
        NoticeModule.Instance.Admin(nameof(GetNoticeList), Read(request));

    [HttpRequestMapping("/Internal/GetNoticeDetail")]
    public Task<string> GetNoticeDetail(IFullHttpRequest request) =>
        NoticeModule.Instance.Admin(nameof(GetNoticeDetail), Read(request));

    [HttpRequestMapping("/Internal/SaveNotice")]
    public Task<string> SaveNotice(IFullHttpRequest request) =>
        NoticeModule.Instance.Admin(nameof(SaveNotice), Read(request));

    [HttpRequestMapping("/Internal/PublishNotice")]
    public Task<string> PublishNotice(IFullHttpRequest request) =>
        NoticeModule.Instance.Admin(nameof(PublishNotice), Read(request));

    [HttpRequestMapping("/Internal/WithdrawNotice")]
    public Task<string> WithdrawNotice(IFullHttpRequest request) =>
        NoticeModule.Instance.Admin(nameof(WithdrawNotice), Read(request));

    [HttpRequestMapping("/Internal/GetNoticeSync")]
    public Task<string> GetNoticeSync(IFullHttpRequest request) =>
        NoticeModule.Instance.Admin(nameof(GetNoticeSync), Read(request));

    [HttpRequestMapping("/Internal/RetryNoticeSync")]
    public Task<string> RetryNoticeSync(IFullHttpRequest request) =>
        NoticeModule.Instance.Admin(nameof(RetryNoticeSync), Read(request));

    [HttpRequestMapping("/Internal/GetServerNotice")]
    public string GetServerNotice(IFullHttpRequest request) =>
        NoticeModule.Instance.Server(nameof(GetServerNotice), Read(request));

    [HttpRequestMapping("/Internal/AckServerNotice")]
    public string AckServerNotice(IFullHttpRequest request) =>
        NoticeModule.Instance.Server(nameof(AckServerNotice), Read(request));
}
