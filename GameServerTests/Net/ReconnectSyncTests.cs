using Framework.Core.Serializer;
using Framework.Core.Net;
using Game.Core.EntityMgr;
using Game.Core.GM_BaseProgress;
using System.Collections.Concurrent;
using System.Reflection;
using Game.Core.GM_Gem;
using Game.Core.GM_Item;
using Game.Core.GM_Reconnect;
using Game.Datas.GMEntities;
using Game.Datas.Messages;
using Game.Entries.Modules;

namespace GameServerTests.Net;

public sealed class ReconnectSyncTests
{
    private static T RoundTrip<T>(T message) where T : Message
    {
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(message, stream, out var error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(T), stream, out var result, out error), error);
        return Assert.IsType<T>(result);
    }

    [Fact]
    public void ProtocolIsBoundedAndRequiresCurrentPlayer()
    {
        var request = new ReqReconnectSync { serverEpoch = GM_ReconnectMgr.ServerEpoch, taskStamp = -45,
            versions = [new() { command = 169, version = -100 }, new() { command = 90, version = 5 }] };
        var decoded = RoundTrip(request);
        Assert.True(ReconnectModule.Valid(decoded));
        Assert.Equal(-100, decoded.versions[0].version);
        Assert.Equal(-45, decoded.taskStamp);
        Assert.Equal(GM_ReconnectMgr.ServerEpoch, decoded.serverEpoch);
        Assert.Empty(ReconnectModule.Instance.Sync(null, request, 1).matched);
        Assert.False(ReconnectModule.Valid(new()));
        decoded.versions.Add(decoded.versions[0]);
        Assert.False(ReconnectModule.Valid(decoded));
        decoded.versions = Enumerable.Range(1, 15).Select(i => new ReconnectVersion { command = i, version = i }).ToList();
        Assert.False(ReconnectModule.Valid(decoded));
        var reply = RoundTrip(new ResReconnectSync { status = 1, serverTime = 100, matched = [90, 169, 173] });
        Assert.Equal(new[] { 90, 169, 173 }, reply.matched);
    }

    [Fact]
    public void ClocksDoNotInvalidateUnchangedSnapshotsButBusinessStateDoes()
    {
        var shop = new ResGetShopList { status = 1, serverTimeUnix = 127, shops = [new() { shopType = 2 }] };
        long shopVersion = ReconnectModule.Version(139, shop);
        Assert.NotEqual(0, shopVersion);
        shop.serverTimeUnix = 1800000000;
        Assert.Equal(shopVersion, ReconnectModule.Version(139, shop));
        shop.shops[0].currencyQuantity++;
        Assert.NotEqual(shopVersion, ReconnectModule.Version(139, shop));
        var mail = new ResMailSummary { status = 1, serverTime = 23, unreadCount = 1 };
        long mailVersion = ReconnectModule.Version(111, mail);
        mail.serverTime = 400;
        Assert.Equal(mailVersion, ReconnectModule.Version(111, mail));
        mail.unreadCount = 0;
        Assert.NotEqual(mailVersion, ReconnectModule.Version(111, mail));
        var rank = new ResPullingRank { status = 1, seasonId = 1, seasonRemainingSeconds = 600 };
        long rankVersion = ReconnectModule.Version(26, rank);
        rank.seasonRemainingSeconds--;
        Assert.Equal(rankVersion, ReconnectModule.Version(26, rank));
        rank.seasonId++;
        Assert.NotEqual(rankVersion, ReconnectModule.Version(26, rank));
        var tasks = new ResGetTaskProgress { status = 1, scopes = [new() { openDay = 1 }] };
        long version = ReconnectModule.Version(169, tasks);
        tasks.scopes[0].openDay++;
        Assert.NotEqual(version, ReconnectModule.Version(169, tasks));
        tasks.status = -1;
        Assert.Equal(0, ReconnectModule.Version(169, tasks));
    }

    [Fact]
    public void ReconnectUsesTheBoundPlayerAndRejectsOldProcessAndOldSession()
    {
        GM_BaseProgressMgr.Instance.Init();
        GM_EntityMgr.Instance.Init();
        const long id = 939716;
        var session = new IdSession { accountId = 97531, playerId = id };
        var entity = new GM_PlayerEntity();
        entity.uPlayer.s = session;
        entity.uPlayer.playerInfo = new Game.Datas.DBEntities.Player
        {
            id = id, accountId = session.accountId, name = "profile", avatarId = 4, baseLevel = 12,
            mainStage = 23, resonanceLevel = 34, createTime = 1792000000
        };
        var players = (ConcurrentDictionary<long, GM_PlayerEntity>)typeof(GM_EntityMgr)
            .GetField("players", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(GM_EntityMgr.Instance);
        players[id] = entity;
        try
        {
            var snapshot = PlayerModule.Instance.HandlerGetPlayerBasicInfo(session, new(), id);
            var request = new ReqReconnectSync { serverEpoch = GM_ReconnectMgr.ServerEpoch,
                versions = [new() { command = 92, version = ReconnectModule.Version(92, snapshot) }] };
            // Older clients may still include a tower leaderboard alongside their profile.
            request.versions.Add(new() { command = (int)Game.Cmd.ePullingRankRes, version = 123 });
            var controller = new Game.Entries.Controllers.ReconnectController();
            ResReconnectSync Query() => Assert.IsType<ResReconnectSync>(controller.Sync(session, request, id));
            Assert.Equal(92, Assert.Single(Query().matched));
            Assert.False(entity.uTower.isLoaded);
            request.serverEpoch++;
            Assert.Empty(Query().matched);
            request.serverEpoch--;
            entity.uPlayer.playerInfo.name = "changed";
            Assert.Empty(Query().matched);
            entity.uPlayer.s = new IdSession { accountId = session.accountId, playerId = id };
            Assert.NotEqual(1, Query().status);
        }
        finally { GM_EntityMgr.Instance.RemovePlayer(id); }
    }

    [Fact]
    public void ProbingDoesNotConsumeTheDeltaBaseline()
    {
        var player = new GM_PlayerEntity();
        PlayerItemSnapshot[] items = [new() { ItemId = 23, Quantity = 2, NextRecoveryTime = 110 }];
        var before = GM_ItemMgr.PublishInventory(player, items, 0, 100, 500);
        Assert.Empty(GM_ItemMgr.PublishInventory(player, items, before.Version, 105, 500, true).Items);
        PlayerItemSnapshot[] recovered = [new() { ItemId = 23, Quantity = 3, NextRecoveryTime = 120 }];
        Assert.Single(GM_ItemMgr.PublishInventory(player, recovered, before.Version, 110, 500, true).Items);
        Assert.Same(before, player.InventoryBaseline);
        var update = GM_ItemMgr.PublishInventory(player, recovered, before.Version, 111, 500);
        Assert.Equal(before.Version, update.BaseVersion);
        Assert.Equal(3, Assert.Single(update.Items).Quantity);
        var gems = new GemStateResult { Status = GemStatus.Success, Instances = [new() { InstanceUid = 5, ItemId = 123 }] };
        var previous = GM_GemMgr.PublishState(player, gems, 0);
        Assert.Empty(GM_GemMgr.PublishState(player, gems, previous.Version, true).Instances);
        var removed = new GemStateResult { Status = GemStatus.Success };
        Assert.Single(GM_GemMgr.PublishState(player, removed, previous.Version, true).Instances);
        Assert.Same(previous, player.GemBaseline);
    }
}
