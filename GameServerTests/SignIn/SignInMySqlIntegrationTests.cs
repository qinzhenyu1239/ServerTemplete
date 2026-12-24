using System.Configuration;
using System.Globalization;
using System.Reflection;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_SignIn;
using Game.Datas.Excels;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests.SignIn;

public sealed class SignInMySqlIntegrationTests
{
    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task SignIn_IsAutomaticIdempotentAndMilestonesAreClaimedManually()
    {
        string database = "codex_signin_" + Guid.NewGuid().ToString("N");
        var rootBuilder = new MySqlConnectionStringBuilder(
            GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = new MySqlConnection(rootBuilder.ConnectionString);
        await admin.OpenAsync();
        await Execute(admin, $"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        rootBuilder.Database = database;

        FieldInfo connectionField = typeof(DBService).GetField(
            "connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object previousConnection = connectionField.GetValue(DBService.Instance)!;
        const long playerId = 940101;
        const long upgradingId = 940201;
        try
        {
            await using var db = new MySqlConnection(rootBuilder.ConnectionString);
            await db.OpenAsync();
            await Execute(db,
                "CREATE TABLE player(id BIGINT PRIMARY KEY,baseLevel INT NOT NULL DEFAULT 3);" +
                "CREATE TABLE player_item(id BIGINT NOT NULL AUTO_INCREMENT PRIMARY KEY," +
                "player_id BIGINT NOT NULL,item_id INT NOT NULL,quantity BIGINT NOT NULL DEFAULT 0," +
                "is_on_use BIT NOT NULL DEFAULT 0,aggregate_item_id INT GENERATED ALWAYS AS (item_id) STORED,UNIQUE KEY uk_player_item(player_id,aggregate_item_id));");
            await Execute(db, await File.ReadAllTextAsync(Path.Combine(
                AppContext.BaseDirectory, "sql/20261127_002_player_sign_in.sql")));
            await Execute(db, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,
                "sql/20261215_001_item_change_snapshots.sql")));
            await Execute(db,
                $"INSERT INTO player(id) VALUES({playerId});" +
                $"INSERT INTO player_item(player_id,item_id,quantity) VALUES" +
                $"({playerId},10001,0),({playerId},10092,100);");

            DateTime today = Convert.ToDateTime(await ScalarObject(db,
                "SELECT DATE(CONVERT_TZ(UTC_TIMESTAMP(),'+00:00','+08:00'))"));
            for (int index = 0; index < 5; index++)
            {
                DateTime oldDate = new DateTime(today.Year, today.Month, 1).AddDays(-1 - index);
                await Execute(db,
                    "INSERT INTO player_sign_in_record(player_id,record_type,sign_date,month_key,is_makeup," +
                    "counts_toward_lifetime,monthly_reward_claimed,created_at) VALUES" +
                    $"({playerId},1,'{oldDate:yyyy-MM-dd}','{oldDate:yyyyMM}',0,1,1,UTC_TIMESTAMP(6));");
            }

            GachaMySqlTestEnvironment.InitializeServerServices(rootBuilder.ConnectionString);
            Configure(today);
            ExcelUtils.GetConfigDatas<Item>(nameof(Item));

            await Execute(db, $"UPDATE player SET baseLevel=2 WHERE id={playerId}");
            var manager = GM_SignInMgr.Instance;
            Assert.Equal(SignInStatus.LevelLocked, manager.AutoSignIn(playerId).Status);
            Assert.Equal(SignInStatus.LevelLocked, manager.GetSnapshot(playerId, enter: true).Status);
            Assert.Equal(SignInStatus.LevelLocked, manager.MakeUp(new MakeUpSignInCommand
            {
                PlayerId = playerId, TargetDate = today.AddDays(-1), OperationId = Guid.NewGuid().ToString("N")
            }).Status);
            Assert.Equal(SignInStatus.LevelLocked, manager.ClaimMilestone(new ClaimTotalSignInCommand
            {
                PlayerId = playerId, MilestoneId = 1, OperationId = Guid.NewGuid().ToString("N")
            }).Status);
            Assert.Equal(5, await Scalar(db, $"SELECT COUNT(*) FROM player_sign_in_record WHERE player_id={playerId}"));
            Assert.Equal(0, await Scalar(db, $"SELECT quantity FROM player_item WHERE player_id={playerId} AND item_id=10001"));
            await Execute(db, $"UPDATE player SET baseLevel=3 WHERE id={playerId}");

            long[] newPlayers = Enumerable.Range(1, 24).Select(index => playerId + index).ToArray();
            await Execute(db, "INSERT INTO player(id) VALUES " +
                string.Join(",", newPlayers.Select(id => $"({id})")) + ";" +
                "INSERT INTO player_item(player_id,item_id,quantity) VALUES " +
                string.Join(",", newPlayers.Select(id => $"({id},10001,0)")));
            var start = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = newPlayers.Concat(new[] { playerId, playerId }).Select(async id =>
            {
                await start.Task;
                return (PlayerId: id, Result: GM_SignInMgr.Instance.AutoSignIn(id));
            }).ToArray();
            start.SetResult(true);
            var signIns = await Task.WhenAll(calls);
            Assert.All(signIns, signIn => Assert.Equal(SignInStatus.Success, signIn.Result.Status));
            Assert.Single(signIns.Where(signIn => signIn.PlayerId == playerId && signIn.Result.Created));
            Assert.Equal(10, await Scalar(db, "SELECT JSON_EXTRACT(reward_snapshot_json,'$.Rewards.\"10001\"') " +
                $"FROM player_sign_in_record WHERE player_id={playerId} AND sign_date='{today:yyyy-MM-dd}'"));
            Assert.All(signIns.Where(signIn => signIn.PlayerId != playerId),
                signIn => Assert.True(signIn.Result.Created));
            Assert.Equal(10, await Scalar(db,
                $"SELECT quantity FROM player_item WHERE player_id={playerId} AND item_id=10001"));
            Assert.Equal(1, await Scalar(db,
                $"SELECT COUNT(*) FROM player_sign_in_record WHERE player_id={playerId} AND sign_date='{today:yyyy-MM-dd}'"));
            Assert.Equal(newPlayers.Length, await Scalar(db,
                $"SELECT COUNT(*) FROM player_sign_in_record WHERE player_id>{playerId} AND sign_date='{today:yyyy-MM-dd}'"));
            Assert.Equal(newPlayers.Length, await Scalar(db,
                $"SELECT COUNT(*) FROM player_item WHERE player_id>{playerId} AND item_id=10001 AND quantity=10"));

            string invalidId = Guid.NewGuid().ToString("N");
            var invalid = new MakeUpSignInCommand
            {
                PlayerId = playerId,
                TargetDate = today,
                OperationId = invalidId
            };
            Assert.Equal(SignInStatus.DateNotEligible, GM_SignInMgr.Instance.MakeUp(invalid).Status);
            Assert.Equal(SignInStatus.DateNotEligible, GM_SignInMgr.Instance.MakeUp(invalid).Status);

            if (today.Day > 1)
            {
                Assert.Equal(0, await Scalar(db, "SELECT COUNT(item_changes_json) FROM player_sign_in_operation"));
                DateTime target = today.AddDays(-1);
                var insufficient = new MakeUpSignInCommand
                {
                    PlayerId = newPlayers[0],
                    TargetDate = target,
                    OperationId = Guid.NewGuid().ToString("N")
                };
                SignInOperationResult failed = GM_SignInMgr.Instance.MakeUp(insufficient);
                Assert.Equal(SignInStatus.CostNotEnough, failed.Status);
                Assert.Equal(10092, failed.MissingItemId);
                await Execute(db, "UPDATE player_item SET quantity=3 " +
                    $"WHERE player_id={newPlayers[0]} AND item_id=10092");
                SignInOperationResult retried = GM_SignInMgr.Instance.MakeUp(insufficient);
                Assert.Equal(SignInStatus.CostNotEnough, retried.Status);
                Assert.Equal(failed.MissingItemId, retried.MissingItemId);

                string makeUpId = Guid.NewGuid().ToString("N");
                var makeUp = new MakeUpSignInCommand
                {
                    PlayerId = playerId,
                    TargetDate = target,
                    OperationId = makeUpId
                };
                SignInOperationResult madeUp = GM_SignInMgr.Instance.MakeUp(makeUp);
                SignInOperationResult replay = GM_SignInMgr.Instance.MakeUp(makeUp);
                Assert.Equal(SignInStatus.Success, madeUp.Status);
                Assert.Equal(SignInStatus.Success, replay.Status);
                Assert.Equal(1, await Scalar(db, "SELECT COUNT(*) FROM player_sign_in_operation " +
                    $"WHERE operation_id='{makeUpId}' AND JSON_EXTRACT(item_changes_json,'$[0].ItemId')=10092 " +
                    "AND JSON_EXTRACT(item_changes_json,'$[0].Delta')=-3 " +
                    "AND JSON_EXTRACT(item_changes_json,'$[0].BeforeQuantity')=100 " +
                    "AND JSON_EXTRACT(item_changes_json,'$[0].AfterQuantity')=97"));
                Assert.Equal(20, await Scalar(db,
                    $"SELECT quantity FROM player_item WHERE player_id={playerId} AND item_id=10001"));
                Assert.Equal(97, await Scalar(db,
                    $"SELECT quantity FROM player_item WHERE player_id={playerId} AND item_id=10092"));
                Assert.Equal(1, await Scalar(db,
                    $"SELECT COUNT(*) FROM player_sign_in_record WHERE player_id={playerId} AND sign_date='{target:yyyy-MM-dd}'"));
                Assert.Equal(0, await Scalar(db,
                    $"SELECT claim_status FROM player_sign_in_milestone_claim WHERE player_id={playerId} AND milestone_id=1"));

                string claimId = Guid.NewGuid().ToString("N");
                var claim = new ClaimTotalSignInCommand
                {
                    PlayerId = playerId,
                    MilestoneId = 1,
                    OperationId = claimId
                };
                Assert.Equal(SignInStatus.Success, GM_SignInMgr.Instance.ClaimMilestone(claim).Status);
                Assert.Equal(SignInStatus.Success, GM_SignInMgr.Instance.ClaimMilestone(claim).Status);
                Assert.Equal(117, await Scalar(db,
                    $"SELECT quantity FROM player_item WHERE player_id={playerId} AND item_id=10092"));
                Assert.Equal(1, await Scalar(db,
                    $"SELECT claim_status FROM player_sign_in_milestone_claim WHERE player_id={playerId} AND milestone_id=1"));
                Assert.Equal(SignInStatus.MilestoneClaimed,
                    GM_SignInMgr.Instance.ClaimMilestone(new ClaimTotalSignInCommand
                    {
                        PlayerId = playerId,
                        MilestoneId = 1,
                        OperationId = Guid.NewGuid().ToString("N")
                    }).Status);
            }
            await Execute(db, $"INSERT INTO player(id,baseLevel) VALUES({upgradingId},2);" +
                $"INSERT INTO player_item(player_id,item_id,quantity) VALUES({upgradingId},10001,0)");
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(upgradingId, new Dictionary<int, long> { [10001] = 0 });
            online.uPlayer.playerInfo = new Game.Datas.DBEntities.Player { id = upgradingId, baseLevel = 2 };
            Assert.Equal(SignInStatus.LevelLocked, manager.AutoSignIn(upgradingId).Status);
            Assert.Equal(SignInStatus.LevelLocked, manager.GetSnapshot(upgradingId, enter: true).Status);
            await Execute(db, $"UPDATE player SET baseLevel=3 WHERE id={upgradingId}");
            online.uPlayer.playerInfo.baseLevel = 3;
            Assert.Equal(SignInStatus.Success, manager.GetSnapshot(upgradingId, enter: true).Status);
            Assert.Equal(SignInStatus.Success, manager.GetSnapshot(upgradingId, enter: true).Status);
            Assert.Equal(1, await Scalar(db, $"SELECT COUNT(*) FROM player_sign_in_record WHERE player_id={upgradingId}"));
            Assert.Equal(10, online.uItem.quantities[10001]);
            Assert.Equal(10, await Scalar(db, $"SELECT quantity FROM player_item WHERE player_id={upgradingId} AND item_id=10001"));
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(upgradingId);
            GM_EntityMgr.Instance.RemovePlayer(playerId);
            connectionField.SetValue(DBService.Instance, previousConnection);
            await Execute(admin, $"DROP DATABASE IF EXISTS `{database}`");
        }
    }

    private static void Configure(DateTime today)
    {
        int template = GM_SignInMgr.GetTemplateMonth(today.Year, today.Month);
        var days = new Dictionary<int, DailySignInDefinition>
        {
            [today.Day] = Daily(template, today.Day)
        };
        if (today.Day > 1) days[today.Day - 1] = Daily(template, today.Day - 1);
        GM_SignInMgr.Instance.Configure(
            new Dictionary<int, IReadOnlyDictionary<int, DailySignInDefinition>>
            {
                [template] = days
            },
            new Dictionary<int, TotalSignInDefinition>
            {
                [1] = new()
                {
                    ConfigId = 1,
                    TotalDays = 7,
                    PermanentId = 1,
                    Background = "test",
                    Rewards = new Dictionary<int, long> { [10092] = 20 }
                }
            });
    }

    private static DailySignInDefinition Daily(int template, int day) => new()
    {
        ConfigId = template * 100 + day,
        TemplateMonth = template,
        Day = day,
        Rewards = new Dictionary<int, long> { [10001] = 10 },
        MakeUpCostItemId = 10092,
        MakeUpCostQuantity = 3
    };

    private static async Task Execute(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<long> Scalar(MySqlConnection connection, string sql) =>
        Convert.ToInt64(await ScalarObject(connection, sql), CultureInfo.InvariantCulture);

    private static async Task<object> ScalarObject(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }
}
