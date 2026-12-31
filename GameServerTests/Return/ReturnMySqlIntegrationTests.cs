using System.Text.RegularExpressions;
using Game;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Config;
using Game.Core.GM_Return;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests.Return;

public sealed class ReturnMySqlIntegrationTests
{
    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task LoginAppendsCyclesAndOnlyLatestClaimCanGrantOrReplay()
    {
        var config = GM_ConfigMgr.Instance;
        using var scope = config.Use(config.Build(() =>
        {
            Game.GameServer.BuildModuleConfigurations();
            config.Writable.ReturnRewards = [new ReturnItem(10001, 28)];
        }, null, publish: false, beforeCommit: null));

        var originalDb = DBService.Instance;
        var originalEntities = GM_EntityMgr.Instance;
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        string database = "return_test_" + Guid.NewGuid().ToString("N");
        const long id = 9_000_000_000_417;
        await using var db = await GachaMySqlTestEnvironment.OpenConnectionAsync(builder.ConnectionString);
        Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db, sql);
        Task<long> Scalar(string sql) => GachaMySqlTestEnvironment.ReadScalarAsync(db, sql);
        Task<long> Count(string condition = "1") =>
            Scalar($"SELECT COUNT(*) FROM player_return WHERE player_id={id} AND {condition}");
        Task<long> Balance() => Scalar($"SELECT quantity FROM player_item WHERE player_id={id} AND item_id=10001");
        Task Age(int version) => Execute($"UPDATE player_return SET last_login_at='2000-01-01' WHERE player_id={id} AND version={version}");

        await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{database}`");
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_item", "player_return" })
            {
                var create = Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` [(].*?[)] ENGINE=[^;]+;", RegexOptions.Singleline);
                Assert.True(create.Success, table);
                await Execute(create.Value);
            }
            builder.Database = database;
            DBService.Instance = new DBService();
            GM_EntityMgr.Instance = new GM_EntityMgr();
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            await Execute($"INSERT INTO player(id,accountId) VALUES({id},{id})");
            var manager = GM_ReturnMgr.Instance;
            Assert.False(manager.OnLogin(id).Pending);
            Assert.Equal(1, await Count("version=0 AND return_id=0 AND reward_json IS NULL"));

            // A failed append must leave the old login time eligible for the next attempt.
            await Age(0);
            await Execute("CREATE TRIGGER fail_cycle BEFORE INSERT ON player_return FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='forced return cycle failure'");
            Assert.False(manager.OnLogin(id).Pending);
            await Execute("DROP TRIGGER fail_cycle");
            Assert.Equal(1, await Count());
            var first = manager.OnLogin(id);
            Assert.True(first.StartedNow && first.Pending);
            Assert.True(first.ReturnId > 0);
            Assert.Equal(1, await Count($"version=1 AND return_id={first.ReturnId} AND is_claimed=0"));

            // Even another long absence must keep a pending cycle and touch only its login time.
            await Age(1);
            var resumed = manager.OnLogin(id);
            Assert.Equal(first.ReturnId, resumed.ReturnId);
            Assert.False(resumed.StartedNow);
            Assert.Equal(first.Rewards, resumed.Rewards);
            Assert.Equal(1, await Count("version=1 AND last_login_at>'2000-01-01'"));
            Assert.Equal(1, await Count("version=0 AND last_login_at='2000-01-01'"));

            string op = Guid.NewGuid().ToString("N");
            await Execute("CREATE TRIGGER fail_receipt BEFORE UPDATE ON player_return FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='forced return receipt failure'");
            Assert.Equal(Respones.SystemErr, manager.Claim(id, first.ReturnId, op).Status);
            await Execute("DROP TRIGGER fail_receipt");
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_item"));
            Assert.Equal(1, await Count("version=1 AND is_claimed=0 AND claimed_at IS NULL"));

            var claim = manager.Claim(id, first.ReturnId, op);
            Assert.Equal(Respones.OK, claim.Status);
            Assert.Equal(28, claim.Receipt.Rewards[10001]);
            var replay = manager.Claim(id, first.ReturnId, op);
            Assert.Equal(Respones.OK, replay.Status);
            Assert.Equal(claim.Receipt.Rewards, replay.Receipt.Rewards);
            string nextOp = Guid.NewGuid().ToString("N");
            Assert.Equal(Respones.ReturnUnavailable, manager.Claim(id, first.ReturnId, nextOp).Status);
            Assert.Equal(28, await Balance());

            await Age(1);
            var second = manager.OnLogin(id);
            Assert.True(second.StartedNow && second.Pending);
            Assert.NotEqual(first.ReturnId, second.ReturnId);
            Assert.Equal(1, await Count($"version=2 AND return_id={second.ReturnId} AND is_claimed=0"));
            Assert.Equal(Respones.ReturnUnavailable, manager.Claim(id, first.ReturnId, op).Status);
            Assert.Equal(Respones.ReturnUnavailable, manager.Claim(id, first.ReturnId, nextOp).Status);
            Assert.Equal(28, await Balance());
            var duplicates = await Task.WhenAll(
                Task.Run(() => manager.Claim(id, second.ReturnId, nextOp)),
                Task.Run(() => manager.Claim(id, second.ReturnId, nextOp)));
            Assert.All(duplicates, result => Assert.Equal(Respones.OK, result.Status));
            Assert.Equal(56, await Balance());
            Assert.False(manager.OnLogin(id).Pending);
            Assert.Equal(3, await Count());
            Assert.Equal(1, await Count("version=0 AND last_login_at='2000-01-01' AND reward_json IS NULL"));
            Assert.Equal(1, await Count($"version=1 AND return_id={first.ReturnId} AND last_login_at='2000-01-01' " +
                $"AND is_claimed=1 AND claimed_at IS NOT NULL AND JSON_UNQUOTE(JSON_EXTRACT(reward_json,'$.Receipt.OperationId'))='{op}'"));
            Assert.Equal(1, await Count("version=2 AND is_claimed=1 AND claimed_at IS NOT NULL " +
                $"AND JSON_UNQUOTE(JSON_EXTRACT(reward_json,'$.Receipt.OperationId'))='{nextOp}'"));
        }
        finally
        {
            DBService.Instance = originalDb;
            GM_EntityMgr.Instance = originalEntities;
            await Execute($"DROP DATABASE `{database}`");
        }
    }
}
