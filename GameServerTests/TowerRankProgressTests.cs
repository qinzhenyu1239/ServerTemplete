using Framework.Core.Net;
using Framework.Core.Serializer;
using Game;
using Game.Core.EntityMgr;
using Game.Core.GM_Config;
using Game.Core.GM_Tower;
using Game.Datas.DBEntities;
using Game.Datas.Messages;
using Game.Entries.Controllers;
using Game.Entries.Modules;
using GameServerTests.Gacha;

namespace GameServerTests;

public sealed class TowerRankProgressTests
{
    [Fact]
    public void UnchangedStandingsReadCurrentOnlineProgressAndRoundTripSelf()
    {
        const long id = 903100;
        var player = new Player { id = id, mainStage = 17, resonanceLevel = 0, baseLevel = 6 };
        var entry = new TowerRankEntry { PlayerId = id, Rank = 1, HighestFloor = 32 };
        var board = new TowerRankResult
        {
            Season = new TowerSeasonDefinition { SeasonId = 1 },
            Top = [entry], Self = entry, TotalCount = 1
        };
        var online = GachaMySqlTestEnvironment.AddOnlinePlayer(id, new Dictionary<int, long>());
        online.uPlayer.playerInfo = player;
        try
        {
            var first = RankModule.BuildResponse(board);
            (player.mainStage, player.resonanceLevel, player.baseLevel) = (18, 2, 7);
            var current = RoundTrip(RankModule.BuildResponse(board));

            Assert.Equal((17, 0, 6), Progress(Assert.Single(first.ranks)));
            Assert.Equal((18, 2, 7), Progress(Assert.Single(current.ranks)));
            Assert.Equal((18, 2, 7), Progress(current.self));
            Assert.Equal(32, current.self.highestFloor);
        }
        finally { GM_EntityMgr.Instance.RemovePlayer(id); }
    }

    [DatabaseFact, Trait("Category", "Database")]
    public async Task PullingRankReturnsTopTenAndOwnProgressOutsideTopTen()
    {
        var cs = GachaMySqlTestEnvironment.ReadConnectionString();
        await using var db = await GachaMySqlTestEnvironment.OpenConnectionAsync(cs);
        GachaMySqlTestEnvironment.InitializeServerServices(cs);
        GM_AccountEntityMgr.Instance.Init();
        using var scope = GM_ConfigMgr.Instance.Use(new ConfigSnapshot(0));
        int seasonId = Random.Shared.Next(1000000, 2000000);
        long selfId = Random.Shared.NextInt64(100000000000, 200000000000);
        var now = DateTime.UtcNow;
        GM_TowerMgr.Instance.Configure(new TowerConfiguration
        {
            Seasons = [new() { SeasonId = seasonId, StartUtc = now.AddDays(-1), EndUtc = now.AddDays(1) }]
        });
        var online = GachaMySqlTestEnvironment.AddOnlinePlayer(selfId, new Dictionary<int, long>());
        online.uPlayer.playerInfo = new Player { id = selfId, mainStage = 11, resonanceLevel = 0, baseLevel = 1 };
        online.uTower.isLoaded = true;
        online.uTower.seasonId = seasonId;
        online.uTower.progress = new TowerProgressSnapshot { SeasonId = seasonId, HighestFloor = 1 };
        bool seeded = false;
        try
        {
            var indices = Enumerable.Range(0, 11);
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db,
                "START TRANSACTION; INSERT INTO player(id,accountId,mainStage,resonanceLevel,baseLevel) VALUES " +
                string.Join(",", indices.Select(i => $"({selfId + i},{selfId + i},{11 + i},{2 * i},{1 + i})")) +
                ";INSERT INTO player_tower_progress(player_id,season_id,highest_floor,highest_floor_reached_at) VALUES " +
                string.Join(",", indices.Select(i => $"({selfId + i},{seasonId},{1 + i},UTC_TIMESTAMP(6))")) + ";COMMIT");
            seeded = true;

            var session = new IdSession { playerId = selfId, accountId = selfId };
            var request = new ReqPullingRank { typeId = (int)RankType.TowerSeason };
            var response = RoundTrip(Assert.IsType<ResPullingRank>(
                new RankController().DoReqPullingRank(session, request, selfId)));
            Assert.Equal((int)Respones.OK, response.status);
            Assert.Equal(11, response.totalCount);
            Assert.Equal(11, response.selfRank);
            Assert.Equal((11, 0, 1), Progress(response.self));
            Assert.Equal(10, response.ranks.Length);
            for (int rank = 1; rank <= 10; rank++)
            {
                int i = 11 - rank;
                var item = response.ranks[rank - 1];
                Assert.Equal(rank, item.rankNo);
                Assert.Equal(selfId + i, item.playerId);
                Assert.Equal((11 + i, 2 * i, 1 + i), Progress(item));
            }
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(selfId);
            GM_AccountEntityMgr.Instance.Init();
            if (seeded)
                await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db,
                    $"DELETE FROM player_tower_progress WHERE season_id={seasonId} AND player_id BETWEEN {selfId} AND {selfId + 10};" +
                    $"DELETE FROM player WHERE id BETWEEN {selfId} AND {selfId + 10}");
        }
    }

    private static (int, int, int) Progress(RankItem item) =>
        (item.mainStage, item.resonanceLevel, item.baseLevel);

    private static ResPullingRank RoundTrip(ResPullingRank response)
    {
        using var stream = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(response, stream, out string error), error);
        stream.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ResPullingRank), stream, out Message decoded, out error), error);
        return Assert.IsType<ResPullingRank>(decoded);
    }
}
