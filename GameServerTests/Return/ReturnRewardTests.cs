using System.Text;
using Framework.Core.Idempotency;
using Framework.Core.Net;
using Framework.Core.Serializer;
using Game;
using Game.Core.EntityMgr;
using Game.Core.GM_Config;
using Game.Core.GM_Item;
using Game.Core.GM_Return;
using Game.Datas.Excels;
using Game.Datas.Messages;
using Game.Entries.Controllers;
using Game.Entries.Modules;
using GameServerTests.Gacha;

namespace GameServerTests.Return;

public sealed class ReturnRewardTests
{
    private static readonly DateTime Now = new(2026, 12, 28, 5, 15, 10, DateTimeKind.Utc);
    private static readonly ReturnItem[] Rewards = [new(10027, 60), new(10001, 5000), new(10013, 5), new(10042, 5)];

    private static ReturnLoginResult Login(ReturnRow row, DateTime now, IReadOnlyList<ReturnItem> items = null) =>
        GM_ReturnMgr.EvaluateLogin(row, now, items ?? Rewards, () => (row?.ReturnId ?? 0) + 1);

    private static ReturnRow Pending() => new()
    {
        Version = 1, ReturnId = 31, LastLoginAt = Now.AddDays(-1),
        RewardJson = EconomicOperationPersistence.Serialize(new ReturnSnapshot(Rewards))
    };

    [Fact]
    public void FirstLoginOnlySetsBaselineAndEachRoleHasItsOwnThirtyDayBoundary()
    {
        Assert.False(Login(null, Now).Pending);
        var first = new ReturnRow { LastLoginAt = Now };
        var second = new ReturnRow { LastLoginAt = Now.AddDays(1) };
        Assert.False(Login(first, Now.AddDays(29)).Pending);
        Assert.False(Login(first, Now.AddDays(30).AddTicks(-10)).Pending);
        Assert.False(Login(second, Now.AddDays(30)).Pending);
        var current = Login(first, Now.AddDays(30));
        Assert.True(current.StartedNow && current.Pending);
        Assert.Equal(Rewards, current.Rewards);
        Assert.True(Login(first, Now.AddDays(31)).Pending);
    }

    [Fact]
    public void PendingCycleSurvivesLongAbsenceAndChangedConfigThenRestartsOnlyAfterAnotherAbsence()
    {
        var row = Pending();
        var changed = new ReturnItem[] { new(10001, 7) };
        foreach (var time in new[] { Now, Now.AddDays(75) })
        {
            var login = Login(row, time, changed);
            Assert.True(login.Pending);
            Assert.False(login.StartedNow);
            Assert.Equal(31, login.ReturnId);
            Assert.Equal(Rewards, login.Rewards);
        }
        row.IsClaimed = true;
        row.LastLoginAt = Now;
        var reconnect = Login(row, Now.AddHours(1), changed);
        Assert.False(reconnect.Pending);
        Assert.Equal(31, reconnect.ReturnId);
        var later = Login(row, Now.AddDays(30), changed);
        Assert.True(later.StartedNow);
        Assert.Equal(32, later.ReturnId);
        Assert.Equal(changed, later.Rewards);
    }

    [Fact]
    public void ClaimReplaysActualGrantAndOverflowWithoutGrantingTwice()
    {
        var row = Pending();
        string op = Guid.NewGuid().ToString("N");
        int grants = 0;
        ItemGrantResult Grant(IReadOnlyDictionary<int, long> items)
        {
            grants++;
            Assert.Equal(4, items.Count);
            Assert.Equal(60, items[10027]);
            var grant = new ItemGrantResult();
            foreach (var pair in items) grant.Rewards.Add(pair.Key, pair.Value);
            grant.Rewards[10027] = 10;
            grant.Overflow[10027] = 50;
            return grant;
        }
        Assert.Equal(Respones.ReturnUnavailable, GM_ReturnMgr.ClaimOnce(null, 31, op, Grant).Result.Status);
        Assert.Equal(Respones.ReturnUnavailable, GM_ReturnMgr.ClaimOnce(row, 30, op, Grant).Result.Status);
        Assert.Equal(0, grants);
        var first = GM_ReturnMgr.ClaimOnce(row, 31, op, Grant);
        Assert.Equal(Respones.OK, first.Result.Status);
        Assert.NotNull(first.Grant);
        row.IsClaimed = true;
        row.RewardJson = first.SnapshotJson;
        var replay = GM_ReturnMgr.ClaimOnce(row, 31, op, Grant);
        Assert.Null(replay.Grant);
        Assert.Equal(Respones.OK, replay.Result.Status);
        Assert.Equal(10, replay.Result.Receipt.Rewards[10027]);
        Assert.Equal(50, replay.Result.Receipt.Overflow[10027]);
        Assert.Equal(Respones.ReturnUnavailable,
            GM_ReturnMgr.ClaimOnce(row, 31, Guid.NewGuid().ToString("N"), Grant).Result.Status);
        var next = Pending();
        next.Version = 2;
        next.ReturnId = 32;
        Assert.Equal(Respones.ReturnUnavailable, GM_ReturnMgr.ClaimOnce(next, 31, op, Grant).Result.Status);
        Assert.Equal(1, grants);
    }

