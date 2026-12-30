using Framework.Core.Net;
using Game;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_AFK;
using Game.Core.GM_Chapter;
using Game.Core.GM_Config;
using Game.Core.GM_Item;
using Game.Core.GM_Task;
using Game.Core.GM_Tower;
using Game.Datas.Excels;
using Game.Datas.GMEntities;
using GameServerTests.Gacha;
using MySqlConnector;
using System.Configuration;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Player = Game.Datas.DBEntities.Player;

namespace GameServerTests.Tasks;

[Collection("System.Threading.Tasks.Task database")]
public sealed class GameplayActionTaskTests
{
    private static TaskConfiguration Missions(params int[] types) =>
        TaskConfiguration.Build([], [], [], types.Select(type => new Mission
        {
            ID = (type * 100 + 1).ToString(), Type = "1", Task_Type = type.ToString(),
            task_value = type switch { 4 => "3,5", 6 => "3,2", 11 => "3,3", _ => "3" }
        }).ToArray());

    [Fact]
    public void ActionCountersAreServerOnlyAndFollowTheActiveConfiguration()
    {
        var tasks = GM_TaskMgr.Instance;
        using var scope = GM_ConfigMgr.Instance.Use(new ConfigSnapshot(0) { Tasks = Missions(2, 6, 14, 24, 25, 28, 30) });
        foreach (var row in GM_ConfigMgr.Instance.Current.Tasks.Tasks)
        {
            Assert.True(tasks.TracksTaskType(row.Type));
            Assert.False(row.AllowsClientProgress);
            Assert.Equal(row.Type == 14 ? 1L : 3L, row.Target);
        }
        using var replacement = GM_ConfigMgr.Instance.Use(new ConfigSnapshot(0) { Tasks = Missions(25) });
        Assert.False(tasks.TracksTaskType(24));
        Assert.True(tasks.TracksTaskType(25));
        Assert.False(tasks.TracksTaskType(28));
    }

    [Fact]
    public void BattleReportsAllowSkillSelectionSpecificAndTotalKillsAndReactions()
    {
        var missions = Missions(4, 11, 15, 26);
        Assert.All(missions.Tasks, task => Assert.True(task.AllowsClientProgress));
        var total = missions.Tasks.Single(task => task.Type == 26);
        Assert.Equal(3, total.Target);
        Assert.True(total.Matches(new TaskProgressEvent(26, 1, Variant: 1)));
        Assert.True(total.Matches(new TaskProgressEvent(26, 1, Variant: 3)));
    }

    [Theory]
    [InlineData(24, "0")]
    [InlineData(25, "1,2")]
    [InlineData(26, "")]
    [InlineData(26, "0")]
    [InlineData(26, "-1")]
    [InlineData(26, "3,2")]
    [InlineData(28, "")]
    [InlineData(33, "2")]
    [InlineData(33, "0,10")]
    [InlineData(33, "2,0")]
    [InlineData(34, "-1")]
    public void InvalidTaskParametersFailDuringConfigLoad(int type, string values)
    {
        var row = new Mission { ID = "1001", Type = "1", Task_Type = type.ToString(), task_value = values };
        Assert.Throws<InvalidOperationException>(() => TaskConfiguration.Build([], [], [], [row]));
    }

    private static ConfigSnapshot Configuration(DateTime now)
    {
        var gold = new ItemDropEntry { ItemId = 10001, Min = 5, Max = 5, Probability = 100 };
        var drop = new ItemDropGroup { Probability = 10000, Bases = [new ItemDropBase { Entries = [gold] }] };
        return new ConfigSnapshot(typeof(Item), new()
        {
            ["10001"] = new Item { id = 10001, type = 1 },
            ["10093"] = new Item { id = 10093, type = 1 }
        })
        {
            Tasks = Missions(24, 25, 28),
            ItemUse = new ItemUseConfiguration
            {
                AllDrops = new Dictionary<int, IReadOnlyList<ItemDropGroup>> { [1] = [drop] }
            },
            Chapters = new ChapterConfiguration
            {
                NormalStageIds = [1],
                Stages = new Dictionary<int, ChapterStageDefinition> { [1] = new() { StageId = 1 } },
                SweepDropByStage = new Dictionary<int, int> { [1] = 1 }
            },
            AFK = AFKConfiguration.Build([new() { FeatureKey = "AFK", BaseLevel = "1" }],
                [new() { Type = "1", StageID = "1", AFKRewardTime = "300", AFKReward = "10001,10,100" }],
                [1], id => id == 10001),
            Tower = new TowerConfiguration
            {
                Seasons = [new() { SeasonId = 1, StartUtc = now.AddDays(-2), EndUtc = now.AddDays(1) }],
                Stages = new Dictionary<int, TowerStageDefinition> { [1] = new() { Floor = 1 }, [2] = new() { Floor = 2 } }
            }
        };
    }

