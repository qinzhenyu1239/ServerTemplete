using System.Configuration;
using System.Text.RegularExpressions;
using Framework.Core.Serializer;
using Game;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Auth;
using Game.Core.GM_Config;
using Game.Datas.Messages;
using Game.Entries.Modules;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests;

public sealed class AuthLoginTests
{
    private const string Username = "login_test";
    private const string Password = "test-password";

    [Fact]
    public void LoginAndLogoutMessagesRoundTripWithOriginalCommandNumbers()
    {
        const long id = 120707736550785024;
        var manual = RoundTrip(new ReqUserLogin { uname = Username, upwd = Password }, 1001);
        Assert.Equal(Username, manual.uname);
        Assert.Equal(Password, manual.upwd);
        Assert.Equal(0, manual.accountId);
        Assert.True(string.IsNullOrEmpty(manual.refreshToken));

        var automatic = RoundTrip(new ReqUserLogin { accountId = id, refreshToken = "remember" }, 1001);
        Assert.Equal(id, automatic.accountId);
        Assert.Equal("remember", automatic.refreshToken);
        var response = RoundTrip(new ResUserLogin
        {
            status = 1, uinfo = new AccountInfo { unick = "测试" }, accountIdOrOpenId = id,
            accessToken = "access", refreshToken = "replacement",
            accessTokenExpiresAtUnixSeconds = 2200001800, refreshTokenExpiresAtUnixSeconds = 2200604800
        }, 1002);
        Assert.Equal("测试", response.uinfo.unick);
        Assert.Equal(id, response.accountIdOrOpenId);
        Assert.Equal("access", response.accessToken);
        Assert.Equal("replacement", response.refreshToken);
        Assert.Equal(2200001800L, response.accessTokenExpiresAtUnixSeconds);
        Assert.Equal(2200604800L, response.refreshTokenExpiresAtUnixSeconds);

        var logout = RoundTrip(new ReqUserLogout
        {
            accountId = id, accessToken = "access", refreshToken = "replacement"
        }, 1008);
        Assert.Equal(id, logout.accountId);
        Assert.Equal("access", logout.accessToken);
        Assert.Equal("replacement", logout.refreshToken);
    }

