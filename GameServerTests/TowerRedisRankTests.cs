using Game.Core.GM_Tower;
using StackExchange.Redis;
using Row = Game.Core.GM_Tower.GM_TowerMgr.TowerRankRow;

namespace GameServerTests;

public sealed class TowerRedisRankTests
{
    private static Row Entry(long id, int floor, int micros = 0) => new()
    {
        player_id = id, highest_floor = floor, name = $"玩家:{id}", avatar_id = 7,
        highest_floor_reached_at = new DateTime(2026, 1, 1).AddTicks(micros * 10)
    };

    [Fact]
    public void MemberOrderPreservesMicrosecondsAndLongIds()
    {
        string first = GM_TowerMgr.EncodeMember(Entry(long.MaxValue - 1, 1));
        string second = GM_TowerMgr.EncodeMember(Entry(long.MaxValue, 1));
        string third = GM_TowerMgr.EncodeMember(Entry(1, 1, 1));
        Assert.True(string.CompareOrdinal(first, second) < 0);
        Assert.True(string.CompareOrdinal(second, third) < 0);
    }

    private sealed class RedisFactAttribute : FactAttribute
    {
        public RedisFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("TOWER_TEST_REDIS")))
                Skip = "Set TOWER_TEST_REDIS to a test Redis endpoint.";
        }
    }

    [RedisFact]
    public void RedisBoardSupportsTiesUpdatesEmptyAndMissingKeys()
    {
        string endpoint = Environment.GetEnvironmentVariable("TOWER_TEST_REDIS");
        using var connection = ConnectionMultiplexer.Connect(endpoint);
        var db = connection.GetDatabase(3);
        string key = $"test:tower:{Guid.NewGuid():N}";
        var season = new TowerSeasonDefinition { SeasonId = 9 };
        TowerRankResult Read(long id) => GM_TowerMgr.ReadBoard(db, key, season, id, 2);
        try
        {
            Assert.Null(Read(1));
            GM_TowerMgr.ReplaceBoard(db, key, []);
            Assert.Empty(Read(1).Top);
            GM_TowerMgr.UpsertRank(db, key, Entry(1, 3));
            Assert.Equal(1, Read(1).Self.Rank);
            GM_TowerMgr.ReplaceBoard(db, key, [Entry(1, 3, 1), Entry(3, 3), Entry(2, 3), Entry(4, 4)]);
            var result = Read(1);
            Assert.Equal(4, result.TotalCount);
            Assert.Equal(4, result.Self.Rank);
            Assert.Equal(new long[] { 4, 2 }, result.Top.Select(r => r.PlayerId));
            Assert.Null(Read(5).Self);
            var changed = Entry(1, 5);
            changed.name = "更新后的名字";
            GM_TowerMgr.UpsertRank(db, key, changed);
            GM_TowerMgr.UpsertRank(db, key, changed);
            Assert.Equal(4, Read(1).TotalCount);
            Assert.Equal(1, Read(1).Self.Rank);
            Assert.Equal(changed.name, Read(1).Top[0].Name);
            db.KeyDelete(key);
            Assert.Null(Read(1));
        }
        finally { db.KeyDelete(new RedisKey[] { key, key + ":members" }); }
    }
}
