using System.Configuration;
using System.Reflection;
using Framework.Core.Concurrency;
using Framework.Core.Net;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Backpack;
using Game.Core.GM_BaseProgress;
using Game.Core.GM_Item;
using Game.Core.GM_MailMessage;
using Game.Core.GM_Shop;
using Game.Datas.DBEntities;
using Game.Datas.GMEntities;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests;

public sealed class CacheConsistencyTests : IDisposable
{
    private const long Id = 97832451;
    private readonly GM_PlayerEntity player;

    public CacheConsistencyTests()
    {
        GM_EntityMgr.Instance.Init();
        player = GachaMySqlTestEnvironment.AddOnlinePlayer(Id, new Dictionary<int, long> { [10001] = 1000 });
        player.uPlayer.playerInfo = new Player { id = Id, accountId = Id, baseLevel = 1 };
        player.uShop = new() { isLoaded = true, productStates = new() };
        player.uGem.isLoaded = true;
        player.uMail = new();
    }

    public void Dispose() => GM_EntityMgr.Instance.RemovePlayer(Id);

    [Fact]
    public void InvalidShopCacheAfterCommitDiscardsAllAffectedViews()
    {
        player.uShop.productStates = null;
        GM_ShopMgr.Instance.SynchronizePurchase(Id, new ItemGrantResult(), new Dictionary<int, long> { [10001] = 800 },
            new Player_shop_product_state { product_id = 1 });
        Assert.False(player.uShop.isLoaded);
        Assert.Null(player.uItem.quantities);
        Assert.False(player.uGem.isLoaded);
        Assert.Null(player.uMail);
    }

    [Fact]
    public void MailSnapshotFailurePreservesCommittedLevelAndForcesReload()
    {
        var result = new MailResult
        {
            Status = MailStatus.Success, BaseProgress = new BaseProgress(3, 12, 30, 10),
            ItemQuantities = new() { [10001] = 1200 }, Items = new[] { new MailData { Mail = null } }
        };
        GM_MailMsgMgr.Instance.Synchronize(Id, result);
        Assert.Equal(MailStatus.Success, result.Status);
        Assert.Equal(3, player.uPlayer.playerInfo.baseLevel);
        Assert.Equal(12, player.uPlayer.playerInfo.base_exp);
        Assert.Null(player.uItem.quantities);
        Assert.Null(player.uMail);
    }

    [Fact]
    public void CommittedGrantAppliesFinalProgressEvenWithoutLoadedInventory()
    {
        player.uItem = default;
        var grant = new ItemGrantResult { BaseProgress = new BaseProgress(4, 7, 40, 10) };
        GM_ItemMgr.Instance.SyncCommittedGrant(Id, grant, grant.Quantities);
        Assert.Equal(4, player.uPlayer.playerInfo.baseLevel);
        Assert.Equal(7, player.uPlayer.playerInfo.base_exp);
        Assert.Null(player.uItem.quantities);
    }

