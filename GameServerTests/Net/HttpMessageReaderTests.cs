using System.Text;
using DotNetty.Buffers;
using DotNetty.Codecs.Http;
using Framework.Core.Net;
using Framework.Core.Serializer;
using Game.Datas.Messages;
using HttpMethod = DotNetty.Codecs.Http.HttpMethod;
using HttpVersion = DotNetty.Codecs.Http.HttpVersion;

namespace GameServerTests.Net;

public sealed class HttpMessageReaderTests : IDisposable
{
    private readonly MessageFactory previous = MessageFactory.Instance;

    public HttpMessageReaderTests()
    {
        var factory = new MessageFactory();
        factory.InitMeesagePool();
        MessageFactory.Instance = factory;
    }

    public void Dispose() => MessageFactory.Instance = previous;

    private static DefaultFullHttpRequest Request(string body, HttpMethod method = null) =>
        new(HttpVersion.Http11, method ?? HttpMethod.Post, "/", Unpooled.WrappedBuffer(Encoding.UTF8.GetBytes(body)));

    [Fact]
    public async Task CompleteConfigPackageFitsAdminTransportAndRequiresSignature()
    {
        var files = Game.Core.GM_Config.SharedPackage.FromDisk().Files;
        var payload = System.Text.Json.JsonSerializer.Serialize(new { Package = ConfigPublicationTests.Pack(files) });
        var packet = MessagePusher.PackMessage(new ReqAdminConfig { serverId = 5, payload = payload }, 0);
        var request = Request(Convert.ToBase64String(packet));
        try
        {
            var message = HttpMessageReader.Read<ReqAdminConfig>(request, 16 * 1024 * 1024, true, true);
            Assert.Equal(payload, message.payload);
            var controller = new Game.Entries.HttpControllers.HttpConfigAdminController();
            Assert.Contains("error", await controller.ValidateConfig(request));
        }
        finally { request.Release(); }
    }

    [Fact]
    public async Task MailAdminRejectsUnsignedOperationsBeforePersistence()
    {
        var packet = MessagePusher.PackMessage(new ReqAdminMail { serverId = 5, payload = "{}" }, 0);
        var request = Request(Convert.ToBase64String(packet));
        try
        {
            var controller = new Game.Entries.HttpControllers.HttpPlayerAdminController();
            var response = await controller.MailAdmin(request);
            Assert.Contains("error", response);
        }
        finally { request.Release(); }
    }

    [Fact]
    public void PlayerPacketPreservesRouteTagAndLegacyMachineByte()
    {
        const long id = 9000000001;
        var packet = MessagePusher.PackMessage(new ReqSelectPlayer(), id);
        packet[1] = 4;
        var request = Request(Convert.ToBase64String(packet));
        try
        {
            Assert.NotNull(HttpMessageReader.Read<ReqSelectPlayer>(request, out long tag));
            Assert.Equal(id, tag);
            Assert.Null(HttpMessageReader.Read<ReqSelectPlayer>(request, strictModule: true));
            Assert.Null(HttpMessageReader.Read<ReqGuestLogin>(request, out long wrongTag));
            Assert.Equal(0, wrongTag);
        }
        finally { request.Release(); }
    }

    [Fact]
    public void ManagementEnforcesPostAndSizeBeforeDecoding()
    {
        var packet = MessagePusher.PackMessage(new ReqGetServerStatus { serverId = 5 }, 0);
        var body = Convert.ToBase64String(packet);
        var post = Request(body);
        var get = Request(body, HttpMethod.Get);
        try
        {
            Assert.Equal(5, HttpMessageReader.Read<ReqGetServerStatus>(post, body.Length, true, true).serverId);
            Assert.Null(HttpMessageReader.Read<ReqGetServerStatus>(post, body.Length - 1));
            Assert.Null(HttpMessageReader.Read<ReqGetServerStatus>(get, postOnly: true));
            Assert.Null(HttpMessageReader.Read<ReqInvalidateAccountSession>(post));
        }
        finally { post.Release(); get.Release(); }
    }

    [Fact]
    public async Task ResourceRoutesRequireAuthAndRejectSwappedCommands()
    {
        var controller = new Game.Entries.HttpControllers.HttpPlayerAdminController();
        var inventory = Request(Convert.ToBase64String(MessagePusher.PackMessage(
            new ReqAdminGetPlayerResources { serverId = 5, playerId = 31, filters = "{}", page = 1 }, 0)));
        var income = Request(Convert.ToBase64String(MessagePusher.PackMessage(
            new ReqAdminGetPlayerIncome { serverId = 5, playerId = 31, filters = "{}", page = 1 }, 0)));
        try
        {
            Assert.Contains("invalid", await controller.GetPlayerIncome(inventory));
            Assert.Contains("invalid", await controller.GetPlayerResources(income));
            Assert.Contains("unauthorized", await controller.GetPlayerResources(inventory));
            Assert.Contains("unauthorized", await controller.GetPlayerIncome(income));
        }
        finally { inventory.Release(); income.Release(); }
    }

