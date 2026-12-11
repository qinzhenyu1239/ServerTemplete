using Framework.Core.Idempotency;
using Framework.Core.Net;
using Framework.Core.RateLimiting;
using Game.Core.EntityMgr;
using Game.Core.GM_GuideProgress;
using Game.Datas.Messages;
using System;

namespace Game.Entries.Modules
{
    public sealed class GuideProgressModule
    {
        public static GuideProgressModule Instance { get; } = new GuideProgressModule();
        private readonly BusinessRequestRateLimiter saveLimiter = new();

        public ResSaveGuideProgress Save(IdSession session, ReqSaveGuideProgress request, long playerId)
        {
            var response = new ResSaveGuideProgress { operationId = request?.operationId };
            if (session == null || playerId <= 0 || session.playerId != playerId ||
                !ReferenceEquals(GM_EntityMgr.Instance.Get(playerId)?.uPlayer.s, session))
            {
                response.status = (int)Respones.AccountIsNotLogin;
                response.errorMessage = "游戏会话尚未认证。";
            }
            else if (request == null || !OperationIdValidator.IsValid(request.operationId) ||
                     !GM_GuideProgressMgr.IsValidStep(request.lastCompletedStep))
            {
                response.status = (int)Respones.InvalidParams;
                response.errorMessage = "新手引导进度参数无效。";
            }
            else if (!saveLimiter.TryAcquire(session, playerId))
            {
                response.status = (int)Respones.RequestRateLimited;
                response.errorMessage = BusinessRequestRateLimiter.ErrorMessage;
            }
            else
            {
                try
                {
                    response.lastCompletedStep = GM_GuideProgressMgr.Instance.Save(playerId, request.lastCompletedStep);
                    response.status = (int)Respones.OK;
                }
                catch (Exception error)
                {
                    NLog.LogManager.GetCurrentClassLogger().Error(error, $"Failed to save guide progress for player {playerId}.");
                    response.status = (int)Respones.SystemErr;
                    response.errorMessage = "新手引导进度尚未确认。";
                }
            }
            return response;
        }
    }
}
