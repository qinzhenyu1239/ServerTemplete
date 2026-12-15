using DotNetty.Transport.Channels.Embedded;
using Framework.Core.Net;
using Game.Core.GM_ServerAdmin;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace GameServerTests;

public sealed class ServerAdminTests
{
    [Fact]
    public async Task MaintenanceDisconnectsOnlyAuthenticatedTcpPlayers()
    {
        var manager = new GM_ServerAdminMgr();
        var previousSessions = SessionMgr.Instance;
        var previousEntities = Game.Core.EntityMgr.GM_EntityMgr.Instance;
        var sessions = SessionMgr.Instance = new SessionMgr();
        Game.Core.EntityMgr.GM_EntityMgr.Instance = new Game.Core.EntityMgr.GM_EntityMgr();
        Game.Core.EntityMgr.GM_EntityMgr.Instance.Init();
        var first = new EmbeddedChannel(new TcpSocketServerHandler());
        var second = new EmbeddedChannel(new TcpSocketServerHandler());
        var websocket = new EmbeddedChannel();
        var guest = new EmbeddedChannel();
        try
        {
            var tcp1 = sessions.GetSessionBy(first);
            var tcp2 = sessions.GetSessionBy(second);
            var ws = sessions.CreateIdSession(websocket, true);
            sessions.CreateIdSession(guest);
            tcp1.playerId = 101;
            tcp2.playerId = 102;
            ws.playerId = 103;
            sessions.BindAuthenticatedAccount(tcp1, 101, "first");
            sessions.BindAuthenticatedAccount(tcp2, 102, "second");
            sessions.BindAuthenticatedAccount(ws, 103, "ws");
            var running = new ServerSettings(5, 1, null, null, 1);
            await manager.ApplyCommittedAsync(running);
            Assert.Equal(3, sessions.OnlinePlayerCount);

            await manager.ApplyCommittedAsync(running with { OperationStatus = 2 });
            first.RunPendingTasks();
            second.RunPendingTasks();
            Assert.False(first.Active);
            Assert.False(second.Active);
            Assert.False(sessions.IsCurrentConnection(tcp1));
            Assert.False(sessions.IsCurrentConnection(tcp2));
            Assert.True(websocket.Active && sessions.IsCurrentConnection(ws));
            Assert.True(guest.Active);
            Assert.Equal(1, sessions.OnlinePlayerCount);
            await manager.ApplyCommittedAsync(running);
            Assert.False(manager.Maintenance);
            Assert.True(websocket.Active);
        }
        finally
        {
            first.FinishAndReleaseAll();
            second.FinishAndReleaseAll();
            websocket.FinishAndReleaseAll();
            guest.FinishAndReleaseAll();
            SessionMgr.Instance = previousSessions;
            Game.Core.EntityMgr.GM_EntityMgr.Instance = previousEntities;
        }
    }

    [Fact]
    public void MaintenanceRefusesNewLoginsAndInFlightTcpBindings()
    {
        var manager = GM_ServerAdminMgr.Instance;
        var field = typeof(GM_ServerAdminMgr).GetField("current",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        var old = manager.Current;
        var incoming = new IdSession();
        try
        {
            int id = int.TryParse(System.Configuration.ConfigurationManager.AppSettings["ServerId"], out int n) ? n : 1;
            field.SetValue(manager, new ServerSettings(id, 2, "维护", 1, 1));
            var response = GameAuthModule.Instance.HandlerReqGameAuthenticate(incoming,
                new ReqGameAuthenticate { serverId = id, gameTicket = "not-consumed" });
            Assert.Equal("服务器维护中", response.errorMessage);
            Assert.True(SessionMgr.Instance.ConsumeCloseAfterNextResponse(incoming));
            Assert.False(Game.Core.GM_Auth.GM_AuthSessionMgr.Instance.TryBindAuthenticatedGameSession(
                incoming, 900321, "in-flight", 1));
        }
        finally
        {
            field.SetValue(manager, old);
            SessionMgr.Instance.UnbindAuthenticatedAccount(incoming);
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
