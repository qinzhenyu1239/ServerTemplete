using Game.Core.EntityMgr;
using Game.Core.GM_Task;
using Game.Datas.GMEntities;
using Game.Datas.Messages;
using GameServerTests.Gacha;

namespace GameServerTests.Tasks;

public sealed class TaskProgressCacheTests
{
    [Fact]
    public void PublishOnlyChangesMatchingPeriodsAndKeepsClaimState()
    {
        const long id = -992193;
        GM_EntityMgr.Instance.Init();
        var entity = GachaMySqlTestEnvironment.AddOnlinePlayer(id, new Dictionary<int, long>());
        try
        {
            var state = entity.uTask = new TaskComponent
            {
                Periods = [(1, 7L, 0L)], Progress = new(), TaskClaims = [(1, 7L, 0L, 3)],
                ActivityClaims = new()
            };
            new GM_TaskMgr.PendingProgress(id, []).Publish();
            Assert.Same(state, entity.uTask);
            var row = new TaskProgressState { category = 1, periodId = 7, taskId = 8, progress = 12 };
            var pending = new GM_TaskMgr.PendingProgress(id, [row]);
            Assert.Empty(state.Progress);
            pending.Publish();
            Assert.Same(state, entity.uTask);
            Assert.Equal(12, state.Progress[(1, 7L, 0L, 8)]);
            Assert.Contains((1, 7L, 0L, 3), state.TaskClaims);
            row.periodId = 8;
            new GM_TaskMgr.PendingProgress(id, [row]).Publish();
            Assert.Null(entity.uTask);
        }
        finally { GM_EntityMgr.Instance.RemovePlayer(id); }
    }
}
