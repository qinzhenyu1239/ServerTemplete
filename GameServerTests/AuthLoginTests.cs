using System.Configuration;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Framework.Core.Net;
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
    private const string NewPassword = "changed-password";

    [Fact]
    public void PersonalCenterMessagesRoundTripInTheAuthModule()
    {
        var change = RoundTrip(new ReqChangePassword
        {
            accessToken = "access", oldPassword = Password, newPassword = NewPassword
        }, 1012);
        Assert.Equal(101, change.GetModule());
        Assert.Equal("access", change.accessToken);
        Assert.Equal(Password, change.oldPassword);
        Assert.Equal(NewPassword, change.newPassword);
        var changed = RoundTrip(new ResChangePassword { status = -134, errorMessage = "相同密码" }, 1013);
        Assert.Equal(101, changed.GetModule());
        Assert.Equal((int)Respones.NewPasswordSameAsOld, changed.status);
        Assert.Equal("相同密码", changed.errorMessage);

        var cancel = RoundTrip(new ReqCancelAccount { accessToken = "access", password = Password }, 1014);
        Assert.Equal(101, cancel.GetModule());
        Assert.Equal("access", cancel.accessToken);
        Assert.Equal(Password, cancel.password);
        var cancelled = RoundTrip(new ResCancelAccount { status = -135, errorMessage = "已注销" }, 1015);
        Assert.Equal(101, cancelled.GetModule());
        Assert.Equal((int)Respones.AccountCancelled, cancelled.status);
        Assert.Equal("已注销", cancelled.errorMessage);
    }

    [Fact]
    public async Task PersonalCenterRejectsInvalidRequestsBeforeLookingUpAccounts()
    {
        Assert.Equal(-103, (await AuthModule.Instance.HandlerReqChangePasswordAsync(null)).status);
        Assert.Equal(-103, (await AuthModule.Instance.HandlerReqCancelAccountAsync(null)).status);
        Assert.Equal(-103, (await Change("unknown", " ")).status);
        Assert.Equal(-103, (await Change("unknown", Password, "")).status);
        Assert.Equal(-103, (await Cancel("unknown", " ")).status);
        string oversized = new('x', 513);
        Assert.Equal(-103, (await Change(oversized)).status);
        Assert.Equal(-103, (await Cancel(oversized)).status);
        Assert.Equal(-108, (await Change("unknown")).status);
        Assert.Equal(-108, (await Cancel("unknown")).status);
    }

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

    [DatabaseFact, Trait("Category", "Database")]
    public Task FailedChangesLeaveCurrentCredentialsIntactAndReplacedSessionsCannotMutate() => WithAuthDatabase(async db =>
    {
        var login = await RegisterAndLogin();
        Assert.Equal(-105, (await Change(login.accessToken, "wrong")).status);
        Assert.Equal(-105, (await Cancel(login.accessToken, "wrong")).status);
        Assert.Equal(-134, (await Change(login.accessToken, Password, Password)).status);
        Assert.True(GM_AuthSessionMgr.Instance.ValidateAccessToken(login.accessToken).IsSuccess);
        var current = await Refresh(login);
        Assert.Equal(1, current.status);
        Assert.Equal(-108, (await Change(login.accessToken)).status);
        AssertSessionRevoked(login);
        Assert.Equal(-108, (await Cancel(login.accessToken)).status);
        Assert.Equal(1, (await Refresh(current)).status);
        Assert.Equal(1, (await Login()).status);
    });

    [DatabaseFact, Trait("Category", "Database")]
    public Task PasswordChangeRevokesBothCredentialsAndSurvivesAccountCacheReload() => WithAuthDatabase(async db =>
    {
        var login = await RegisterAndLogin();
        Assert.Equal(1, (await Change(login.accessToken)).status);
        AssertSessionRevoked(login);
        Assert.Equal(-108, (await Refresh(login)).status);
        Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(db,
            "SELECT COUNT(*) FROM account WHERE status=0 AND cancelled_at IS NULL " +
            "AND refresh_token_hash IS NULL AND refresh_token_expire_at IS NULL"));
        Assert.Equal(-105, (await Login()).status);
        Assert.Equal(1, (await Login(NewPassword)).status);
        GM_AccountEntityMgr.Instance.Init();
        Assert.Equal(-105, (await Login()).status);
        var restored = await Login(NewPassword);
        Assert.Equal(1, restored.status);
        Assert.Equal(login.accountIdOrOpenId, restored.accountIdOrOpenId);
    });

    [DatabaseFact, Trait("Category", "Database")]
    public Task CancellationKeepsIdentityAndBlocksLoginBeforeAndAfterCacheReload() => WithAuthDatabase(async db =>
    {
        var login = await RegisterAndLogin();
        long start = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        Assert.Equal(1, (await Cancel(login.accessToken)).status);
        AssertSessionRevoked(login);
        long cancelledAt = await GachaMySqlTestEnvironment.ReadScalarAsync(db,
            "SELECT TIMESTAMPDIFF(SECOND,'1970-01-01',cancelled_at) FROM account " +
            $"WHERE uid={login.accountIdOrOpenId} AND uname='{Username}' AND status=2 " +
            "AND refresh_token_hash IS NULL AND refresh_token_expire_at IS NULL");
        Assert.InRange(cancelledAt, start, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        await AssertCancelled(login);
        GM_AccountEntityMgr.Instance.Init();
        await AssertCancelled(login);
        Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(db, "SELECT COUNT(*) FROM account"));
    });

    [DatabaseFact, Trait("Category", "Database")]
    public Task GuestCannotAdoptACancelledAccountName() => WithAuthDatabase(async db =>
    {
        var login = await RegisterAndLogin();
        Assert.Equal(1, (await Cancel(login.accessToken)).status);
        GM_AccountEntityMgr.Instance.Init();
        var guest = AuthModule.Instance.HandlerReqGuestLogin(new ReqGuestLogin
        {
            guestKey = Guid.NewGuid().ToString("N"), channal = (int)Channal.SelfChannal
        });
        Assert.Equal(1, guest.status);
        var upgrade = AuthModule.Instance.HandlerReqGuestUpgrade(new ReqGuestUpgrade
        {
            accessToken = guest.accessToken, uname = Username, upwd = NewPassword, unick = "Guest"
        });
        Assert.Equal(-104, upgrade.status);
        Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(db,
            "SELECT COUNT(*) FROM account WHERE is_guest=1 AND status=0"));
        await AssertCancelled(login);
    });

    [DatabaseFact, Trait("Category", "Database")]
    public Task FrozenAccountStillReturnsTheOriginalStatus() => WithAuthDatabase(async db =>
    {
        var login = await RegisterAndLogin();
        await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db, "UPDATE account SET status=1");
        GM_AccountEntityMgr.Instance.Init();
        Assert.Equal(-101, (await Login()).status);
        Assert.Equal(-101, (await Refresh(login)).status);
        Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(db,
            "SELECT COUNT(*) FROM account WHERE status=1 AND cancelled_at IS NULL"));
    });

    [DatabaseFact, Trait("Category", "Database")]
    public Task AStaleLoginProcessCannotChangeOrCancelAfterCredentialReplacement() => WithAuthDatabase(async db =>
    {
        var login = await RegisterAndLogin();
        // Model a second Login process rotating the credential while this process still has its cached account.
        await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db,
            "UPDATE account SET refresh_token_hash=REPEAT('a',64)");
        Assert.Equal(-108, (await Change(login.accessToken)).status);
        AssertSessionRevoked(login);
        Assert.Equal(-108, (await Cancel(login.accessToken)).status);
        Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(db,
            "SELECT COUNT(*) FROM account WHERE status=0 AND cancelled_at IS NULL AND refresh_token_hash=REPEAT('a',64)"));
        GM_AccountEntityMgr.Instance.Init();
        Assert.Equal(1, (await Login()).status);
    });

    [DatabaseFact, Trait("Category", "Database")]
    public Task AnotherLoginProcessCanChangePasswordOrCancelWithoutLeavingAnAuthorizedTicketIssuer() =>
        WithAuthDatabase(async db =>
        {
            var login = await RegisterAndLogin();
            var sessions = GM_AuthSessionMgr.Instance;
            Assert.True(sessions.IssueGameTicket(login.accessToken, 1).IsSuccess);
            await using var update = new MySqlCommand(
                "UPDATE account SET upwd=@hash,refresh_token_hash=NULL,refresh_token_expire_at=NULL", db);
            update.Parameters.AddWithValue("@hash", Framework.Core.Utils.UtilsHelper.Md5(NewPassword));
            Assert.Equal(1, await update.ExecuteNonQueryAsync());
            Assert.False(sessions.IssueGameTicket(login.accessToken, 1).IsSuccess);
            AssertSessionRevoked(login);
            var replacement = await Login(NewPassword);
            Assert.Equal(1, replacement.status);
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db,
                "UPDATE account SET status=2,cancelled_at=UTC_TIMESTAMP(),refresh_token_hash=NULL,refresh_token_expire_at=NULL");
            Assert.False(sessions.IssueGameTicket(replacement.accessToken, 1).IsSuccess);
            AssertSessionRevoked(replacement);
            Assert.Equal(-135, (await Login(NewPassword)).status);
            Assert.Equal(-135, (await Refresh(replacement)).status);
        });

    [DatabaseFact, Trait("Category", "Database")]
    public Task PasswordChangeInvalidatesPreviouslyIssuedGameTicket() => CheckIssuedTicket(cancel: false);

    [DatabaseFact, Trait("Category", "Database")]
    public Task CancellationInvalidatesPreviouslyIssuedGameTicket() => CheckIssuedTicket(cancel: true);

    [DatabaseFact, Trait("Category", "Database")]
    public Task StartupReplaysOnlyCommittedCancellationsUntilAcknowledged() => WithAuthDatabase(async db =>
    {
        var login = await RegisterAndLogin();
        Assert.Equal(1, (await Cancel(login.accessToken)).status);
        string folder = Directory.CreateTempSubdirectory("account-replay-").FullName;
        string committed = Path.Combine(folder, login.accountIdOrOpenId + ".pending");
        string interrupted = Path.Combine(folder, "999.pending");
        await File.WriteAllTextAsync(committed, "");
        await File.WriteAllTextAsync(interrupted, "");
        using var port = new TcpListener(IPAddress.Loopback, 0);
        port.Start();
        string url = $"http://127.0.0.1:{((IPEndPoint)port.LocalEndpoint).Port}/";
        port.Stop();
        using var receiver = new HttpListener();
        receiver.Prefixes.Add(url);
        receiver.Start();
        var restarted = new GM_AuthSessionMgr();
        string previous = Environment.GetEnvironmentVariable("GAME_TICKET_HMAC_SECRET");
        try
        {
            Environment.SetEnvironmentVariable("GAME_TICKET_HMAC_SECRET", "auth-login-tests-only-secret-0123456789");
            restarted.Init(new Dictionary<int, string> { [1] = url + "Internal/InvalidateAccountSession" });
            GM_AccountEntityMgr.Instance.Init();
            restarted.RecoverAccountCancellations(folder);
            Assert.False(File.Exists(interrupted));
            Assert.True(File.Exists(committed));
            await ReceiveInvalidation(receiver, login.accountIdOrOpenId);
            for (int i = 0; i < 100 && File.Exists(committed); i++) await Task.Delay(20);
            Assert.False(File.Exists(committed));
        }
        finally
        {
            Environment.SetEnvironmentVariable("GAME_TICKET_HMAC_SECRET", previous);
            await restarted.StopLogoutRetriesAsync();
            File.Delete(committed);
            File.Delete(interrupted);
            Directory.Delete(folder);
        }
    });

    private static Task CheckIssuedTicket(bool cancel) => WithAuthDatabase(async db =>
    {
        var login = await RegisterAndLogin();
        var sessions = GM_AuthSessionMgr.Instance;
        using var port = new TcpListener(IPAddress.Loopback, 0);
        port.Start();
        string url = $"http://127.0.0.1:{((IPEndPoint)port.LocalEndpoint).Port}/";
        port.Stop();
        using var receiver = new HttpListener();
        receiver.Prefixes.Add(url);
        receiver.Start();
        GM_ConfigMgr.Instance.Writable.NotificationUrls = new Dictionary<int, string>
        {
            [1] = url + "Internal/InvalidateAccountSession"
        };
        var ticket = sessions.IssueGameTicket(login.accessToken, 1);
        Assert.True(ticket.IsSuccess);
        var delivery = ReceiveInvalidation(receiver, login.accountIdOrOpenId);
        int result = cancel ? (await Cancel(login.accessToken)).status : (await Change(login.accessToken)).status;
        await delivery;
        Assert.Equal(1, result);
        Assert.Equal(AuthOperationStatus.SupersededSession,
            sessions.AuthenticateGameSession(new IdSession(), ticket.Ticket, 1).Status);
    });

    private static async Task ReceiveInvalidation(HttpListener receiver, long accountId)
    {
        var context = await receiver.GetContextAsync().WaitAsync(TimeSpan.FromSeconds(5));
        using var reply = context.Response;
        Assert.Equal("/Internal/InvalidateAccountSession", context.Request.Url.AbsolutePath);
        using var reader = new StreamReader(context.Request.InputStream);
        byte[] packet = Convert.FromBase64String(await reader.ReadToEndAsync());
        int header = ProtocolPacketLayout.HeaderLength;
        using var stream = new MemoryStream(packet, header, packet.Length - header);
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ReqInvalidateAccountSession), stream,
            out var decoded, out string error), error);
        var notification = Assert.IsType<ReqInvalidateAccountSession>(decoded);
        Assert.Equal(accountId, notification.accountId);
        string result = GameAuthModule.Instance.HandlerSessionInvalidation(notification);
        Assert.Equal("OK", result);
        await reply.OutputStream.WriteAsync(Encoding.ASCII.GetBytes(result));
    }

    [DatabaseFact, Trait("Category", "Database")]
    public Task RefreshAndPasswordChangeAreSerialized() => RaceRefreshWithMutation(cancel: false);

    [DatabaseFact, Trait("Category", "Database")]
    public Task RefreshAndCancellationAreSerialized() => RaceRefreshWithMutation(cancel: true);

    private static Task RaceRefreshWithMutation(bool cancel) => WithAuthDatabase(async db =>
    {
        var login = await RegisterAndLogin();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<ResUserLogin> TryRefresh()
        {
            await start.Task;
            return await Refresh(login);
        }
        async Task<int> TryMutate()
        {
            await start.Task;
            return cancel ? (await Cancel(login.accessToken)).status : (await Change(login.accessToken)).status;
        }
        var refresh = Task.Run(TryRefresh);
        var mutation = Task.Run(TryMutate);
        start.SetResult();
        await Task.WhenAll(refresh, mutation);
        var newer = await refresh;
        var status = await mutation;
        AssertSessionRevoked(login);
        if (newer.status == 1)
        {
            Assert.Equal(-108, status);
            Assert.Equal(1, (await Refresh(newer)).status);
            Assert.Equal(1, (await Login()).status);
        }
        else
        {
            Assert.Equal(1, status);
            if (cancel)
            {
                Assert.Contains(newer.status, new[] { -108, -135 });
                await AssertCancelled(login);
            }
            else
            {
                Assert.Equal(-108, newer.status);
                Assert.Equal(-105, (await Login()).status);
                Assert.Equal(1, (await Login(NewPassword)).status);
            }
        }
    });

    private static void AssertSessionRevoked(ResUserLogin login)
    {
        var sessions = GM_AuthSessionMgr.Instance;
        Assert.False(sessions.ValidateAccessToken(login.accessToken).IsSuccess);
        Assert.Equal(AuthOperationStatus.InvalidAccessToken, sessions.IssueGameTicket(login.accessToken, 1).Status);
    }

    private static async Task AssertCancelled(ResUserLogin login)
    {
        Assert.Equal(-135, (await Login()).status);
        Assert.Equal(-135, (await Refresh(login)).status);
        Assert.Equal(-104, Register().status);
    }

    private static async Task<ResUserLogin> RegisterAndLogin()
    {
        Assert.Equal(1, Register().status);
        var login = await Login();
        Assert.Equal(1, login.status);
        return login;
    }

    private static Task<ResChangePassword> Change(string accessToken, string oldPassword = Password, string newPassword = NewPassword) =>
        AuthModule.Instance.HandlerReqChangePasswordAsync(new ReqChangePassword
        {
            accessToken = accessToken, oldPassword = oldPassword, newPassword = newPassword
        });

    private static Task<ResCancelAccount> Cancel(string accessToken, string password = Password) =>
        AuthModule.Instance.HandlerReqCancelAccountAsync(new ReqCancelAccount { accessToken = accessToken, password = password });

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
