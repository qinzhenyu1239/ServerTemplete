using Framework.Core.Idempotency;
using Framework.Core.Net;
using Framework.Core.Serializer;
using Game;
using Game.Core.EntityMgr;
using Game.Core.GM_AFK;
using Game.Core.GM_Chapter;
using Game.Core.GM_Config;
using Game.Datas.DBEntities;
using Game.Datas.Excels;
using Game.Datas.Messages;
using Game.Entries.Controllers;
using Game.Entries.Modules;
using GameServerTests.Gacha;
using System.Text;

namespace GameServerTests.AFK;

public sealed class AFKFlowTests
{
    private static AFKConfiguration Config() => AFKConfiguration.Build(
        [new FeatureUnlock { FeatureKey = "AFK", BaseLevel = "2" }],
        [new ChapterOverall { Type = "1", StageID = "3", AFKReward = "10001,10,100|10092,1,100", AFKRewardTime = "300" }],
        [3], _ => true);

    [Fact]
    public void LegacyPackageDisablesAFKOnlyWhenBothColumnsAndUnlockAreAbsent()
    {
        var manager = GM_ConfigMgr.Instance;
        var current = manager.Build(Game.GameServer.BuildModuleConfigurations, null, false, null);
        var previous = new ConfigSnapshot(0);
        ConfigSnapshot Load(string chapter, string unlocks = "{}")
        {
            var files = new Dictionary<string, byte[]>
            {
                ["chapteroverall.json"] = Encoding.UTF8.GetBytes(chapter),
                ["featureunlock.json"] = Encoding.UTF8.GetBytes(unlocks)
            };
            var snapshot = new ConfigSnapshot(0, shared: ConfigPublicationTests.Repackage(current.Shared, files))
                { Chapters = current.Chapters };
            snapshot.LoadShared<FeatureUnlock>(previous);
            snapshot.LoadShared<ChapterOverall>(previous);
            using var scope = manager.Use(snapshot);
            AFKModule.Instance.Init();
            return snapshot;
        }

        const string legacy = """{"1":{"ID":"1","Type":"1","StageID":"1"}}""";
        using (manager.Use(Load(legacy)))
        {
            Assert.Null(manager.Current.AFK);
            var afk = GM_AFKMgr.Instance;
            Assert.False(afk.StartOnLogin(123));
            Assert.Equal(Respones.AFKUnavailable, afk.GetInfo(123).Status);
            Assert.Equal(Respones.AFKUnavailable, afk.Claim(123, 1, Guid.NewGuid().ToString("N")).Status);
            afk.OnLevelChangedLocked(null, 123, 1, 2, DateTime.UtcNow);
            Assert.Null(afk.AdvanceChapterLocked(null, 123, 2, 1, DateTime.UtcNow));
        }
        Assert.Throws<InvalidOperationException>(() => Load(legacy,
            """{"21":{"ID":"21","FeatureKey":"AFK","BaseLevel":"2"}}"""));
        Assert.Throws<InvalidOperationException>(() => Load("""{"1":{"ID":"1","AFKReward":""}}"""));
        Assert.Throws<InvalidOperationException>(() => Load("""{"1":{"ID":"1","AFKRewardTime":null}}"""));
    }

    [Fact]
    public void PublishedConfigUsesHighestActualNormalClearAndIgnoresWaveAndNightmare()
    {
        var snapshot = GM_ConfigMgr.Instance.Build(Game.GameServer.BuildModuleConfigurations, null, false, null);
        Assert.Equal(int.Parse(snapshot.GetAll<FeatureUnlock>().Single(r => r.FeatureKey == "AFK").BaseLevel),
            snapshot.AFK.RequiredBaseLevel);
        var chapters = snapshot.Chapters;
        Assert.Equal(chapters.NormalStageIds, snapshot.AFK.Stages.Keys.Order().ToArray());
        var now = DateTime.UtcNow;
        var progress = new List<ChapterProgressSnapshot>
        {
            new() { StageId = 4, HighestWave = 20 },
            new() { StageId = 10001, ClearedAt = now },
            new() { StageId = 999999, ClearedAt = now }
        };
        Assert.Equal(1, GM_ChapterMgr.HighestClearedNormal(chapters, progress));
        progress.Add(new() { StageId = 3, ClearedAt = now });
        progress.Add(new() { StageId = 2, ClearedAt = now.AddSeconds(1) });
        Assert.Equal(3, GM_ChapterMgr.HighestClearedNormal(chapters, progress));
    }

