using Framework.Core.Net;
using Game.Core.EntityMgr;
using Game.Core.GM_Auth;
using Game.Core.GM_AFK;
using Game.Core.GM_SignIn;
using Game.Core.GM_GuideProgress;
using Game.Datas.DBEntities;
using Game.Datas.Messages;
using System;
using System.Configuration;

namespace Game.Entries.Modules
{
    /// <summary>
    /// Validates the game-authentication request and assembles its protocol response.
    /// Token and ticket state is owned by GM_AuthSessionMgr.
    /// </summary>
    public sealed class GameAuthModule
    {
        public static GameAuthModule Instance { get; } = new GameAuthModule();

        public ResGameAuthenticate HandlerReqGameAuthenticate(
            IdSession session,
            ReqGameAuthenticate request)
        {
            int configuredServerId = int.TryParse(ConfigurationManager.AppSettings["ServerId"], out int value)
                ? value
                : 1;
            var response = new ResGameAuthenticate();
            if (request == null || request.serverId != configuredServerId ||
                string.IsNullOrWhiteSpace(request.gameTicket))
            {
                response.status = (int)Respones.InvalidParams;
                response.errorMessage = "Invalid game authentication request.";
                SessionMgr.Instance.CloseAfterNextResponse(session);
                return response;
            }

            if (Game.Core.GM_ServerAdmin.GM_ServerAdminMgr.Instance.Maintenance)
            {
                response.status = (int)Respones.AccountIsNotLogin;
                response.errorMessage = "服务器维护中";
                SessionMgr.Instance.CloseAfterNextResponse(session);
                return response;
            }

            GameAuthenticationResult result = GM_AuthSessionMgr.Instance.AuthenticateGameSession(
                session,
                request.gameTicket,
                request.serverId);
            if (result.Status == AuthOperationStatus.AdmissionLimited)
            {
                response.status = (int)Respones.RequestRateLimited;
                response.errorMessage = "服务器繁忙或人数已满，请稍后重新获取登录票据再试。";
                SessionMgr.Instance.CloseAfterNextResponse(session);
                return response;
            }
            if (result.Status == AuthOperationStatus.InvalidGameTicket)
            {
                response.status = (int)Respones.AccountIsNotLogin;
                response.errorMessage = "The game ticket is invalid, expired, or already used.";
                SessionMgr.Instance.CloseAfterNextResponse(session);
                return response;
            }

            if (result.Status == AuthOperationStatus.SupersededSession)
            {
                response.status = (int)Respones.AccountIsNotLogin;
                response.errorMessage = "The game ticket belongs to a superseded login session.";
                SessionMgr.Instance.CloseAfterNextResponse(session);
                return response;
            }
            if (result.Status != AuthOperationStatus.Success)
            {
                response.status = (int)Respones.AccountIsNotLogin;
                response.errorMessage = "Game authentication failed.";
                SessionMgr.Instance.CloseAfterNextResponse(session);
                return response;
            }

            var creationCommand = new PlayerCreationCommand
            {
                Job = 1,
                Name = $"Player_{result.AccountId}",
                Sex = 0
            };
            var binding = GM_AccountEntityMgr.Instance.PreparePlayer(
                result.AccountId,
                creationCommand);
            Player player = binding.Player;
            if (player == null)
            {
                response.status = (int)Respones.SystemErr;
                response.errorMessage = "Failed to load or create the default player.";
                SessionMgr.Instance.CloseAfterNextResponse(session);
                return response;
            }
            if (player.status != 0)
            {
                response.status = (int)Respones.PlayerIsFreeze;
                response.errorMessage = "The player is frozen.";
                SessionMgr.Instance.CloseAfterNextResponse(session);
                return response;
            }
            if (!GM_EntityMgr.Instance.BindPlayerSession(
                    session,
                    result.AccountId,
                    player.id,
                    0, binding.Created))
            {
                response.status = (int)Respones.SystemErr;
                response.errorMessage = "Failed to bind the default player session.";
                SessionMgr.Instance.CloseAfterNextResponse(session);
                return response;
            }

            AutoSignInResult signIn = GM_SignInMgr.Instance.AutoSignIn(player.id, binding.Created != null);
            if (signIn.Status != SignInStatus.Success && signIn.Status != SignInStatus.LevelLocked)
            {
                response.status = (int)Respones.SystemErr;
                response.errorMessage = "Automatic sign-in failed.";
                SessionMgr.Instance.CloseAfterNextResponse(session);
                return response;
            }

            response.status = (int)Respones.OK;
            response.accountId = result.AccountId;
            response.lastCompletedGuideStep = GM_GuideProgressMgr.Instance.Read(player.id);
            response.autoSignedNow = signIn.Created;
            response.afkStartedNow = GM_AFKMgr.Instance.StartOnLogin(player.id);
            ReturnModule.Instance.OnLogin(player.id, response);
            response.signInBusinessDate = signIn.Status == SignInStatus.Success
                ? signIn.BusinessDate.ToString("yyyy-MM-dd") : "";
            // Credit today's login before the client requests its initial task snapshot.
            Game.Core.GM_OnlineTime.GM_OnlineTimeMgr.Instance.BeginSession(session);
            return response;
        }

        public string HandlerSessionInvalidation(ReqInvalidateAccountSession request)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (request == null || request.accountId <= 0 || request.sessionVersion <= 0 ||
                string.IsNullOrWhiteSpace(request.sessionId) || string.IsNullOrWhiteSpace(request.nonce) ||
                string.IsNullOrWhiteSpace(request.signature) || request.signature.Length != 44 ||
                request.timestamp < now - 30 || request.timestamp > now + 30)
            {
                return "INVALID";
            }

            var signature = new byte[32];
            if (!Convert.TryFromBase64String(request.signature, signature, out int bytesWritten) ||
                bytesWritten != signature.Length)
            {
                return "INVALID";
            }

            var command = new SessionInvalidationCommand
            {
                AccountId = request.accountId,
                SessionVersion = request.sessionVersion,
                SessionId = request.sessionId,
                Timestamp = request.timestamp,
                Nonce = request.nonce,
                Signature = signature
            };
            return GM_AuthSessionMgr.Instance.ApplySessionInvalidation(command) ? "OK" : "INVALID";
        }
    }
}
