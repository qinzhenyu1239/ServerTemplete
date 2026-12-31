using Game.Core.GM_Config;
using Framework.Core.Utils;
using Game.Core.EntityMgr;
using Game.Core.GM_Auth;
using Game.Datas.DBEntities;
using Game.Datas.Excels;
using Game.Datas.Messages;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Threading.Tasks;

namespace Game.Entries.Modules
{
    /// <summary>
    /// Handles account-stage authentication operations. Access tokens, game tickets,
    /// and authenticated game connections remain the responsibility of GM_AuthSessionMgr.
    /// </summary>
    public sealed class AuthModule
    {
        public static AuthModule Instance { get; } = new AuthModule();

        private IReadOnlyDictionary<int, string> gameSessionNotificationUrls => GM_ConfigMgr.Instance.Current.NotificationUrls;

        public void Init()
        {
            var urls = new Dictionary<int, string>();
            foreach (HttpServerZone zone in GM_ConfigMgr.Instance.GetAll<HttpServerZone>())
            {
                if (zone.ID <= 0 || string.IsNullOrWhiteSpace(zone.HttpWebsite) ||
                    !Uri.TryCreate(zone.HttpWebsite, UriKind.Absolute, out Uri website) ||
                    (website.Scheme != Uri.UriSchemeHttp && website.Scheme != Uri.UriSchemeHttps))
                {
                    throw new ConfigurationErrorsException(
                        $"HttpServerZone[{zone.ID}] must define an absolute HTTP/HTTPS HttpWebsite.");
                }

                string baseUrl = zone.HttpWebsite.EndsWith("/", StringComparison.Ordinal)
                    ? zone.HttpWebsite
                    : zone.HttpWebsite + "/";
                if (!urls.TryAdd(zone.ID,
                        new Uri(new Uri(baseUrl, UriKind.Absolute), "Internal/InvalidateAccountSession").ToString()))
                {
                    throw new ConfigurationErrorsException($"Duplicate HttpServerZone ID[{zone.ID}].");
                }
            }

            if (urls.Count == 0)
            {
                throw new ConfigurationErrorsException(
                    "HttpServerZone must contain at least one game server for session invalidation.");
            }

            GM_AuthSessionMgr.Instance.Init(urls);
            GM_AuthSessionMgr.Instance.RecoverAccountCancellations();
        }

        private static void CopyAccountInfo(Account account, AccountInfo accountInfo)
        {
            accountInfo.uface = account.uface;
            accountInfo.unick = account.unick;
            accountInfo.isGuest = checked((int)account.is_guest);
            accountInfo.uvip = account.uvip;
        }

        public ResGuestLogin HandlerReqGuestLogin(ReqGuestLogin request)
        {
            var response = new ResGuestLogin();
            if (request == null || string.IsNullOrWhiteSpace(request.guestKey) ||
                request.channal <= (int)Channal.InvalidChannal)
            {
                response.status = (int)Respones.InvalidParams;
                return response;
            }

            Account account = GM_AccountEntityMgr.Instance.GetOrCreateGuest(request.guestKey, request.channal);
            if (account == null)
            {
                response.status = (int)Respones.SystemErr;
                return response;
            }
            if (account.is_guest != 1)
            {
                response.status = (int)Respones.UserIsNotGuest;
                return response;
            }
            if (account.status != 0)
            {
                response.status = (int)Respones.UserIsFreeze;
                return response;
            }

            response.status = (int)Respones.OK;
            long accountId = checked((long)account.uid);
            response.accountIdOrOpenId = accountId;
            response.uinfo = new AccountInfo();
            CopyAccountInfo(account, response.uinfo);
            response.accessToken = GM_AuthSessionMgr.Instance.CreateLoginSession(accountId);
            return response;
        }

