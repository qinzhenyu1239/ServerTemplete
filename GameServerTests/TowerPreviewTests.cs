using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Config;
using Game.Core.GM_Tower;
using Game.Datas.DBEntities;
using Game.Datas.GMEntities;
using GameServerTests.Gacha;

namespace GameServerTests;

public sealed class TowerPreviewTests
{
    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task ShopPreviewReadsInheritanceWithoutInitializingSeason()
    {
        const long id = 9000000000729;
        string connectionString = GachaMySqlTestEnvironment.ReadConnectionString();
        await using var db = await GachaMySqlTestEnvironment.OpenConnectionAsync(connectionString);
        GachaMySqlTestEnvironment.InitializeServerServices(connectionString);
        using var scope = GM_ConfigMgr.Instance.Use(new ConfigSnapshot(0));
        var now = DateTime.UtcNow;
        var previous = new TowerSeasonDefinition { SeasonId = 71, StartUtc = now.AddDays(-30), EndUtc = now.AddDays(-1) };
        var current = new TowerSeasonDefinition { SeasonId = 72, StartUtc = previous.EndUtc, EndUtc = now.AddDays(10) };
        var tower = GM_TowerMgr.Instance;
        tower.Configure(new TowerConfiguration
        {
            Seasons = new[] { previous, current },
            Stages = Enumerable.Range(1, 100).ToDictionary(i => i, i => new TowerStageDefinition { Floor = i })
        });
        var player = new Player { id = id, baseLevel = 1, createTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
        var online = GachaMySqlTestEnvironment.AddOnlinePlayer(id, new Dictionary<int, long>());
        online.uPlayer.playerInfo = player;
        try
        {
            Assert.Equal(0, tower.GetShopFloor(player, previous));
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db,
                $"INSERT INTO player_tower_progress(player_id,season_id,highest_floor) VALUES({id},71,72)");
            Assert.Equal(22, tower.GetShopFloor(player, current));
            Assert.False(online.uTower.isLoaded);
            Assert.Equal(0, await GachaMySqlTestEnvironment.ReadScalarAsync(db,
                $"SELECT COUNT(*) FROM player_tower_progress WHERE player_id={id} AND season_id=72"));
            Assert.Equal(0, await GachaMySqlTestEnvironment.ReadScalarAsync(db,
                $"SELECT COUNT(*) FROM player_tower_season_transition WHERE player_id={id}"));
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db,
                $"DELETE FROM player_tower_progress WHERE player_id={id} AND season_id=71");
            VerifySeasonUsesWorkerConnection(tower, id, now, connectionString);
            Assert.True(online.uTower.isLoaded);
            Assert.Equal(0, tower.GetShopFloor(player, current));
            Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(db,
                $"SELECT COUNT(*) FROM player_tower_season_transition WHERE player_id={id}"));
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(id);
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db,
                $"DELETE FROM player_tower_season_transition WHERE player_id={id} AND target_season_id=72;" +
                $"DELETE FROM player_tower_progress WHERE player_id={id} AND season_id IN (71,72)");
        }
    }

    private static void VerifySeasonUsesWorkerConnection(GM_TowerMgr tower, long id, DateTime now, string cs)
    {
        // Keep the worker scope synchronous. A direct GetGameInstance() here would open a second connection.
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var startWorker = DBService.Instance.WorkerFactory(cs, 1);
        using var worker = startWorker();
        using (var warmup = DBService.Instance.RentGame())
            Assert.Equal(1, warmup.Client.Ado.GetInt("SELECT 1"));
        using (var timings = new DatabaseTimings(lines.Enqueue))
        using (timings.BeginRequest("TowerSeason"))
            Assert.Equal(0, tower.GetSnapshot(id, now).Progress.HighestFloor);
        var sample = Assert.Single(lines.Where(line => line.Contains("operation=TowerSeason ")));
        Assert.Contains("Execute[n=", sample);
        Assert.DoesNotContain("Open[n=", sample);
    }
}
