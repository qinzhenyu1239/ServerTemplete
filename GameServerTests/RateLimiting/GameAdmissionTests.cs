using Framework.Core.Net;
using Game.Core.GM_Auth;

namespace GameServerTests.RateLimiting;

public sealed class GameAdmissionTests
{
    [Fact]
    public void ReplacementDoesNotConsumeAnotherSlotOrFreeCurrentConnection()
    {
        var sessions = new SessionMgr();
        var gate = new GameAdmission(1, 0, 0, 10);
        var old = new IdSession();
        var current = new IdSession();
        sessions.BindAuthenticatedAccount(old, 1, "old");
        Assert.False(gate.TryEnter(sessions, 2, 0));
        Assert.True(gate.TryEnter(sessions, 1, 0));
        sessions.BindAuthenticatedAccount(current, 1, "new");
        sessions.UnbindAuthenticatedAccount(old);
        Assert.False(gate.TryEnter(sessions, 2, 0));
        sessions.UnbindAuthenticatedAccount(current);
        Assert.True(gate.TryEnter(sessions, 2, 0));
    }

    [Fact]
    public void LargeQueueDoesNotConsumeBurstAndDisabledGatesAllowAdmission()
    {
        var sessions = new SessionMgr();
        var gate = new GameAdmission(0, 1, 1, 10);
        Assert.False(gate.TryEnter(sessions, 1, 10));
        Assert.True(gate.TryEnter(sessions, 1, 9));
        Assert.False(gate.TryEnter(sessions, 2, 0));
        Assert.True(new GameAdmission(0, 0, 0, 0).TryEnter(sessions, 2, int.MaxValue));
    }

    [Fact]
    public void ConcurrentBindingRespectsAccountLimit()
    {
        var sessions = new SessionMgr();
        var gate = new GameAdmission(8, 0, 0, 0);
        int accepted = 0;
        Parallel.For(1, 101, id =>
        {
            lock (sessions.BindingSync)
            {
                if (!gate.TryEnter(sessions, id, 0)) return;
                sessions.BindAuthenticatedAccount(new IdSession(), id, "test");
                accepted++;
            }
        });
        Assert.Equal(8, accepted);
    }
}