    [DatabaseFact, Trait("Category", "Database")]
    public async Task SweepClaimAndTowerStartOnlyCreditCommittedNewActions()
    {
        const long playerId = 242528;
        DateTime now = DateTime.UtcNow;
        using var scope = GM_ConfigMgr.Instance.Use(Configuration(now));
        var originalDb = DBService.Instance;
        var originalEntities = GM_EntityMgr.Instance;
        object previousConfig = AppContext.GetData("APP_CONFIG_FILE");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = await GachaMySqlTestEnvironment.OpenConnectionAsync(builder.ConnectionString);
        Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(admin, sql);
        Task<long> Scalar(string sql) => GachaMySqlTestEnvironment.ReadScalarAsync(admin, sql);
        string database = "task_actions_" + Guid.NewGuid().ToString("N");
        await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{database}`");
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_item", "player_chapter_progress", "player_chapter_sweep_operation",
                "player_afk_state", "player_afk_claim_operation", "player_tower_progress", "player_tower_season_transition",
                "player_battle", "player_battle_operation", "player_task_progress", "player_task_reward_claim" })
            {
                string ddl = Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` [(].*?[)] ENGINE=[^;]+;", RegexOptions.Singleline).Value;
                Assert.NotEmpty(ddl);
                await Execute(ddl);
            }
            long created = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds();
            await Execute($"INSERT INTO player(id,accountId,baseLevel,createTime) VALUES({playerId},1,1,{created});" +
                $"INSERT INTO player_item(player_id,item_id,quantity) VALUES({playerId},10093,1);" +
                $"INSERT INTO player_chapter_progress(player_id,stage_id,cleared_at) VALUES({playerId},1,UTC_TIMESTAMP(6));" +
                "INSERT INTO player_afk_state(player_id,stage_id,start_time,settled_at,rewards_json) " +
                $"VALUES({playerId},1,UTC_TIMESTAMP(6)-INTERVAL 11 MINUTE,UTC_TIMESTAMP(6)-INTERVAL 11 MINUTE,'{{}}')");
            builder.Database = database;
            DBService.Instance = new DBService();
            GM_EntityMgr.Instance = new GM_EntityMgr();
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(playerId, new Dictionary<int, long> { [10093] = 1 });
            online.uPlayer.playerInfo = new Player { id = playerId, baseLevel = 1, createTime = created };
            online.uOnlineTime = new OnlineTimeComponent(new IdSession(), now, Stopwatch.GetTimestamp());
            var tasks = GM_TaskMgr.Instance;
            void Check(long sweeps, long claims, long starts)
            {
                var rows = tasks.GetTasks(playerId, 2).ToDictionary(row => row.taskId, row => row.progress);
                Assert.Equal((sweeps, claims, starts), (rows[2401], rows[2501], rows[2801]));
                Assert.Equal(sweeps + claims + starts, online.uOnlineTime.Version);
            }

            static string Op() => Guid.NewGuid().ToString("N");
            var tower = GM_TowerMgr.Instance;
            var afk = GM_AFKMgr.Instance;
            var chapter = GM_ChapterMgr.Instance;
            string sweep = Op(), claim = Op(), start = Op();
            var preview = afk.GetInfo(playerId).State;
            Assert.Equal(20, preview.Rewards[10001]);
            Assert.Equal((int)Respones.TowerFloorLocked, tower.Start(playerId, 2, Op()).Status);
            Check(0, 0, 0);

            // Reject the task write after the gameplay mutation. Retrying the same operation must still work.
            await Execute("CREATE TRIGGER reject_tasks BEFORE INSERT ON player_task_progress FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rollback action'");
            Assert.NotEqual((int)Respones.OK, chapter.Sweep(playerId, 1, sweep).Status);
            Assert.NotEqual(Respones.OK, afk.Claim(playerId, preview.CycleId, claim).Status);
            Assert.NotEqual((int)Respones.OK, tower.Start(playerId, 1, start).Status);
            await Execute("DROP TRIGGER reject_tasks");
            Assert.Equal(1, await Scalar("SELECT quantity FROM player_item WHERE item_id=10093"));
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_item WHERE item_id=10001"));
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_battle"));
            Assert.Equal(preview.CycleId, afk.GetInfo(playerId).State.CycleId);
            Check(0, 0, 0);

            Assert.Equal((int)Respones.OK, chapter.Sweep(playerId, 1, sweep).Status);
            Assert.Equal((int)Respones.OK, chapter.Sweep(playerId, 1, sweep).Status);
            Assert.Equal((int)Respones.ChapterSweepTicketNotEnough, chapter.Sweep(playerId, 1, Op()).Status);
            Check(1, 0, 0);

            Assert.Equal(Respones.OK, afk.Claim(playerId, preview.CycleId, claim).Status);
            Assert.Equal(Respones.OK, afk.Claim(playerId, preview.CycleId, claim).Status);
            Assert.Equal(Respones.AFKCycleChanged, afk.Claim(playerId, preview.CycleId, Op()).Status);
            Assert.Equal(Respones.AFKNoRewards, afk.Claim(playerId, afk.GetInfo(playerId).State.CycleId, Op()).Status);
            Assert.Equal(25, await Scalar("SELECT quantity FROM player_item WHERE item_id=10001"));
            Check(1, 1, 0);

            var battle = tower.Start(playerId, 1, start);
            Assert.Equal((int)Respones.OK, battle.Status);
            Assert.Equal(battle.BattleId, tower.Start(playerId, 1, start).BattleId);
            Assert.Equal((int)Respones.EconomicOperationConflict, tower.Start(playerId, 2, start).Status);
            Check(1, 1, 1);
            Assert.Equal((int)Respones.OK, tower.Start(playerId, 1, Op()).Status);
            Check(1, 1, 2);
            tasks.InvalidateTaskComponent(playerId);
            Check(1, 1, 2);
        }
        finally
        {
            DBService.Instance = originalDb;
            GM_EntityMgr.Instance = originalEntities;
            AppContext.SetData("APP_CONFIG_FILE", previousConfig);
            ConfigurationManager.RefreshSection("appSettings");
            await Execute($"DROP DATABASE `{database}`");
        }
    }
}