    [Fact]
    public void GrantFailureLeavesSnapshotAvailableForRetry()
    {
        var row = Pending();
        string op = Guid.NewGuid().ToString("N");
        Assert.Throws<InvalidOperationException>(() =>
            GM_ReturnMgr.ClaimOnce(row, 31, op, _ => throw new InvalidOperationException("grant failed")));
        Assert.True(Login(row, Now).Pending);
        var result = GM_ReturnMgr.ClaimOnce(row, 31, op, _ => new ItemGrantResult());
        Assert.Equal(Respones.OK, result.Result.Status);
        Assert.NotNull(result.Grant);
    }

    [Fact]
    public void ConfigPreloadsReturnRewardAndHotReloadDoesNotChangeExistingSnapshot()
    {
        var manager = GM_ConfigMgr.Instance;
        var config = manager.Build(Game.GameServer.BuildModuleConfigurations, null, false, null);
        Assert.True(config.HasTable<ReturnReward>());
        var original = config.GetAll<ReturnReward>().OrderBy(row => int.Parse(row.ID))
            .GroupBy(row => int.Parse(row.ItemID))
            .Select(group => new ReturnItem(group.Key, group.Sum(row => long.Parse(row.ItemCount)))).ToArray();
        Assert.NotEmpty(original);
        Assert.Equal(original, config.ReturnRewards);
        var source = new Dictionary<string, byte[]>(config.Shared.Files)
        {
            ["returnreward.json"] = Encoding.UTF8.GetBytes(
                """{"1":{"ID":"1","ItemID":"10001","ItemCount":"28"}}""")
        };
        var updated = manager.Build(Game.GameServer.BuildModuleConfigurations, null, false, null,
            package: ConfigPublicationTests.Repackage(config.Shared, source));
        Assert.Equal(new ReturnItem(10001, 28), Assert.Single(updated.ReturnRewards));
        Assert.Equal(original, config.ReturnRewards);
        Assert.Equal(Rewards, Login(Pending(), Now, updated.ReturnRewards).Rewards);
    }

    [Theory]
    [InlineData("1", "0")]
    [InlineData("1", "-1")]
    [InlineData("2", "5")]
    [InlineData("bad", "5")]
    public void RejectsInvalidRewardsBeforePublishing(string itemId, string count)
    {
        Assert.Throws<InvalidOperationException>(() => ReturnModule.BuildRewards(
            [new ReturnReward { ID = "1", ItemID = itemId, ItemCount = count }], id => id == 1));
    }

    [Fact]
    public void ClaimRequiresCurrentSessionAndValidOperationAndCycle()
    {
        var controller = new ReturnController();
        const long id = 93939732;
        var session = new IdSession { accountId = 1148, playerId = id };
        var entity = GachaMySqlTestEnvironment.AddOnlinePlayer(id, new Dictionary<int, long>());
        try
        {
            var request = new ReqClaimReturnReward { returnId = 31, operationId = "bad" };
            ResClaimReturnReward Query() => Assert.IsType<ResClaimReturnReward>(
                controller.DoClaimReturnReward(session, request, id));
            Assert.Equal((int)Respones.AccountIsNotLogin, Query().status);
            entity.uPlayer.s = session;
            Assert.Equal((int)Respones.InvalidParams, Query().status);
            request.operationId = Guid.NewGuid().ToString("N");
            request.returnId = 0;
            Assert.Equal((int)Respones.InvalidParams, Query().status);
        }
        finally { GM_EntityMgr.Instance.RemovePlayer(id); }
    }

    [Fact]
    public void AuthAndClaimMessagesPreserveIdentifiersInventoryAndOverflow()
    {
        var factory = new MessageFactory();
        factory.InitMeesagePool();
        const long id = 1218198120612037312;
        string op = Guid.NewGuid().ToString("N");
        var auth = RoundTrip(Module.AUTH, (short)Cmd.eGameAuthenticateRes, new ResGameAuthenticate
        {
            status = 1, autoSignedNow = true, afkStartedNow = true, returnPending = true, returnStartedNow = true,
            returnId = id, returnRewards = Rewards.Select(r => new ItemRewardMessage
                { itemId = r.ItemId, quantity = r.Quantity }).ToList()
        });
        Assert.True(auth.autoSignedNow && auth.afkStartedNow && auth.returnPending && auth.returnStartedNow);
        Assert.Equal(4, auth.returnRewards.Count);
        Assert.Equal(id, auth.returnId);
        Assert.Equal(id, RoundTrip(Module.PLAYER, 212,
            new ReqClaimReturnReward { operationId = op, returnId = id }).returnId);
        var reply = RoundTrip(Module.PLAYER, 213, new ResClaimReturnReward
        {
            status = 1, operationId = op, returnId = id, inventory = new() { status = 1 },
            rewards = [new() { itemId = 10027, quantity = 15 }],
            overflow = [new() { itemId = 10027, quantity = 45 }]
        });
        Assert.Equal(op, reply.operationId);
        Assert.Equal(id, reply.returnId);
        Assert.Equal(1, reply.inventory.status);
        Assert.Equal(15, Assert.Single(reply.rewards).quantity);
        Assert.Equal(45, Assert.Single(reply.overflow).quantity);

        T RoundTrip<T>(Module module, short cmd, T message) where T : Message
        {
            Assert.True(factory.GetMessage((short)module, cmd, out var type));
            Assert.Equal(typeof(T), type);
            using var stream = new MemoryStream(SerializerHelper.PBEncoder(message));
            Assert.True(GoogleProtocolCodec.TryDeserialize(type, stream, out var decoded, out var error), error);
            return Assert.IsType<T>(decoded);
        }
    }
}
