using Framework.Core.Net;
using Framework.Core.Serializer;
using Game;
using Game.Core.EntityMgr;
using Game.Core.GM_ElementalReaction;
using Game.Core.GM_Reconnect;
using Game.Datas.Messages;
using Game.Entries.Controllers;
using Game.Entries.Modules;
using GameServerTests.Gacha;

namespace GameServerTests;

public sealed class ElementalReactionTests
{
    [Fact]
    public void QueryRequiresCurrentSessionAndUsesCommittedPlayerState()
    {
        const long id = 938875;
        var session = new IdSession { playerId = id, accountId = 778 };
        GM_EntityMgr.Instance.Init();
        var entity = GachaMySqlTestEnvironment.AddOnlinePlayer(id, new Dictionary<int, long>());
        entity.uPlayer.s = session;
        var manager = GM_ElementalReactionMgr.Instance;
        var controller = new ElementalReactionController();
        ResGetElementalReaction Query(IdSession from, ReqGetElementalReaction request) =>
            Assert.IsType<ResGetElementalReaction>(controller.DoGetElementalReaction(from, request, id));
        try
        {
            Assert.Equal((int)Respones.AccountIsNotLogin, Query(null, new()).status);
            Assert.Equal((int)Respones.AccountIsNotLogin, Query(new IdSession { playerId = id }, new()).status);
            Assert.Equal((int)Respones.InvalidParams, Query(session, null).status);
            manager.ApplyCommitted(id, ReactionUnlocks.Unchanged);
            Assert.Null(entity.uElementalReactionIds);
            entity.uElementalReactionIds = [1, 8];
            var initial = manager.Get(id);
            var response = RoundTrip(Query(session, RoundTrip(new ReqGetElementalReaction())));
            Assert.Equal((int)Respones.OK, response.status);
            Assert.Equal(new[] { 1, 8 }, response.unlockedReactionIds);
            Assert.Equal(219, (int)Cmd.eGetElementalReactionReq);
            Assert.Equal(220, (int)Cmd.eGetElementalReactionRes);
            var probe = new ReqReconnectSync { serverEpoch = GM_ReconnectMgr.ServerEpoch,
                versions = [new() { command = 220, version = ReconnectModule.Version(220, response) }] };
            Assert.Equal(220, Assert.Single(ReconnectModule.Instance.Sync(session, probe, id).matched));
            manager.ApplyCommitted(id, new ReactionUnlocks([5], [1, 5, 8]));
            Assert.Equal(new[] { 1, 8 }, initial.UnlockedReactionIds);
            Assert.Empty(ReconnectModule.Instance.Sync(session, probe, id).matched);
            Assert.Equal(new[] { 1, 5, 8 }, Query(session, new()).unlockedReactionIds);
            manager.Invalidate(id);
            Assert.Null(entity.uElementalReactionIds);
        }
        finally { GM_EntityMgr.Instance.RemovePlayer(id); }
    }

    private static T RoundTrip<T>(T source) where T : Message
    {
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(source, stream, out var error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(T), stream, out var decoded, out error), error);
        return Assert.IsType<T>(decoded);
    }
}