    [Fact]
    public void RebindReplacesInventoryAndInvalidatesPreviouslyUntrackedComponents()
    {
        player.uSkillUpgrade = new(new() { [1] = 3 });
        player.uTask = new() { KnownEmpty = true };
        player.uMonsterAtlas = [];
        player.uElementalReactionIds = [1, 5];
        player.uTrapLayout = new(1, [], []);
        var prepared = new GM_PlayerEntity { uPlayer = player.uPlayer };
        prepared.uItem.quantities = new() { [10001] = 800 };
        GM_EntityMgr.ResetForRebind(player, prepared);
        Assert.Equal(800, player.uItem.quantities[10001]);
        Assert.False(player.uShop.isLoaded);
        Assert.Null(player.uTask);
        Assert.Null(player.uMonsterAtlas);
        Assert.Null(player.uElementalReactionIds);
        Assert.Null(player.uTrapLayout);
        Assert.Null(player.uSkillUpgrade);
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task RebindWaitsForPlayerWriteAndLegacyBackpackPublishesOnlyConfirmedChanges()
    {
        string schema = "cache_test_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var db = new MySqlConnection(builder.ConnectionString);
        await db.OpenAsync();
        await Execute($"CREATE DATABASE `{schema}`");
        var field = typeof(DBService).GetField("connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var original = field.GetValue(DBService.Instance);
        var session = new IdSession();
        try
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, "sql/zombie_game.sql"))) root = root.Parent;
            string master = await File.ReadAllTextAsync(Path.Combine(root!.FullName, "sql/zombie_game.sql"));
            await Execute($"USE `{schema}`");
            foreach (string table in new[] { "player", "player_item", "player_character", "gamegoods" })
            {
                var create = System.Text.RegularExpressions.Regex.Match(master,
                    @"CREATE TABLE IF NOT EXISTS `" + table + @"`[\s\S]*?\) ENGINE=[^;]+;");
                Assert.True(create.Success, table);
                await Execute(create.Value);
            }
            typeof(GM_AccountEntityMgr).GetMethod("AttachAccount", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(GM_AccountEntityMgr.Instance, new object[] { new Account { uid = Id } });
            builder.Database = schema;
            field.SetValue(DBService.Instance, new ConnectionStringSettings("connGameDataStr", builder.ConnectionString));
            await Execute($"INSERT INTO player(id,accountId,name,avatarId,createTime,status) VALUES({Id},{Id},'cache',0,0,0)");
            await Execute($"INSERT INTO player_item(player_id,item_id,quantity) VALUES({Id},10001,1000)");
            using var lease = PlayerOperationLock.Acquire(Id);
            using var started = new ManualResetEventSlim();
            SessionMgr.Instance.BindAuthenticatedAccount(session, Id, Guid.NewGuid().ToString("N"));
            Task<bool> reconnect;
            lock (lease.SyncRoot)
            {
                reconnect = Task.Run(() =>
                {
                    started.Set();
                    return GM_EntityMgr.Instance.BindPlayerSession(session, Id, Id, 1);
                });
                Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
                Assert.False(((IAsyncResult)reconnect).AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(150)));
                using var write = new MySqlCommand($"UPDATE player_item SET quantity=800 WHERE player_id={Id}", db);
                Assert.Equal(1, write.ExecuteNonQuery());
            }
            Assert.True(await reconnect.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Same(session, player.uPlayer.s);
            Assert.Equal(800, player.uItem.quantities[10001]);

            GM_BaseProgressMgr.Instance.Init();
            using (var game = DBService.Instance.GetGameInstance())
            {
                game.Ado.BeginTran();
                game.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@id FOR UPDATE", new { id = Id }).Single();
                var locked = GM_ItemMgr.Instance.LockRewardQuantities(game, Id, new[] { 10002, 10001, 10002 });
                Assert.Equal(2, locked.Count);
                Assert.Equal(800, locked[10001]);
                Assert.Equal(0, locked[10002]);
                game.Ado.RollbackTran();
                Assert.Equal(0, game.Ado.SqlQuery<int>(
                    "SELECT COUNT(*) FROM player_item WHERE player_id=@id AND aggregate_item_id=10002", new { id = Id }).Single());
                Assert.Equal(800, player.uItem.quantities[10001]);

                game.Ado.BeginTran();
                var grant = GM_ItemMgr.Instance.GrantRewardsLocked(game, Id,
                    new Dictionary<int, long> { [GM_BaseProgressMgr.ExperienceItemId] = 101 });
                Assert.Equal(1, player.uPlayer.playerInfo.baseLevel);
                game.Ado.CommitTran();
                GM_ItemMgr.Instance.SyncCommittedGrant(Id, grant, grant.Quantities);
                Assert.Equal(3, player.uPlayer.playerInfo.baseLevel);
                Assert.Equal(1, player.uPlayer.playerInfo.base_exp);
                game.Ado.BeginTran();
                GM_BaseProgressMgr.Instance.GrantExperienceLocked(game, Id, 200);
                game.Ado.RollbackTran();
                Assert.Equal(3, player.uPlayer.playerInfo.baseLevel);
                Assert.Equal(3, game.Ado.SqlQuery<int>($"SELECT baseLevel FROM player WHERE id={Id}").Single());
            }

            var legacy = GM_BackpackMgr.Instance;
            Assert.True(legacy.UpdateGoodsWithTid(player, 30100, 5));
            Assert.True(legacy.UpdateGoodsWithTid(player, 30100, -2));
            Assert.False(legacy.UpdateGoodsWithTid(player, 30100, -4));
            Assert.Equal(3, legacy.GetBackpackData(player)[30000].Single().num);
            await Execute("UPDATE gamegoods SET num=10");
            Assert.False(legacy.UpdateGoodsWithTid(player, 30100, -1));
            Assert.Equal(10, legacy.GetBackpackData(player)[30000].Single().num);
            await Execute("DROP TABLE gamegoods");
            Assert.False(legacy.UpdateGoodsWithTid(player, 30100, 2));
            Assert.Null(player.uBackpack.packItems);
        }
        finally
        {
            SessionMgr.Instance.UnbindAuthenticatedAccount(session);
            field.SetValue(DBService.Instance, original);
            GM_AccountEntityMgr.Instance.Init();
            await Execute($"DROP DATABASE `{schema}`");
        }

        async Task Execute(string sql)
        {
            await using var command = new MySqlCommand(sql, db);
            await command.ExecuteNonQueryAsync();
        }
    }
}
