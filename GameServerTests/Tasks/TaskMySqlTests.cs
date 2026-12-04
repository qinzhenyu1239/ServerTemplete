using System.Configuration;
using System.Reflection;
using System.Text.RegularExpressions;
using Game;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Task;
using Game.Datas.Messages;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests.Tasks;

[CollectionDefinition("Task database", DisableParallelization = true)]
public sealed class TaskDatabaseCollection { }

[Collection("Task database")]
public sealed class TaskMySqlTests
{
    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task BattleReplayAndRewardClaimsAreAtomic()
    {
        const long playerId = 51;
        const long battleId = 901;
        string database = "task_test_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString())
            { Database = "", AllowUserVariables = true, ConnectionTimeout = 5 };
        await using var admin = await GachaMySqlTestEnvironment.OpenConnectionAsync(builder.ConnectionString);
        var connectionField = typeof(DBService).GetField("connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object previous = connectionField.GetValue(DBService.Instance);
        object previousConfig = AppContext.GetData("APP_CONFIG_FILE");
        await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{database}`");
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_item", "player_battle", "player_battle_operation" })
            {
                string ddl = Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` \\(.*?;", RegexOptions.Singleline).Value;
                Assert.NotEmpty(ddl);
                await Execute(ddl);
            }
            var migrations = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "sql"), "20261203_*.sql").OrderBy(name => name);
            foreach (string migration in migrations) await Execute(await File.ReadAllTextAsync(migration));
            foreach (string migration in migrations) await Execute(await File.ReadAllTextAsync(migration));
            long created = DateTimeOffset.UtcNow.AddDays(-7).ToUnixTimeSeconds();
            await Execute($"INSERT INTO player(id,accountId,name,createTime) VALUES({playerId},1,'tasks',{created});" +
                $"INSERT INTO player_item(player_id,item_id,quantity) VALUES({playerId},10026,80);" +
                $"INSERT INTO player_battle(battle_id,player_id,battle_type,stage_id,status,battle_result,settled_at,expires_at) " +
                $"VALUES({battleId},{playerId},1,5,1,1,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6));");

            builder.Database = database;
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            var manager = GM_TaskMgr.Instance;
            manager.Init();
            var invalid = manager.ReportBattle(playerId, new ReqUpdateBattleTaskProgress
            {
                battleId = battleId,
                operationId = Guid.NewGuid().ToString("N"),
                taskProgress = new() { [1015] = 3, [1013] = 60 }
            });
            Assert.Equal((int)Respones.InvalidParams, invalid.status);
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_task_progress"));
            var report = new ReqUpdateBattleTaskProgress
            {
                battleId = battleId, operationId = Guid.NewGuid().ToString("N"),
                taskProgress = new()
                {
                    [1015] = 3,
                    [1016] = 2
                }
            };
            var first = manager.ReportBattle(playerId, report);
            Assert.Equal((int)Respones.OK, first.status);
            Assert.Contains(first.tasks, row => row.taskId == 1015 && row.progress == 3 && row.state == 3);
            Assert.Contains(first.tasks, row => row.taskId == 1016 && row.progress == 2);
            var replay = manager.ReportBattle(playerId, report);
            Assert.Equal(first.tasks.Select(row => row.taskId), replay.tasks.Select(row => row.taskId));
            Assert.Contains(replay.tasks, row => row.taskId == 1016 && row.progress == 2);
            report.operationId = Guid.NewGuid().ToString("N");
            report.taskProgress = new() { [1016] = 3 };
            var next = manager.ReportBattle(playerId, report);
            Assert.Equal((int)Respones.OK, next.status);
            Assert.Equal(5, Assert.Single(next.tasks).progress);
            Assert.Equal(5, Assert.Single(manager.ReportBattle(playerId, report).tasks).progress);
            report.taskProgress[1016] = 4;
            Assert.Equal((int)Respones.EconomicOperationConflict, manager.ReportBattle(playerId, report).status);
            Assert.Equal(5, await Scalar("SELECT progress FROM player_task_progress WHERE task_id=1016"));

