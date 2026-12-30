using System.Configuration;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Framework.Core.Net;
using Game;
using Game.Core.Db;
using Game.Datas.Messages;
using Game.Entries.Modules;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests;

public sealed class AccountAdminTests
{
    private const string Secret = "test-only-account-admin-secret-012345";
    private readonly AccountAdminModule module = new(new HttpAdminAuth(Secret, TimeProvider.System));

    private static ReqAdminGetAccountBasicInfo Signed(long id, string name = "")
    {
        var request = new ReqAdminGetAccountBasicInfo
        {
            serverId = 7, accountId = id, accountName = name,
            timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(), nonce = Guid.NewGuid().ToString("N")
        };
        string encodedName = Convert.ToBase64String(Encoding.UTF8.GetBytes(name));
        string text = FormattableString.Invariant(
            $"GetAccountBasicInfo\n7\n{id}\n{encodedName}\n{request.timestamp}\n{request.nonce}");
        request.signature = Convert.ToBase64String(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes(text)));
        return request;
    }

    [Fact]
    public async Task RequiresPositiveServerAndExactlyOneAccountKey()
    {
        var noZone = Signed(1);
        noZone.serverId = 0;
        foreach (var request in new[] { null, noZone, Signed(0), Signed(-1), Signed(0, " "),
                     Signed(1, "both"), Signed(0, new string('a', 129)) })
            Assert.Equal("""{"error":"invalid"}""", await module.GetAccountBasicInfo(request));
    }

    [Fact]
    public async Task SignatureCoversZoneIdAndName()
    {
        var changedZone = Signed(1);
        changedZone.serverId++;
        var changedId = Signed(1);
        changedId.accountId++;
        var changedName = Signed(0, "测试");
        changedName.accountName += "a";
        foreach (var request in new[] { changedZone, changedId, changedName })
            Assert.Equal("""{"error":"unauthorized"}""", await module.GetAccountBasicInfo(request));
    }

    [Fact]
    public async Task SignedLookupWithoutAnAccountDatabaseFailsClosed()
    {
        var previous = DBService.Instance;
        try
        {
            DBService.Instance = new DBService();
            var request = Signed(12);
            Assert.Equal("""{"error":"unavailable"}""", await module.GetAccountBasicInfo(request));
            Assert.Equal("""{"error":"unauthorized"}""", await module.GetAccountBasicInfo(request));
        }
        finally { DBService.Instance = previous; }
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task ReadsOnlyPublicColumnsByIdOrNameAndReflectsCommittedChanges()
    {
        var config = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString())
        {
            Database = "", Pooling = false
        };
        string schema = "account_admin_test_" + Guid.NewGuid().ToString("N");
        await using var db = await GachaMySqlTestEnvironment.OpenConnectionAsync(config.ConnectionString);
        Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db, sql);
        var previous = DBService.Instance;
        var login = new DBService();
        await Execute($"CREATE DATABASE `{schema}` CHARACTER SET utf8mb4");
        try
        {
            await db.ChangeDatabaseAsync(schema);
            // The query must work without access to any credentials or profile columns.
            await Execute("CREATE TABLE account (uid BIGINT UNSIGNED PRIMARY KEY, uname VARCHAR(100), " +
                          "status INT NOT NULL, is_guest INT UNSIGNED NOT NULL)");
            const long id = 120707736550785024;
            await Execute($"INSERT INTO account VALUES ({id}, '测试账号', 0, 1)");
            config.Database = schema;
            login.Init(ServerRole.Login, new ConnectionStringSettingsCollection
            {
                new ConnectionStringSettings("connAuthUserStr", config.ConnectionString)
            });
            DBService.Instance = login;

            var query = Signed(0, "测试账号");
            using var byName = JsonDocument.Parse(await module.GetAccountBasicInfo(query));
            Assert.Equal(7, byName.RootElement.GetProperty("serverId").GetInt32());
            var data = byName.RootElement.GetProperty("data");
            Assert.Equal(new[] { "accountId", "accountName", "accountStatus", "guest" },
                data.EnumerateObject().Select(p => p.Name).OrderBy(name => name, StringComparer.Ordinal));
            Assert.Equal(id, data.GetProperty("accountId").GetInt64());
            Assert.Equal("测试账号", data.GetProperty("accountName").GetString());
            Assert.Equal(0, data.GetProperty("accountStatus").GetInt32());
            Assert.True(data.GetProperty("guest").GetBoolean());
            Assert.Equal("""{"error":"unauthorized"}""", await module.GetAccountBasicInfo(query));

            await Execute("UPDATE account SET status=2, is_guest=0, uname='改名'");
            using var byId = JsonDocument.Parse(await module.GetAccountBasicInfo(Signed(id)));
            data = byId.RootElement.GetProperty("data");
            Assert.Equal("改名", data.GetProperty("accountName").GetString());
            Assert.Equal(2, data.GetProperty("accountStatus").GetInt32());
            Assert.False(data.GetProperty("guest").GetBoolean());
            Assert.Equal("""{"error":"notFound"}""", await module.GetAccountBasicInfo(Signed(0, "测试账号")));
            Assert.Equal("""{"error":"notFound"}""", await module.GetAccountBasicInfo(Signed(id + 1)));
        }
        finally
        {
            DBService.Instance = previous;
            login.ConfigureTimings(false);
            await Execute($"DROP DATABASE `{schema}`");
        }
    }
}
