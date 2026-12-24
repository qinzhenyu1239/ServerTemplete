using Game.Core.Db;
using GameServerTests.Gacha;
using MySqlConnector;
using System.Configuration;
using System.Reflection;

namespace GameServerTests.Database;

public sealed class WorkerDatabaseTests
{
    [Fact]
    public void LeavesCapacityForOrdinaryCallers()
    {
        var service = new DBService();
        Assert.Throws<ConfigurationErrorsException>(() => service.WorkerFactory("MaximumPoolSize=2", 2));
        var start = service.WorkerFactory("MaximumPoolSize=2", 1);
        using (var scope = start())
        {
            Assert.NotNull(scope);
            bool granted = true;
            var other = new Thread(() => { using var second = start(); granted = second != null; });
            other.Start();
            other.Join();
            Assert.False(granted);
        }
        using var replacement = start();
        Assert.NotNull(replacement);
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public void ReusesSessionResetsStateAndDiscardsBrokenOrUnfinishedTransactions()
    {
        var cs = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString())
        {
            MaximumPoolSize = 3, Pooling = true, ConnectionTimeout = 3
        }.ConnectionString;
        var service = new DBService();
        typeof(DBService).GetField("connGameDataStr", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(service, new ConnectionStringSettings("connGameDataStr", cs));
        var start = service.WorkerFactory(cs, 1);
        MySqlConnection connection;
        using (start())
        {
            int id;
            using (var lease = service.RentGame())
            {
                id = lease.Client.Ado.GetInt("SELECT CONNECTION_ID()");
                connection = (MySqlConnection)lease.Client.Ado.Connection;
                lease.Client.Ado.ExecuteCommand("SET @worker_test = 42");
                using var nested = service.RentGame();
                Assert.NotEqual(id, nested.Client.Ado.GetInt("SELECT CONNECTION_ID()"));
            }
            Assert.Equal(System.Data.ConnectionState.Open, connection.State);
            using (var lease = service.RentGame())
            {
                Assert.Same(connection, lease.Client.Ado.Connection);
                Assert.Equal(id, lease.Client.Ado.GetInt("SELECT CONNECTION_ID()"));
                Assert.Equal(1, lease.Client.Ado.GetInt("SELECT @worker_test IS NULL"));
                Assert.Equal(new MySqlConnectionStringBuilder(cs).Database, lease.Client.Ado.GetString("SELECT DATABASE()"));
                lease.Client.Ado.BeginTran();
                lease.Client.Ado.GetInt("SELECT 1");
            }
            Assert.Equal(System.Data.ConnectionState.Closed, connection.State);
            using (var lease = service.RentGame())
            {
                Assert.Null(lease.Client.Ado.Transaction);
                lease.Client.Ado.GetInt("SELECT 1");
                connection = (MySqlConnection)lease.Client.Ado.Connection;
            }
            using (var lease = service.RentGame())
            {
                lease.Client.Ado.ExecuteCommand("SET SESSION wait_timeout = 1");
            }
            Thread.Sleep(1800);
            using (var lease = service.RentGame())
            {
                Assert.NotSame(connection, lease.Client.Ado.Connection);
                Assert.Equal(1, lease.Client.Ado.GetInt("SELECT 1"));
                connection = (MySqlConnection)lease.Client.Ado.Connection;
            }
        }
        Assert.Equal(System.Data.ConnectionState.Closed, connection.State);
    }
}
