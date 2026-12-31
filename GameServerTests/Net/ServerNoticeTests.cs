using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using DotNetty.Buffers;
using DotNetty.Transport.Channels.Embedded;
using Framework.Core.Net;
using Framework.Core.Serializer;
using Game;
using Game.Core.EntityMgr;
using Game.Core.GM_Notice;
using Game.Core.GM_OnlineTime;
using Game.Datas.GMEntities;
using Game.Datas.Messages;
using Game.Entries.Controllers;
using Game.Entries.HttpControllers;
using Game.Entries.Modules;

namespace GameServerTests.Net;

public sealed class ServerNoticeTests
{
    private static ServerNoticeData Item(long id, string text = "Maintenance") =>
        new(id, 1, 2, "维护", null, "5 服维护", [new("text", text, null)], 1, "仅 5 服", 100, 0, true, true, 120);

    private static ServerNoticePage Page(string epoch, long version, params ServerNoticeData[] items) =>
        new(1, null, 5, epoch, version, items, "", 130);

    private static ServerNoticeChange Signal(string epoch, long version) =>
        new(epoch, version, Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task LostAckOnlyRepeatsConfirmationAndZoneRestartsDoNotResetClientVersion()
    {
        var page = Page("first", 12, Item(1));
        int calls = 0;
        var acks = new List<(string, long)>();
        var manager = new GM_ServerNoticeMgr(5, (_, _, _, _) =>
        {
            calls++;
            return Task.FromResult(page);
        }, (epoch, version, _) =>
        {
            acks.Add((epoch, version));
            if (acks.Count == 1) throw new HttpRequestException();
            return Task.FromResult(new ServerNoticeAck(1, null));
        });
        try
        {
            await manager.RefreshAsync();
            Assert.Equal(1, manager.Current.Version);
            await manager.RefreshAsync(Signal("first", 12));
            Assert.Equal(1, calls);
            Assert.Equal(2, acks.Count);
            page = Page("second", 1, Item(1));
            await manager.RefreshAsync(Signal("second", 1));
            Assert.Equal(("second", 1L), acks.Last());
            Assert.Equal(1, manager.Current.Version);
            page = Page("second", 2, Item(1, "changed"));
            await manager.RefreshAsync(Signal("second", 2));
            Assert.Equal(2, manager.Current.Version);
            page = Page("second", 4);
            await manager.RefreshAsync(Signal("second", 4));
            Assert.Equal(3, manager.Current.Version);
            Assert.Empty(manager.Current.Items);
            await manager.RefreshAsync(Signal("first", 99));
            Assert.Equal(("second", 4L), acks.Last());
            Assert.Equal(3, manager.Current.Version);
        }
        finally { await manager.StopAsync(); }
    }

    [Fact]
    public async Task SupersededPullNeverInstallsOrAcknowledgesOldPages()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var acks = new List<string>();
        var manager = new GM_ServerNoticeMgr(5, async (_, _, _, ct) =>
        {
            if (++calls > 1) return Page("new", 1, Item(5));
            entered.SetResult();
            await release.Task.WaitAsync(ct);
            return Page("old", 10, Item(1));
        }, (epoch, _, _) =>
        {
            acks.Add(epoch);
            return Task.FromResult(new ServerNoticeAck(1, null));
        });
        try
        {
            Task refresh = manager.RefreshAsync(Signal("old", 10));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (int i = 0; i < 20; i++)
                Assert.Same(refresh, manager.RefreshAsync(Signal("new", 1)));
            Assert.Null(manager.Current);
            release.SetResult();
            await refresh;
            Assert.Equal(2, calls);
            Assert.Equal(5, Assert.Single(manager.Current.Items).Id);
            Assert.Equal("new", Assert.Single(acks));
        }
        finally { await manager.StopAsync(); }
    }

    [Fact]
    public async Task IncompleteWrongZoneAndOlderPagesCannotClearAUsableSnapshot()
    {
        var pages = new Queue<ServerNoticePage>([
            Page("a", 1, Item(1)) with { NextCursor = "second" },
            Page("a", 1) with { Code = -409 },
            Page("a", 2, Item(2)) with { NextCursor = "more" },
            Page("a", 2, Item(3)),
            Page("a", 3) with { ServerId = 6 },
            Page("a", 1),
            Page("a", 3, Item(4)) with { NextCursor = "more" },
            Page("a", 3, Item(4))
        ]);
        var calls = new List<(string, long, string)>();
        int acks = 0;
        var manager = new GM_ServerNoticeMgr(5, (epoch, version, cursor, _) =>
        {
            calls.Add((epoch, version, cursor));
            return Task.FromResult(pages.Dequeue());
        }, (_, _, _) =>
        {
            acks++;
            return Task.FromResult(new ServerNoticeAck(1, null));
        });
        try
        {
            await manager.RefreshAsync();
            Assert.Equal(("a", 1L, "second"), calls[1]);
            Assert.Equal(("", 0L, ""), calls[2]);
            Assert.Equal(("a", 2L, "more"), calls[3]);
            var valid = manager.Current;
            Assert.Equal(new long[] { 2, 3 }, valid.Items.Select(i => i.Id));
            for (int i = 0; i < 3; i++)
            {
                await manager.RefreshAsync(Signal("a", 3));
                Assert.Same(valid, manager.Current);
            }
            Assert.Equal(1, acks);
            Assert.Empty(pages);
        }
        finally { await manager.StopAsync(); }
    }