            var activityClaim = new ReqClaimActivityReward
            { activityType = 1, periodId = 2, rewardId = 1, operationId = Guid.NewGuid().ToString("N") };
            long pointsBefore = await Balance(10026);
            await Execute("CREATE TRIGGER task_claim_failed BEFORE INSERT ON player_activity_point_reward_claim FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='task transaction test'");
            Assert.ThrowsAny<Exception>(() => manager.ClaimActivity(playerId, activityClaim));
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_activity_point_reward_claim"));
            Assert.Equal(0, await Scalar("SELECT COALESCE(SUM(quantity),0) FROM player_item WHERE item_id=10001"));
            await Execute("DROP TRIGGER task_claim_failed");

            var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
                manager.ClaimActivity(playerId, activityClaim))));
            Assert.All(results, result => Assert.Contains(result.Rewards, row => row.itemId == 10001 && row.quantity == 10000));
            Assert.Equal(1, await Scalar("SELECT COUNT(*) FROM player_activity_point_reward_claim"));
            Assert.Equal(10000, await Balance(10001));
            Assert.Equal(pointsBefore, await Balance(10026));
            var state = Assert.Single(manager.GetActivities(playerId, 1));
            Assert.Contains(state.rewards, row => row.rewardId == 1 && row.state == 4);

            var taskClaim = new ReqClaimTaskReward
            { category = 5, periodId = 2, taskId = 1015, operationId = Guid.NewGuid().ToString("N") };
            Assert.Contains(manager.ClaimTask(playerId, taskClaim).Rewards, reward => reward.itemId == 10026 && reward.quantity == 10);
            Assert.Contains(manager.ClaimTask(playerId, taskClaim).Rewards, reward => reward.itemId == 10026 && reward.quantity == 10);
            Assert.Equal(pointsBefore + 10, await Balance(10026));
            Assert.Equal(1, await Scalar("SELECT COUNT(*) FROM player_task_reward_claim"));
            Assert.Contains(manager.GetTasks(playerId, 5), task => task.taskId == 1015 && task.state == 4);

            var player = GachaMySqlTestEnvironment.AddOnlinePlayer(playerId, new Dictionary<int, long> { [10026] = pointsBefore + 10 });
            player.uPlayer.playerInfo = GM_AccountEntityMgr.Instance.GetPlayerById(playerId);
            Assert.Contains(manager.GetTasks(playerId, 5), task => task.taskId == 1016 && task.progress == 5);
            var cached = player.uTask;
            Assert.NotNull(cached);
            await Execute("UPDATE player_task_progress SET progress=6 WHERE task_id=1016;" +
                "UPDATE player_item SET quantity=37 WHERE item_id=10026;");
            var activity = Assert.Single(manager.GetActivities(playerId, 1));
            Assert.Contains(activity.tasks, task => task.taskId == 1016 && task.progress == 5);
            Assert.All(activity.rewards, reward => Assert.Equal(pointsBefore + 10, reward.points));
            Assert.Same(cached, player.uTask);
            manager.ApplyTaskProgress(playerId, new TaskProgressEvent(15, 1));
            Assert.Null(player.uTask);
            Assert.Contains(manager.GetTasks(playerId, 5), task => task.taskId == 1016 && task.progress == 7);
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(playerId);
            connectionField.SetValue(DBService.Instance, previous);
            AppContext.SetData("APP_CONFIG_FILE", previousConfig);
            ConfigurationManager.RefreshSection("appSettings");
            await Execute($"DROP DATABASE `{database}`");
        }

        Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(admin, sql);
        Task<long> Scalar(string sql) => GachaMySqlTestEnvironment.ReadScalarAsync(admin, sql);
        Task<long> Balance(int itemId) => Scalar($"SELECT quantity FROM player_item WHERE player_id={playerId} AND item_id={itemId}");
    }
}