        public async Task<ResUserLogin> HandlerReqUserLoginAsync(ReqUserLogin request)
        {
            static ResUserLogin Reject(Respones status) => new() { status = (int)status };
            if (request == null) return Reject(Respones.InvalidParams);
            bool automatic = request.accountId != 0 || !string.IsNullOrEmpty(request.refreshToken);
            if (automatic)
            {
                if (request.accountId <= 0 || string.IsNullOrWhiteSpace(request.refreshToken) ||
                    request.refreshToken.Length > 512 || !string.IsNullOrEmpty(request.uname) ||
                    !string.IsNullOrEmpty(request.upwd)) return Reject(Respones.InvalidParams);
            }
            else if (string.IsNullOrWhiteSpace(request.uname) || request.uname.Trim().Length > 32 ||
                     string.IsNullOrWhiteSpace(request.upwd)) return Reject(Respones.InvalidParams);

            try
            {
                var accounts = GM_AccountEntityMgr.Instance;
                Account account = automatic ? accounts.GetAccountById(request.accountId) :
                    await accounts.GetAccountByUsernameAsync(request.uname.Trim());
                if (account == null || account.is_guest != 0)
                    return Reject(automatic ? Respones.AccountIsNotLogin : Respones.AccountIsNotExist);
                if (account.status == GM_AccountEntityMgr.CancelledStatus || account.cancelled_at.HasValue)
                    return Reject(Respones.AccountCancelled);
                if (account.status != 0) return Reject(Respones.UserIsFreeze);

                var credentials = GM_AuthSessionMgr.Instance.CreateUserSession(account,
                    automatic ? request.refreshToken : null, request.upwd);
                if (credentials == null)
                {
                    if (account.status == GM_AccountEntityMgr.CancelledStatus || account.cancelled_at.HasValue)
                        return Reject(Respones.AccountCancelled);
                    return Reject(automatic ? Respones.AccountIsNotLogin : Respones.UnameOrUpwdError);
                }
                var response = new ResUserLogin
                {
                    status = (int)Respones.OK,
                    accountIdOrOpenId = checked((long)account.uid),
                    uinfo = new AccountInfo(),
                    accessToken = credentials.AccessToken,
                    accessTokenExpiresAtUnixSeconds = credentials.AccessExpiresAt,
                    refreshToken = credentials.RefreshToken,
                    refreshTokenExpiresAtUnixSeconds = credentials.RefreshExpiresAt
                };
                CopyAccountInfo(account, response.uinfo);
                return response;
            }
            catch (Exception error)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(error, "Account login failed.");
                return Reject(Respones.SystemErr);
            }
        }

        public async Task<ResChangePassword> HandlerReqChangePasswordAsync(ReqChangePassword request)
        {
            if (!ValidAccountRequest(request?.accessToken, request?.oldPassword) ||
                string.IsNullOrWhiteSpace(request.newPassword))
                return new ResChangePassword { status = (int)Respones.InvalidParams };
            var result = await GM_AuthSessionMgr.Instance.ChangeAccountAsync(request.accessToken,
                AccountChange.ChangePassword, request.oldPassword, request.newPassword);
            return new ResChangePassword { status = (int)AccountResult(result) };
        }

        public async Task<ResCancelAccount> HandlerReqCancelAccountAsync(ReqCancelAccount request)
        {
            if (!ValidAccountRequest(request?.accessToken, request?.password))
                return new ResCancelAccount { status = (int)Respones.InvalidParams };
            var result = await GM_AuthSessionMgr.Instance.ChangeAccountAsync(request.accessToken,
                AccountChange.Cancel, request.password, null);
            return new ResCancelAccount { status = (int)AccountResult(result) };
        }

        private static bool ValidAccountRequest(string accessToken, string password) =>
            !string.IsNullOrWhiteSpace(accessToken) && accessToken.Length <= 512 && !string.IsNullOrWhiteSpace(password);

        private static Respones AccountResult(AccountChangeStatus result) => result switch
        {
            AccountChangeStatus.Success => Respones.OK,
            AccountChangeStatus.InvalidSession => Respones.AccountIsNotLogin,
            AccountChangeStatus.WrongPassword => Respones.UnameOrUpwdError,
            AccountChangeStatus.SamePassword => Respones.NewPasswordSameAsOld,
            AccountChangeStatus.Cancelled => Respones.AccountCancelled,
            AccountChangeStatus.Frozen => Respones.UserIsFreeze,
            _ => Respones.SystemErr
        };