    [Fact]
    public async Task ColdReadsCoalesceAfterFailureAndStopFetchingAsSoonAsTheCacheIsReady()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var manager = new GM_ServerNoticeMgr(5, async (_, _, _, ct) =>
        {
            if (++calls == 1) return Page("a", 1) with { Code = -503 };
            entered.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Page("a", 2, Item(1));
        }, (_, _, _) => Task.FromResult(new ServerNoticeAck(1, null)));
        try
        {
            await manager.RefreshAsync();
            Assert.Null(manager.Current);
            Assert.Null(manager.SubscribeAndRead(new()).Snapshot);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (int i = 0; i < 10; i++) Assert.Null(manager.SubscribeAndRead(new()).Snapshot);
            Task active = manager.RefreshAsync();
            release.SetResult();
            await active;
            for (int i = 0; i < 10; i++) Assert.Single(manager.SubscribeAndRead(new()).Snapshot.Items);
            Assert.Equal(2, calls);
        }
        finally { await manager.StopAsync(); }
    }

    [Fact]
    public async Task ShutdownCancelsStartupAndDiscardsLateResponses()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var manager = new GM_ServerNoticeMgr(5, async (_, _, _, ct) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return Page("a", 1, Item(1));
        }, (_, _, _) => throw new InvalidOperationException());
        manager.Start();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await manager.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(manager.Current);
    }

    [Fact]
    public void PagingTracksOriginalOffsetsAndEnforcesWireBudgetAndPopupEligibility()
    {
        var items = Enumerable.Range(1, 12).Select(i => Item(i, new string('维', 4000))).ToArray();
        items[3] = items[3] with { EndMs = 130 };
        items[5] = items[5] with { StartMs = 150 };
        var read = new ServerNoticeRead(new("a", 7, 4, items), 121);
        Assert.Equal(-503, ServerNoticeModule.Page(null, 0, 0, 130).code);
        Assert.Equal(-409, ServerNoticeModule.Page(read, 3, 1, 130).code);
        var ids = new List<long>();
        int offset = 0;
        do
        {
            var reply = ServerNoticeModule.Page(read, 4, offset, 130);
            Assert.Equal(1, reply.code);
            Assert.Equal(4, reply.version);
            Assert.InRange(SerializerHelper.PBEncoder(reply).Length, 1, 40 * 1024);
            Assert.All(reply.items, i => Assert.False(i.popupOnline));
            ids.AddRange(reply.items.Select(i => i.id));
            int next = string.IsNullOrEmpty(reply.nextCursor) ? 0 : int.Parse(reply.nextCursor);
            Assert.True(next == 0 || next > offset);
            offset = next;
        } while (offset != 0);
        Assert.Equal(items.Select(i => i.Id).Except([4L, 6L]), ids);
        Assert.True(ServerNoticeModule.Page(read with { OnlineSinceMs = 119 }, 0, 0, 130).items[0].popupOnline);
    }

    [Fact]
    public async Task CurrentSessionSubscribesOnFirstRequestAndOldClientsReceiveNoPush()
    {
        var oldSessions = SessionMgr.Instance;
        var oldEntities = GM_EntityMgr.Instance;
        var subscribed = new EmbeddedChannel();
        var legacy = new EmbeddedChannel();
        var reconnect = new EmbeddedChannel();
        var page = Page("epoch", 1, Item(1001));
        int calls = 0;
        var manager = new GM_ServerNoticeMgr(5, (_, _, _, _) =>
        {
            calls++;
            return Task.FromResult(page);
        }, (_, _, _) => Task.FromResult(new ServerNoticeAck(1, null)));
        var module = new ServerNoticeModule(manager);
        try
        {
            SessionMgr.Instance = new();
            GM_EntityMgr.Instance = new();
            var players = (ConcurrentDictionary<long, GM_PlayerEntity>)typeof(GM_EntityMgr)
                .GetField("players", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(GM_EntityMgr.Instance);
            IdSession Bind(EmbeddedChannel channel, long playerId)
            {
                var session = new IdSession { client = channel, playerId = playerId };
                SessionMgr.Instance.BindAuthenticatedAccount(session, playerId, $"auth{playerId}");
                var player = new GM_PlayerEntity();
                player.uPlayer.s = session;
                players[playerId] = player;
                return session;
            }

            var session = Bind(subscribed, 5);
            Bind(legacy, 6);
            players[5].uOnlineTime = new(session, DateTimeOffset.FromUnixTimeMilliseconds(110).UtcDateTime, 1);
            Assert.Equal(110L, GM_OnlineTimeMgr.Instance.SessionStartedMs(session));
            await manager.RefreshAsync();
            Assert.Equal((int)Respones.AccountIsNotLogin, module.HandlerGetNoticeList(session, new(), 6).code);
            Assert.Equal((int)Respones.InvalidParams, module.HandlerGetNoticeList(session, new() { cursor = "-1" }, 5).code);
            for (int i = 0; i < 10; i++)
            {
                var item = Assert.Single(module.HandlerGetNoticeList(session, new(), 5).items);
                Assert.Equal(1001, item.id);
                Assert.True(item.popupOnline);
            }
            Assert.Equal(1, calls);
            page = Page("epoch", 2);
            await manager.RefreshAsync(Signal("epoch", 2));
            Assert.Null(legacy.ReadOutbound<IByteBuffer>());
            var packet = subscribed.ReadOutbound<IByteBuffer>();
            try
            {
                Assert.Equal(102, packet.ReadShortLE());
                Assert.Equal(216, packet.ReadShortLE());
                Assert.Equal(5, packet.ReadLongLE());
                packet.ReadShortLE();
                Assert.Equal(0, packet.ReadLongLE());
                var payload = new byte[packet.ReadableBytes];
                packet.ReadBytes(payload);
                Assert.Equal(new byte[] { 8, 2 }, payload);
            }
            finally { packet?.Release(); }
            Assert.Empty(module.HandlerGetNoticeList(session, new(), 5).items);
            await manager.RefreshAsync(Signal("epoch", 2));
            Assert.Null(subscribed.ReadOutbound<IByteBuffer>());

            GM_OnlineTimeMgr.Instance.EndSession(session);
            Assert.Null(GM_OnlineTimeMgr.Instance.SessionStartedMs(session));
            var replacement = Bind(reconnect, 5);
            players[5].uOnlineTime = new(replacement, DateTimeOffset.FromUnixTimeMilliseconds(140).UtcDateTime, 1);
            page = Page("epoch", 3, Item(1001));
            await manager.RefreshAsync(Signal("epoch", 3));
            Assert.Null(reconnect.ReadOutbound<IByteBuffer>());
            Assert.Equal((int)Respones.AccountIsNotLogin, module.HandlerGetNoticeList(session, new(), 5).code);
            var prior = Assert.Single(module.HandlerGetNoticeList(replacement, new(), 5).items);
            Assert.True(prior.popupOnEnter);
            Assert.False(prior.popupOnline);
        }
        finally
        {
            await module.StopAsync();
            SessionMgr.Instance = oldSessions;
            GM_EntityMgr.Instance = oldEntities;
            subscribed.FinishAndReleaseAll();
            legacy.FinishAndReleaseAll();
            reconnect.FinishAndReleaseAll();
        }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{")]
    public async Task NoticeEndpointsRejectInvalidSignaturesBeforeParsingPayload(string payload)
    {
        ReqNoticeHttp Invalid(int serverId) => new()
        {
            serverId = serverId, payload = payload, timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            nonce = Guid.NewGuid().ToString("N"), signature = "bad"
        };

        static void AssertForbidden(string response)
        {
            using var json = JsonDocument.Parse(response);
            Assert.Equal(-403, json.RootElement.GetProperty("code").GetInt32());
        }

        AssertForbidden(ServerNoticeModule.Instance.HandlerNoticeChanged(Invalid(5)));
        AssertForbidden(NoticeModule.Instance.Server("GetServerNotice", Invalid(5)));
        AssertForbidden(await NoticeModule.Instance.Admin("SaveNotice", Invalid(0)));
    }

    [Fact]
    public void ControllersRejectUnauthenticatedInputsAndMessagesMatchTheClientContract()
    {
        var denied = Assert.IsType<ResNoticeList>(new ServerNoticeController().DoGetNoticeList(null, new(), 1));
        Assert.Equal((int)Respones.AccountIsNotLogin, denied.code);
        Assert.Contains("invalid", new HttpServerNoticeController().NoticeChanged(null));
        const string base64 = "CAEQFhiA0JX/vDEidQjpBxACGAEiBue7tOaKpCoIYmFveGlhbmcyCzUg5pyN57u05oqkOhQKBHRleHQSDDEwOjAwIOW8gOWnizoRCgVpbWFnZRoIYmFveGlhbmdAB0oJ5LuFIDUg5pyNUPCBlf+8MVjA1NL/vDFgAWgBcPCBlf+8MSoBMQ==";
        using var stream = new MemoryStream(Convert.FromBase64String(base64));
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ResNoticeList), stream, out var message, out var error), error);
        var reply = Assert.IsType<ResNoticeList>(message);
        var item = Assert.Single(reply.items);
        Assert.Equal("5 服维护", item.title);
        Assert.Equal("baoxiang", item.blocks[1].key);
        Assert.Equal(1699999990000, item.activatedAtMs);
        Assert.Equal(base64, Convert.ToBase64String(SerializerHelper.PBEncoder(reply)));
        Assert.Equal(214, new ReqNoticeList().GetCmd());
        Assert.Equal(215, reply.GetCmd());
        Assert.Equal(216, new ResNoticeChanged().GetCmd());
    }
}