    [Fact]
    public void RegisteredMessagesRoundTripIncludingCycleAndNestedRewards()
    {
        var factory = new MessageFactory();
        factory.InitMeesagePool();
        var info = new ResGetAFKInfo { status = 1, stageId = 3, canClaim = true,
            elapsedSeconds = 900, cycleId = 1812613700123456L, rewards = [new() { itemId = 30001, quantity = 2 }] };
        var op = Guid.NewGuid().ToString("N");
        RoundTrip(208, new ReqGetAFKInfo());
        Assert.Equal(info.cycleId, RoundTrip(209, info).cycleId);
        Assert.Equal(op, RoundTrip(210, new ReqClaimAFKReward { operationId = op, cycleId = info.cycleId }).operationId);
        var received = RoundTrip(211, new ResClaimAFKReward { status = 1, operationId = op, info = info,
            rewards = [new() { itemId = 10013, quantity = 5 }], inventory = new() { status = 1 } });
        Assert.Equal(10013, Assert.Single(received.rewards).itemId);
        Assert.Equal(30001, Assert.Single(received.info.rewards).itemId);
        Assert.Equal(1, received.inventory.status);

        T RoundTrip<T>(short cmd, T value) where T : Message
        {
            Assert.True(factory.GetMessage((short)Module.PLAYER, cmd, out Type type));
            Assert.Equal(typeof(T), type);
            using var stream = new MemoryStream(SerializerHelper.PBEncoder(value));
            Assert.True(GoogleProtocolCodec.TryDeserialize(type, stream, out var decoded, out var error), error);
            return Assert.IsType<T>(decoded);
        }
    }

    [Fact]
    public void GetInfoChecksSessionAndBaseLevelThenReusesCachedPreviewUntilNextPeriod()
    {
        var config = Config();
        using var scope = GM_ConfigMgr.Instance.Use(new ConfigSnapshot(1) { AFK = config });
        const long playerId = 96969696;
        var controller = new AFKController();
        var session = new IdSession { playerId = playerId, accountId = 123 };
        var entity = GachaMySqlTestEnvironment.AddOnlinePlayer(playerId, new Dictionary<int, long>());
        try
        {
            entity.uPlayer.playerInfo = new Player { id = playerId, baseLevel = 1, mainStage = 4 };
            ResGetAFKInfo Query() => Assert.IsType<ResGetAFKInfo>(controller.DoGetAFKInfo(session, new(), playerId));
            Assert.Equal((int)Respones.AccountIsNotLogin, Query().status);
            entity.uPlayer.s = session;
            Assert.Equal((int)Respones.LevelIsNotEnough, Query().status);
            Assert.Equal((int)Respones.InvalidParams, Assert.IsType<ResClaimAFKReward>(
                controller.DoClaimAFKReward(session, new(), playerId)).status);
            entity.uPlayer.playerInfo.baseLevel = 2;
            var start = GM_AFKMgr.Start(3, DateTime.UtcNow.AddMinutes(-6));
            var cached = AFKSettlement.Settle(config, start, start.StartTime.AddMinutes(5));
            GM_AFKMgr.SyncCommitted(playerId, cached);
            Assert.False(GM_AFKMgr.Instance.StartOnLogin(playerId));
            var first = Query();
            Assert.Equal((int)Respones.OK, first.status);
            Assert.Equal(3, first.stageId);
            Assert.True(first.canClaim);
            Assert.Equal(28800, first.maxSeconds);
            Assert.Equal(120, first.hourlyRewards.Single(item => item.itemId == 10001).quantity);
            Assert.Equal(10, first.rewards.Single(item => item.itemId == 10001).quantity);
            Assert.Equal(first.cycleId, Query().cycleId);
            Assert.Same(cached, entity.uAFK.State);
            Assert.False(GM_AFKMgr.Due(config, cached, start.StartTime.AddSeconds(599)));
            Assert.True(GM_AFKMgr.Due(config, cached, start.StartTime.AddSeconds(600)));
        }
        finally { GM_EntityMgr.Instance.RemovePlayer(playerId); }
    }

    [Fact]
    public void ClaimRejectsEarlyOrStaleCyclesAndReplaysTheOriginalUnwrappedGrant()
    {
        var config = Config();
        var start = GM_AFKMgr.Start(3, DateTime.UtcNow);
        Assert.Equal(0, start.StartTime.Ticks % 10);
        Assert.Equal(start.CycleId, GM_AFKMgr.Start(3, start.StartTime).CycleId);
        Assert.Equal(Respones.AFKNoRewards, GM_AFKMgr.PrepareClaim(config, start, start.CycleId,
            start.StartTime.AddSeconds(299), out _).Status);
        var at = start.StartTime.AddHours(10);
        Assert.Equal(Respones.OK, GM_AFKMgr.PrepareClaim(config, start, start.CycleId, at, out var settled).Status);
        Assert.Equal(960, settled.Rewards[10001]);
        var after = GM_AFKMgr.Start(3, at);
        Assert.Empty(after.Rewards);
        Assert.Equal(Respones.AFKCycleChanged, GM_AFKMgr.PrepareClaim(config, after, start.CycleId,
            at.AddHours(1), out var unmodified).Status);
        Assert.Same(after, unmodified);
        var hash = OperationRequestHasher.Compute("afk-claim", start.CycleId);
        var json = EconomicOperationPersistence.Serialize(
            new AFKClaimResult(Respones.OK, new Dictionary<int, long> { [10013] = 4 }));
        Assert.Equal(4, GM_AFKMgr.Replay(hash, hash, json).Rewards[10013]);
        Assert.Equal(Respones.EconomicOperationConflict,
            GM_AFKMgr.Replay(hash, OperationRequestHasher.Compute("afk-claim", after.CycleId), json).Status);
    }
}