    [Fact]
    public async Task ManagementRoutesRejectTheOtherCommand()
    {
        var controller = new Game.Entries.HttpControllers.HttpServerAdminController();
        var query = Request(Convert.ToBase64String(MessagePusher.PackMessage(new ReqGetServerStatus { serverId = 5 }, 0)));
        var update = Request(Convert.ToBase64String(MessagePusher.PackMessage(
            new ReqSetServerStatus { serverId = 5, operationStatus = 2 }, 0)));
        try
        {
            Assert.Contains("invalid", await controller.Get(update));
            Assert.Contains("invalid", await controller.Set(query));
            Assert.Contains("unauthorized", await controller.Get(query));
            Assert.Contains("unauthorized", await controller.Set(update));
        }
        finally { query.Release(); update.Release(); }
    }

    [Fact]
    public async Task LoginAccountLookupRequiresItsOwnSignedPost()
    {
        var controller = new Game.Entries.HttpControllers.HttpAccountAdminController();
        var message = new ReqAdminGetAccountBasicInfo { serverId = 7, accountName = "查找用户" };
        Assert.Equal(101, message.GetModule());
        Assert.Equal(1033, message.GetCmd());
        string body = Convert.ToBase64String(MessagePusher.PackMessage(message, 0));
        var post = Request(body);
        var get = Request(body, HttpMethod.Get);
        var player = Request(Convert.ToBase64String(MessagePusher.PackMessage(
            new ReqAdminGetPlayerBasicInfo { serverId = 7, playerId = 31 }, 0)));
        try
        {
            Assert.Contains("unauthorized", await controller.GetAccountBasicInfo(post));
            Assert.Contains("invalid", await controller.GetAccountBasicInfo(get));
            Assert.Contains("invalid", await controller.GetAccountBasicInfo(player));
        }
        finally { post.Release(); get.Release(); player.Release(); }
    }

    [Fact]
    public void LoginControllerDispatchesOnlyExpectedTicketPackets()
    {
        var controller = new Game.Entries.HttpControllers.HttpAuthController();
        var ticket = Request(Convert.ToBase64String(MessagePusher.PackMessage(new ReqIssueGameTicket(), 0)));
        var other = Request(Convert.ToBase64String(MessagePusher.PackMessage(new ReqGuestLogin(), 0)));
        try
        {
            var response = Assert.IsType<ResIssueGameTicket>(controller.DoReqIssueGameTicket(ticket));
            Assert.Equal((int)Game.Respones.InvalidParams, response.status);
            Assert.Null(controller.DoReqIssueGameTicket(other));
        }
        finally { ticket.Release(); other.Release(); }
    }

    [Fact]
    public async Task PersonalCenterRoutesRejectSwappedCommandsAndUnknownSessions()
    {
        var controller = new Game.Entries.HttpControllers.HttpAuthController();
        var change = Request(Convert.ToBase64String(MessagePusher.PackMessage(new ReqChangePassword
        {
            accessToken = "unknown", oldPassword = "old-password", newPassword = "new-password"
        }, 0)));
        var cancel = Request(Convert.ToBase64String(MessagePusher.PackMessage(new ReqCancelAccount
        {
            accessToken = "unknown", password = "old-password"
        }, 0)));
        var get = Request(Convert.ToBase64String(MessagePusher.PackMessage(new ReqCancelAccount(), 0)), HttpMethod.Get);
        try
        {
            Assert.Null(await controller.DoCancelAccount(get));
            Assert.Null(await controller.DoChangePassword(cancel));
            Assert.Null(await controller.DoCancelAccount(change));
            Assert.Equal(-108, Assert.IsType<ResChangePassword>(await controller.DoChangePassword(change)).status);
            Assert.Equal(-108, Assert.IsType<ResCancelAccount>(await controller.DoCancelAccount(cancel)).status);
        }
        finally { change.Release(); cancel.Release(); get.Release(); }
    }

    [Theory]
    [InlineData("")]
    [InlineData("invalid!")]
    [InlineData("AQID")]
    public void RejectsEmptyMalformedAndShortPackets(string body)
    {
        var request = Request(body);
        try { Assert.Null(HttpMessageReader.Read<ReqUserLogin>(request)); }
        finally { request.Release(); }
    }
}
