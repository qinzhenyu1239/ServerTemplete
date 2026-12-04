using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers
{
    [Controller]
    public sealed class TaskController
    {
        [RequestMapping]
        public object DoUpdateBattleTaskProgress(IdSession session, ReqUpdateBattleTaskProgress request, long playerId) =>
            TaskModule.Instance.UpdateBattleTaskProgress(session, request, playerId);

        [RequestMapping]
        public object DoGetTaskProgress(IdSession session, ReqGetTaskProgress request, long playerId) =>
            TaskModule.Instance.GetTaskProgress(session, request, playerId);

        [RequestMapping]
        public object DoClaimTaskReward(IdSession session, ReqClaimTaskReward request, long playerId) =>
            TaskModule.Instance.ClaimTaskReward(session, request, playerId);

        [RequestMapping]
        public object DoGetActivityProgress(IdSession session, ReqGetActivityProgress request, long playerId) =>
            TaskModule.Instance.GetActivityProgress(session, request, playerId);

        [RequestMapping]
        public object DoClaimActivityReward(IdSession session, ReqClaimActivityReward request, long playerId) =>
            TaskModule.Instance.ClaimActivityReward(session, request, playerId);
    }
}
