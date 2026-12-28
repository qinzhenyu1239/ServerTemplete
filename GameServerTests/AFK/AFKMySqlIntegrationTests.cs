using System.Text.RegularExpressions;
using Framework.Core.Concurrency;
using Game;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_AFK;
using Game.Core.GM_Config;
using Game.Datas.DBEntities;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests.AFK;

public sealed class AFKMySqlIntegrationTests
{
    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task UnlockAdvancePreviewAndClaim_AreDurableAtomicAndIdempotent()
    {
        var config = GM_ConfigMgr.Instance;
        using var scope = config.Use(config.Build(() =>
        {
            Game.GameServer.BuildModuleConfigurations();
            // Use distinct rates, and guarantee a wrapper so every run exercises the real drop resolver.
            config.Writable.AFK = AFKConfiguration.Build([new() { FeatureKey = "AFK", BaseLevel = "2" }],
                [
                    new() { Type = "1", StageID = "3", AFKRewardTime = "300", AFKReward = "10001,10,100|30001,1,100|30001,1,20|30001,1,40" },
                    new() { Type = "1", StageID = "4", AFKRewardTime = "300", AFKReward = "10001,20,100|10092,1,100" }
                ], [3, 4], itemId => config.Get<Game.Datas.Excels.Item>(itemId) != null);
        }, null, publish: false, beforeCommit: null));

        var originalDb = DBService.Instance;
        var originalEntities = GM_EntityMgr.Instance;
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        string database = "afk_test_" + Guid.NewGuid().ToString("N");
        long id = Random.Shared.NextInt64(9_000_000_000_000, 9_100_000_000_000);
        await using var db = await GachaMySqlTestEnvironment.OpenConnectionAsync(builder.ConnectionString);
        Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db, sql);
        Task<long> Scalar(string sql) => GachaMySqlTestEnvironment.ReadScalarAsync(db, sql);
        await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{database}`");
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_item", "player_chapter_progress", "player_afk_state", "player_afk_claim_operation" })
            {
                var create = Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` [(].*?[)] ENGINE=[^;]+;", RegexOptions.Singleline);
                Assert.True(create.Success, table);
                await Execute(create.Value);
            }
            builder.Database = database;
            DBService.Instance = new DBService();
            GM_EntityMgr.Instance = new GM_EntityMgr();
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            await Execute($"INSERT INTO player(id,accountId,baseLevel,mainStage) VALUES({id},{id},1,4);" +
                "INSERT INTO player_chapter_progress(player_id,stage_id,cleared_at) VALUES" +
                $"({id},3,UTC_TIMESTAMP(6)),({id},4,NULL),({id},10003,UTC_TIMESTAMP(6))");

            var manager = GM_AFKMgr.Instance;
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(id, new Dictionary<int, long>());
            online.uPlayer.playerInfo = new Player { id = id, accountId = id, baseLevel = 1, mainStage = 4 };
            Assert.Equal(Respones.LevelIsNotEnough, manager.GetInfo(id).Status);
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_afk_state"));

            DateTime start = GM_AFKMgr.Start(3, DateTime.UtcNow.AddMinutes(-22)).StartTime;
            AFKState advanced;
            using (var lease = PlayerOperationLock.Acquire(id))
            lock (lease.SyncRoot)
            using (var tx = DBService.Instance.GetGameInstance())
            {
                tx.Ado.BeginTran();
                tx.Ado.ExecuteCommand("UPDATE player SET baseLevel=2 WHERE id=@id", new { id });
                manager.OnLevelChangedLocked(tx, id, 1, 2, start);
                tx.Ado.CommitTran();
                online.uPlayer.playerInfo.baseLevel = 2;
                Assert.False(manager.StartOnLogin(id));
                Assert.Equal(3, online.uAFK.State.StageId);

                tx.Ado.BeginTran();
                tx.Ado.SqlQuery<int>("SELECT baseLevel FROM player WHERE id=@id FOR UPDATE", new { id });
                tx.Ado.ExecuteCommand("UPDATE player_chapter_progress SET cleared_at=@now WHERE player_id=@id AND stage_id=4",
                    new { id, now = start.AddMinutes(17) });
                advanced = manager.AdvanceChapterLocked(tx, id, 2, 4, start.AddMinutes(17));
                tx.Ado.CommitTran();
                GM_AFKMgr.SyncCommitted(id, advanced);
            }
            Assert.Equal(30, advanced.Rewards[10001]);
            Assert.InRange(advanced.Rewards[30001], 3, 9);
            Assert.Equal(start.AddMinutes(15), advanced.SettledAt);

            // With no online entity, the remaining two minutes carry over into the next chapter.
            GM_EntityMgr.Instance.RemovePlayer(id);
            var preview = manager.GetInfo(id);
            Assert.Equal(Respones.OK, preview.Status);
            var state = preview.State;
            Assert.Equal((4, start, start.AddMinutes(20)), (state.StageId, state.StartTime, state.SettledAt));
            Assert.Equal(50, state.Rewards[10001]);
            Assert.Equal(1, state.Rewards[10092]);
            Assert.Equal(advanced.Rewards[30001], state.Rewards[30001]);
            Assert.Equal(state.Rewards, manager.GetInfo(id).State.Rewards);
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_item"));

            // Fail after both the item grant and the timer reset. Neither may survive the rollback.
            string op = Guid.NewGuid().ToString("N");
            await Execute("CREATE TRIGGER fail_receipt BEFORE INSERT ON player_afk_claim_operation FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='forced AFK receipt failure'");
            Assert.Equal(Respones.SystemErr, manager.Claim(id, state.CycleId, op).Status);
            await Execute("DROP TRIGGER fail_receipt");
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_item"));
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_afk_claim_operation"));
            var retained = manager.GetInfo(id).State;
            Assert.Equal(state.CycleId, retained.CycleId);
            Assert.Equal(state.Rewards, retained.Rewards);

            var claim = manager.Claim(id, state.CycleId, op);
            Assert.Equal(Respones.OK, claim.Status);
            Assert.Equal(50, claim.Rewards[10001]);
            Assert.Equal(1, claim.Rewards[10092]);
            Assert.False(claim.Rewards.ContainsKey(30001));
            Assert.Contains(claim.Rewards.Keys, item => item is >= 10012 and <= 10025);
            var reset = manager.GetInfo(id).State;
            Assert.NotEqual(state.CycleId, reset.CycleId);
            Assert.Empty(reset.Rewards);
            var replay = manager.Claim(id, state.CycleId, op);
            Assert.Equal(Respones.OK, replay.Status);
            Assert.Equal(claim.Rewards, replay.Rewards);
            Assert.Equal(Respones.EconomicOperationConflict, manager.Claim(id, reset.CycleId, op).Status);
            Assert.Equal(Respones.AFKCycleChanged, manager.Claim(id, state.CycleId, Guid.NewGuid().ToString("N")).Status);
            Assert.Equal(reset.CycleId, manager.GetInfo(id).State.CycleId);
            Assert.Equal(1, await Scalar($"SELECT COUNT(*) FROM player_afk_claim_operation WHERE result_status={(int)Respones.OK}"));
            foreach (var (item, quantity) in claim.Rewards)
                Assert.Equal(quantity, await Scalar($"SELECT quantity FROM player_item WHERE player_id={id} AND item_id={item}"));
        }
        finally
        {
            DBService.Instance = originalDb;
            GM_EntityMgr.Instance = originalEntities;
            await Execute($"DROP DATABASE `{database}`");
        }
    }
}