        public async Task<ResUserLogout> HandlerReqUserLogoutAsync(ReqUserLogout request)
        {
            if (request == null || request.accessToken?.Length > 512 || request.refreshToken?.Length > 512 ||
                (string.IsNullOrEmpty(request.refreshToken)
                    ? string.IsNullOrWhiteSpace(request.accessToken)
                    : request.accountId <= 0 || string.IsNullOrWhiteSpace(request.refreshToken)))
                return new ResUserLogout { status = (int)Respones.InvalidParams };
            AuthOperationStatus result = await GM_AuthSessionMgr.Instance.LogoutAsync(
                request.accessToken, request.accountId, request.refreshToken);
            return new ResUserLogout
            {
                status = result == AuthOperationStatus.Success ? (int)Respones.OK :
                    result == AuthOperationStatus.InvalidAccessToken ? (int)Respones.AccountIsNotLogin : (int)Respones.SystemErr,
                errorMessage = result == AuthOperationStatus.NotificationPending
                    ? "Login credentials revoked; game server cleanup is pending and will be retried." : null
            };
        }

        public ResRegisterUser HandlerReqRegisterUser(ReqRegisterUser request)
        {
            var response = new ResRegisterUser();
            if (request == null || string.IsNullOrWhiteSpace(request.uname) || request.uname.Trim().Length > 32 ||
                string.IsNullOrWhiteSpace(request.upwd) ||
                request.channal <= (int)Channal.InvalidChannal)
            {
                response.status = (int)Respones.InvalidParams;
                return response;
            }

            var command = new AccountRegistrationCommand
            {
                Username = request.uname.Trim(),
                Password = request.upwd,
                Channel = request.channal
            };
            response.status = (int)(GM_AccountEntityMgr.Instance.RegisterAccount(command) switch
            {
                RegistrationStatus.Success => Respones.OK,
                RegistrationStatus.AlreadyExists => Respones.UnameIsExist,
                _ => Respones.SystemErr
            });
            return response;
        }

        public ResGuestUpgrade HandlerReqGuestUpgrade(ReqGuestUpgrade request)
        {
            var response = new ResGuestUpgrade();
            if (request == null || string.IsNullOrWhiteSpace(request.uname) ||
                string.IsNullOrWhiteSpace(request.upwd) || string.IsNullOrWhiteSpace(request.unick))
            {
                response.status = (int)Respones.InvalidParams;
                return response;
            }
            AccessTokenValidationResult validation =
                GM_AuthSessionMgr.Instance.ValidateAccessToken(request.accessToken);
            if (!validation.IsSuccess)
            {
                response.status = (int)Respones.AccountIsNotLogin;
                return response;
            }
            if (GM_AccountEntityMgr.Instance.GetAccountByUsername(request.uname) != null)
            {
                response.status = (int)Respones.UnameIsExist;
                return response;
            }

            Account account = GM_AccountEntityMgr.Instance.GetAccountById(validation.AccountId);
            if (account == null)
            {
                response.status = (int)Respones.AccountIsNotExist;
                return response;
            }
            if (account.is_guest == 0)
            {
                response.status = (int)Respones.UserIsNotGuest;
                return response;
            }

            account = GM_AccountEntityMgr.Instance.UpgradeGuestAccount(new GuestAccountUpgradeCommand
            {
                AccountId = validation.AccountId,
                Username = request.uname,
                Password = request.upwd,
                Nickname = request.unick
            });
            if (account == null)
            {
                response.status = (int)Respones.SystemErr;
                return response;
            }

            response.status = (int)Respones.OK;
            response.uinfo = new AccountInfo();
            CopyAccountInfo(account, response.uinfo);
            return response;
        }

        public ResIssueGameTicket HandlerReqIssueGameTicket(ReqIssueGameTicket request)
        {
            if (request == null || request.serverId <= 0 || gameSessionNotificationUrls == null ||
                !gameSessionNotificationUrls.ContainsKey(request.serverId))
            {
                return new ResIssueGameTicket { status = (int)Respones.InvalidParams };
            }
            IssueGameTicketResult result =
                GM_AuthSessionMgr.Instance.IssueGameTicket(request.accessToken, request.serverId);
            if (!result.IsSuccess)
            {
                return new ResIssueGameTicket { status = (int)(result.Status == AuthOperationStatus.Failed
                    ? Respones.SystemErr : Respones.AccountIsNotLogin) };
            }

            return new ResIssueGameTicket
            {
                status = (int)Respones.OK,
                gameTicket = result.Ticket,
                expiresAtUnixSeconds = result.ExpiresAtUnixSeconds
            };
        }
    }
}
