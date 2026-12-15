using DotNetty.Transport.Channels.Embedded;
using Framework.Core.Net;
using Game.Core.GM_ServerAdmin;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace GameServerTests;

public sealed class ServerAdminTests
{
    [Fact]
    public void MaintenanceRefusesNewLoginsWithoutClosingExistingPlayers()
    {
        var manager = GM_ServerAdminMgr.Instance;
        var field = typeof(GM_ServerAdminMgr).GetField("current",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var old = manager.Current;
        var prior = new IdSession { client = new EmbeddedChannel(), playerId = 101 };
        var incoming = new IdSession();
        var sessions = SessionMgr.Instance;
        sessions.BindAuthenticatedAccount(prior, 900321, "existing");
        try
        {
            int id = int.TryParse(System.Configuration.ConfigurationManager.AppSettings["ServerId"], out int n) ? n : 1;
            field.SetValue(manager, new ServerSettings(id, 2, "维护", 1, 1));
            var response = GameAuthModule.Instance.HandlerReqGameAuthenticate(incoming,
                new ReqGameAuthenticate { serverId = id, gameTicket = "not-consumed" });
            Assert.Equal("服务器维护中", response.errorMessage);
            Assert.True(sessions.ConsumeCloseAfterNextResponse(incoming));
            Assert.True(prior.client.Active && sessions.IsCurrentConnection(prior));
        }
        finally
        {
            field.SetValue(manager, old);
            sessions.UnbindAuthenticatedAccount(prior);
            sessions.ConsumeCloseAfterNextResponse(incoming);
            prior.client.CloseAsync();
        }
    }

    [Fact]
    public async Task MissingCredentialsCannotReadOrModify()
    {
        var module = ServerAdminModule.Instance;
        Assert.Contains("unauthorized", await module.HandlerGetServerStatus(new ReqGetServerStatus { serverId = 5 }));
        Assert.Contains("unauthorized", await module.HandlerSetServerStatus(
            new ReqSetServerStatus { serverId = 5, operationStatus = 2 }));
    }

    [Fact]
    public async Task ConcurrentRequestsShareTheSameHostSample()
    {
        var first = HostSampler.Sample();
        Assert.Same(first, HostSampler.Sample());
        var sample = await first;
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            Assert.InRange(sample.CpuUsage!.Value, 0, 100);
            Assert.InRange(sample.MemoryUsed!.Value, 1, sample.MemoryTotal!.Value);
            Assert.InRange(sample.DiskUsed!.Value, 0, sample.DiskTotal!.Value);
        }
    }

    [Fact]
    public async Task OnlineCountIgnoresReplacedAndClosedConnections()
    {
        var sessions = new SessionMgr();
        var original = new IdSession { client = new EmbeddedChannel(), playerId = 100 };
        var replacement = new IdSession { client = new EmbeddedChannel(), playerId = 100 };
        sessions.BindAuthenticatedAccount(original, 10, "old");
        Assert.Equal(1, sessions.OnlinePlayerCount);
        sessions.BindAuthenticatedAccount(replacement, 10, "new");
        sessions.UnbindAuthenticatedAccount(original);
        Assert.Equal(1, sessions.OnlinePlayerCount);
        await replacement.client.CloseAsync();
        Assert.Equal(0, sessions.OnlinePlayerCount);
    }

    [Fact]
    public void UnauthenticatedConnectionsDoNotCount()
    {
        var sessions = new SessionMgr();
        var session = sessions.CreateIdSession(null);
        Assert.Equal(0, sessions.OnlinePlayerCount);
        sessions.BindAuthenticatedAccount(session, 1, "test");
        Assert.Equal(0, sessions.OnlinePlayerCount);
        sessions.UnbindAuthenticatedAccount(session);
    }
}
