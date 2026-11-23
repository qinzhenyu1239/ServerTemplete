using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace Game.Entries.Controllers
{
    [Controller]
    public sealed class ChapterController
    {
        [RequestMapping]
        public object DoGetChapterProgress(
            IdSession session, ReqGetChapterProgress request, long playerId) =>
            ChapterModule.Instance.HandlerGetProgress(session, request, playerId);

        [RequestMapping]
        public object DoStartStageBattle(
            IdSession session, ReqStartStageBattle request, long playerId) =>
            ChapterModule.Instance.HandlerStart(session, request, playerId);

        [RequestMapping]
        public object DoSettleStageBattle(
            IdSession session, ReqSettleStageBattle request, long playerId) =>
            ChapterModule.Instance.HandlerSettle(session, request, playerId);

        [RequestMapping]
        public object DoSweepChapter(
            IdSession session, ReqSweepChapter request, long playerId) =>
            ChapterModule.Instance.HandlerSweep(session, request, playerId);
    }
}
