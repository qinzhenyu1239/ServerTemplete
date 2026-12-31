using System.Configuration;
using Game;
using Game.Core.Db;

namespace GameServerTests.Database;

public sealed class DatabaseRoleTests
{
    private const string Connection = "Server=127.0.0.1;Port=1;Database=unused;User ID=test";

    [Fact]
    public void OnlyServerZoneCanUseTheNoticeConnection()
    {
        var service = new DBService();
        var settings = new ConnectionStringSettingsCollection
        {
            new ConnectionStringSettings("connGlobalDataStr", Connection),
            new ConnectionStringSettings("connAuthUserStr", Connection),
            new ConnectionStringSettings("connGameDataStr", Connection)
        };
        service.Init(ServerRole.ServerZone, settings);
        using var global = service.GetGlobalInstance();
        Assert.Throws<InvalidOperationException>(() => service.GetGameInstance());
        Assert.Throws<InvalidOperationException>(() => service.GetAuthInstance());
        foreach (var role in new[] { ServerRole.Login, ServerRole.Game, ServerRole.Gateway })
        {
            service.Init(role, settings);
            Assert.Throws<InvalidOperationException>(() => service.GetGlobalInstance());
        }
    }

    [Fact]
    public void GameDoesNotNeedOrAcceptAnAccountConnection()
    {
        var service = new DBService();
        var connections = new ConnectionStringSettingsCollection
        {
            new ConnectionStringSettings("connGameDataStr", Connection)
        };
        service.Init(ServerRole.Game, connections);
        using var game = service.GetGameInstance();
        Assert.Throws<InvalidOperationException>(() => service.GetAuthInstance());

        connections.Add(new ConnectionStringSettings("connAuthUserStr", Connection));
        service.Init(ServerRole.Game, connections);
        Assert.Throws<InvalidOperationException>(() => service.GetAuthInstance());
    }

    [Fact]
    public void LoginOnlyRequiresTheAccountConnection()
    {
        var service = new DBService();
        service.Init(ServerRole.Login, new ConnectionStringSettingsCollection
        {
            new ConnectionStringSettings("connAuthUserStr", Connection)
        });
        using var auth = service.GetAuthInstance();
        Assert.Throws<InvalidOperationException>(() => service.GetGameInstance());
    }
}
