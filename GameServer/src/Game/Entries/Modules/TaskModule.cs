using Framework.Core.Idempotency;
using Framework.Core.Net;
using Framework.Core.RateLimiting;
using Game.Core.EntityMgr;
using Game.Core.GM_Task;
using Game.Datas.Messages;
using NLog;
using System;
using System.Linq;

namespace Game.Entries.Modules
{
    public sealed class TaskModule
    {
        public static TaskModule Instance { get; } = new();
        private readonly BusinessRequestRateLimiter updateProgressLimiter = new();
        private readonly BusinessRequestRateLimiter claimTaskLimiter = new();
        private readonly BusinessRequestRateLimiter claimActivityLimiter = new();
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();

        public void Init() => GM_TaskMgr.Instance.Init();

        public ResUpdateTaskProgress UpdateTaskProgress(IdSession session, ReqUpdateTaskProgress request, long playerId) =>
            Handle(session, playerId, () =>
            {
                if (request?.taskProgress == null || !OperationIdValidator.IsValid(request.operationId) ||
                    request.taskProgress.Count is < 1 or > 128 ||
                    request.taskProgress.Any(entry => entry.Key <= 0 || entry.Value <= 0))
                    throw new TaskRequestException("任务进度无效。");
                if (!updateProgressLimiter.TryAcquire(session, playerId))
                    return new ResUpdateTaskProgress { status = (int)Respones.RequestRateLimited, errorMessage = BusinessRequestRateLimiter.ErrorMessage };
                return GM_TaskMgr.Instance.UpdateTaskProgress(playerId, request);
            }, (status, error) => new ResUpdateTaskProgress { status = status, errorMessage = error });

        public ResGetTaskProgress GetTaskProgress(IdSession session, ReqGetTaskProgress request, long playerId) =>
            Handle(session, playerId, () =>
            {
                if (request == null || request.category is < 0 or > 5 || request.taskId < 0) throw new TaskRequestException("任务类别无效。");
                return new ResGetTaskProgress { status = (int)Respones.OK, tasks = GM_TaskMgr.Instance.GetTasks(playerId, request.category, request.taskId) };
            }, (status, error) => new ResGetTaskProgress { status = status, errorMessage = error });

        public ResGetActivityProgress GetActivityProgress(IdSession session, ReqGetActivityProgress request, long playerId) =>
            Handle(session, playerId, () =>
            {
                if (request == null || request.activityType < 0 || request.activityId < 0) throw new TaskRequestException("活动类型无效。");
                return new ResGetActivityProgress
                {
                    status = (int)Respones.OK, activities = GM_TaskMgr.Instance.GetActivities(playerId, request.activityType, request.activityId)
                };
            }, (status, error) => new ResGetActivityProgress { status = status, errorMessage = error });

        public ResClaimTaskReward ClaimTaskReward(IdSession session, ReqClaimTaskReward request, long playerId) =>
            Handle(session, playerId, () =>
            {
                if (request == null || request.category is < 1 or > 5 || request.periodId < 0 || request.cycleStartAt < 0 ||
                    request.taskId <= 0 || !OperationIdValidator.IsValid(request.operationId))
                    throw new TaskRequestException("任务领取参数无效。");
                if (!claimTaskLimiter.TryAcquire(session, playerId))
                    return new ResClaimTaskReward { status = (int)Respones.RequestRateLimited, errorMessage = BusinessRequestRateLimiter.ErrorMessage };
                var claim = GM_TaskMgr.Instance.ClaimTask(playerId, request);
                return new ResClaimTaskReward { status = (int)Respones.OK, rewards = claim.Rewards, inventoryChanges = claim.Changes };
            }, (status, error) => new ResClaimTaskReward { status = status, errorMessage = error });

        public ResClaimActivityReward ClaimActivityReward(IdSession session, ReqClaimActivityReward request, long playerId) =>
            Handle(session, playerId, () =>
            {
                if (request == null || request.activityType <= 0 || request.periodId <= 0 || request.cycleStartAt < 0 ||
                    request.rewardId <= 0 || !OperationIdValidator.IsValid(request.operationId))
                    throw new TaskRequestException("活动领取参数无效。");
                if (!claimActivityLimiter.TryAcquire(session, playerId))
                    return new ResClaimActivityReward { status = (int)Respones.RequestRateLimited, errorMessage = BusinessRequestRateLimiter.ErrorMessage };
                var claim = GM_TaskMgr.Instance.ClaimActivity(playerId, request);
                return new ResClaimActivityReward { status = (int)Respones.OK, rewards = claim.Rewards, inventoryChanges = claim.Changes };
            }, (status, error) => new ResClaimActivityReward { status = status, errorMessage = error });

        private static T Handle<T>(IdSession session, long playerId, Func<T> action, Func<int, string, T> fail)
        {
            if (playerId <= 0 || session == null || session.playerId != playerId ||
                !ReferenceEquals(GM_EntityMgr.Instance.Get(playerId)?.uPlayer.s, session))
                return fail((int)Respones.AccountIsNotLogin, "请先登录游戏服。");
            try { return action(); }
            catch (TaskRequestException error) { return fail((int)Respones.InvalidParams, error.Message); }
            catch (IdempotentOperationConflictException error)
            {
                return fail((int)Respones.EconomicOperationConflict, error.Message);
            }
            catch (Exception error)
            {
                Log.Error(error, $"Task operation failed for player {playerId}.");
                return fail((int)Respones.SystemErr, "任务操作失败，请重试。");
            }
        }
    }
}