    [DatabaseFact, Trait("Category", "Database")]
    public Task OnlyExplicitRegistrationCreatesAnAccount() => WithAuthDatabase(async db =>
    {
        Assert.Equal(-110, (await Login()).status);
        Assert.Equal(0, await GachaMySqlTestEnvironment.ReadScalarAsync(db, "SELECT COUNT(*) FROM account"));
        Assert.Equal(1, Register().status);
        Assert.Equal(-104, Register("different-password").status);
        Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(db, "SELECT COUNT(*) FROM account"));
        Assert.Equal(-105, (await Login("different-password")).status);
        var login = await Login();
        Assert.Equal(1, login.status);
        Assert.Equal(await GachaMySqlTestEnvironment.ReadScalarAsync(db, "SELECT uid FROM account"), login.accountIdOrOpenId);
        Assert.NotNull(login.uinfo);
        Assert.True(GM_AuthSessionMgr.Instance.ValidateAccessToken(login.accessToken).IsSuccess);
    });

    [DatabaseFact, Trait("Category", "Database")]
    public Task AutomaticLoginRotatesTokensAndRestartsTheSevenDayWindow() => WithAuthDatabase(async db =>
    {
        Assert.Equal(1, Register().status);
        long start = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var first = await Login();
        await AssertLoginWindow(db, first, start);

        // Simulate a return shortly before expiry without waiting for a week.
        await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db,
            "UPDATE account SET refresh_token_expire_at=UTC_TIMESTAMP() + INTERVAL 5 MINUTE");
        GM_AccountEntityMgr.Instance.Init();
        start = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var next = await Refresh(first);
        await AssertLoginWindow(db, next, start);
        Assert.Equal(first.accountIdOrOpenId, next.accountIdOrOpenId);
        Assert.NotEqual(first.refreshToken, next.refreshToken);
        Assert.NotEqual(first.accessToken, next.accessToken);
        Assert.False(GM_AuthSessionMgr.Instance.ValidateAccessToken(first.accessToken).IsSuccess);
        Assert.Equal(-108, (await Refresh(first)).status);
        Assert.True(GM_AuthSessionMgr.Instance.ValidateAccessToken(next.accessToken).IsSuccess);

        await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db,
            "UPDATE account SET refresh_token_expire_at=UTC_TIMESTAMP()");
        GM_AccountEntityMgr.Instance.Init();
        Assert.Equal(-108, (await Refresh(next)).status);
        Assert.Equal(1, (await Login()).status);
    });

    [DatabaseFact, Trait("Category", "Database")]
    public Task InvalidRequestsDoNotRotateOrExtendTheCurrentCredential() => WithAuthDatabase(async db =>
    {
        Assert.Equal(1, Register().status);
        var login = await Login();
        Assert.Equal(1, login.status);
        await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db,
            "UPDATE account SET refresh_token_expire_at = UTC_TIMESTAMP() + INTERVAL 1 HOUR");
        const string expiry = "SELECT TIMESTAMPDIFF(SECOND,'1970-01-01',refresh_token_expire_at) FROM account";
        long before = await GachaMySqlTestEnvironment.ReadScalarAsync(db, expiry);
        var mixed = new ReqUserLogin
        {
            uname = Username, upwd = Password, accountId = login.accountIdOrOpenId, refreshToken = login.refreshToken
        };
        Assert.Equal(-103, (await AuthModule.Instance.HandlerReqUserLoginAsync(mixed)).status);
        Assert.Equal(-108, (await AuthModule.Instance.HandlerReqUserLoginAsync(new ReqUserLogin
        {
            accountId = login.accountIdOrOpenId, refreshToken = "wrong"
        })).status);
        Assert.Equal(-108, (await AuthModule.Instance.HandlerReqUserLogoutAsync(new ReqUserLogout
        {
            accountId = login.accountIdOrOpenId, refreshToken = "wrong"
        })).status);
        Assert.Equal(before, await GachaMySqlTestEnvironment.ReadScalarAsync(db, expiry));
        Assert.True(GM_AuthSessionMgr.Instance.ValidateAccessToken(login.accessToken).IsSuccess);
        Assert.Equal(1, (await Refresh(login)).status);
    });

    [DatabaseFact, Trait("Category", "Database")]
    public Task DelayedOldDeviceLogoutCannotRevokeTheLatestLogin() => WithAuthDatabase(async db =>
    {
        Assert.Equal(1, Register().status);
        var old = await Login();
        var current = await Login();
        Assert.Equal(1, old.status);
        Assert.Equal(1, current.status);
        Assert.Equal(-108, (await Refresh(old)).status);
        await AuthModule.Instance.HandlerReqUserLogoutAsync(new ReqUserLogout
        {
            accessToken = old.accessToken, accountId = old.accountIdOrOpenId, refreshToken = old.refreshToken
        });
        Assert.True(GM_AuthSessionMgr.Instance.ValidateAccessToken(current.accessToken).IsSuccess);
        Assert.Equal(1, (await Refresh(current)).status);
    });

    [DatabaseFact, Trait("Category", "Database")]
    public Task BothRefreshOnlyAndLegacyAccessOnlyLogoutRevokeRememberedLogin() => WithAuthDatabase(async db =>
    {
        Assert.Equal(1, Register().status);
        var remembered = await Login();
        Assert.Equal(1, remembered.status);
        var logout = await AuthModule.Instance.HandlerReqUserLogoutAsync(new ReqUserLogout
        {
            accountId = remembered.accountIdOrOpenId, refreshToken = remembered.refreshToken
        });
        Assert.Equal(1, logout.status);
        Assert.Equal(-108, (await Refresh(remembered)).status);

        var legacy = await Login();
        Assert.Equal(1, legacy.status);
        logout = await AuthModule.Instance.HandlerReqUserLogoutAsync(new ReqUserLogout { accessToken = legacy.accessToken });
        Assert.Equal(1, logout.status);
        Assert.False(GM_AuthSessionMgr.Instance.ValidateAccessToken(legacy.accessToken).IsSuccess);
        Assert.Equal(-108, (await Refresh(legacy)).status);
    });

    [DatabaseFact, Trait("Category", "Database")]
    public Task ConcurrentLoginsLeaveOneCurrentPairAndRefreshCanOnlyWinOnce() => WithAuthDatabase(async db =>
    {
        var registrations = await Task.WhenAll(Task.Run(() => Register()), Task.Run(() => Register()));
        Assert.Equal(new[] { -104, 1 }, registrations.Select(r => r.status).Order());
        var logins = await Task.WhenAll(Task.Run(() => Login()), Task.Run(() => Login()));
        Assert.All(logins, login => Assert.Equal(1, login.status));
        var current = Assert.Single(logins, login => GM_AuthSessionMgr.Instance.ValidateAccessToken(login.accessToken).IsSuccess);
        var old = Assert.Single(logins, login => login != current);
        Assert.Equal(-108, (await Refresh(old)).status);

        var attempts = await Task.WhenAll(Task.Run(() => Refresh(current)), Task.Run(() => Refresh(current)));
        Assert.Equal(new[] { -108, 1 }, attempts.Select(r => r.status).Order());
        var winner = Assert.Single(attempts, r => r.status == 1);
        Assert.True(GM_AuthSessionMgr.Instance.ValidateAccessToken(winner.accessToken).IsSuccess);
        Assert.Equal(1, (await Refresh(winner)).status);
    });

    private static T RoundTrip<T>(T message, short command) where T : Message
    {
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(message, stream, out string error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(T), stream, out Message result, out error), error);
        Assert.Equal(command, result.GetCmd());
        return Assert.IsType<T>(result);
    }

    private static ResRegisterUser Register(string password = Password) =>
        AuthModule.Instance.HandlerReqRegisterUser(new ReqRegisterUser
        {
            uname = Username, upwd = password, channal = (int)Channal.SelfChannal
        });

    private static Task<ResUserLogin> Login(string password = Password) =>
        AuthModule.Instance.HandlerReqUserLoginAsync(new ReqUserLogin { uname = Username, upwd = password });

    private static Task<ResUserLogin> Refresh(ResUserLogin previous) =>
        AuthModule.Instance.HandlerReqUserLoginAsync(new ReqUserLogin
        {
            accountId = previous.accountIdOrOpenId, refreshToken = previous.refreshToken
        });

    private static async Task AssertLoginWindow(MySqlConnection db, ResUserLogin login, long start)
    {
        Assert.Equal(1, login.status);
        Assert.False(string.IsNullOrWhiteSpace(login.refreshToken));
        Assert.NotEqual(login.accessToken, login.refreshToken);
        Assert.True(login.accessTokenExpiresAtUnixSeconds > start);
        const long week = 7 * 24 * 60 * 60;
        Assert.InRange(login.refreshTokenExpiresAtUnixSeconds, start + week, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + week);
        Assert.Equal(login.refreshTokenExpiresAtUnixSeconds, await GachaMySqlTestEnvironment.ReadScalarAsync(db,
            "SELECT TIMESTAMPDIFF(SECOND, '1970-01-01', refresh_token_expire_at) FROM account"));
        await using var query = new MySqlCommand("SELECT refresh_token_hash FROM account", db);
        string hash = Assert.IsType<string>(await query.ExecuteScalarAsync());
        Assert.Matches("^[0-9a-fA-F]{64}$", hash);
        Assert.NotEqual(login.refreshToken, hash);
    }

    private static async Task WithAuthDatabase(Func<MySqlConnection, Task> test)
    {
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString())
        {
            Database = "", Pooling = false
        };
        string schema = "auth_login_test_" + Guid.NewGuid().ToString("N");
        string sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
        var create = Regex.Match(sql, "CREATE TABLE IF NOT EXISTS `account` [(][^;]+[)] ENGINE=[^;]+;");
        Assert.True(create.Success, "Missing account table definition");
        await using var db = await GachaMySqlTestEnvironment.OpenConnectionAsync(builder.ConnectionString);
        Task Execute(string command) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db, command);
        using var config = GM_ConfigMgr.Instance.Use(new ConfigSnapshot(0));
        var previous = DBService.Instance;
        var service = new DBService();
        await Execute($"CREATE DATABASE `{schema}` CHARACTER SET utf8mb4");
        try
        {
            await db.ChangeDatabaseAsync(schema);
            await Execute(create.Value);
            builder.Database = schema;
            service.Init(ServerRole.Login, new ConnectionStringSettingsCollection
            {
                new ConnectionStringSettings("connAuthUserStr", builder.ConnectionString)
            });
            DBService.Instance = service;
            GM_AccountEntityMgr.Instance.Init();
            string previousSecret = Environment.GetEnvironmentVariable("GAME_TICKET_HMAC_SECRET");
            try
            {
                Environment.SetEnvironmentVariable("GAME_TICKET_HMAC_SECRET", "auth-login-tests-only-secret-0123456789");
                GM_AuthSessionMgr.Instance.Init();
            }
            finally { Environment.SetEnvironmentVariable("GAME_TICKET_HMAC_SECRET", previousSecret); }
            await test(db);
        }
        finally
        {
            DBService.Instance = previous;
            service.ConfigureTimings(false);
            GM_AccountEntityMgr.Instance.Init();
            await GM_AuthSessionMgr.Instance.StopLogoutRetriesAsync();
            await Execute($"DROP DATABASE `{schema}`");
        }
    }
}
