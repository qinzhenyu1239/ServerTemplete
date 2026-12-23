using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Game.Core.Db;
using Game.Core.Maintenance;
using Game.Core.EntityMgr;
using Game.Core.GM_Gem;
using Game.Core.GM_Item;
using Game.Datas.DBEntities;
using Game.Core.GM_PlayerAdmin;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests;

public class ResourceAdminTests
{
    private static string SnapshotMigration => File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
        "sql", "20261221_001_player_initial_items_snapshot.sql")).ReplaceLineEndings("\n");

    [Fact]
    public void InitialInventoryIsStoredOutsideThePlayerRow()
    {
        var schema = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "sql", "zombie_game.sql"))
            .ReplaceLineEndings("\n");
        var player = Regex.Match(schema, @"CREATE TABLE IF NOT EXISTS `player` \(.*?\) ENGINE=", RegexOptions.Singleline);
        Assert.True(player.Success);
        Assert.DoesNotContain("initial_items_json", player.Value);
        Assert.Null(typeof(Player).GetProperty("initial_items_json"));
        Assert.Contains(SnapshotMigration, schema);
        Assert.Equal(typeof(long), typeof(Player_initial_items_snapshot).GetProperty("player_id")!.PropertyType);
        Assert.Equal(typeof(string), typeof(Player_initial_items_snapshot).GetProperty("initial_items_json")!.PropertyType);
        Assert.Equal(typeof(long), typeof(Player_initial_items_snapshot).GetProperty("create_time")!.PropertyType);
    }

    [DatabaseFact, Trait("Category", "Database")]
    public async Task InitialInventoryMigrationPreservesConflictsAndCanResume()
    {
        var name = "snapshot_test_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var connection = new MySqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        async Task Execute(string sql) => await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection, sql);
        Task<long> Count(string sql) => GachaMySqlTestEnvironment.ReadScalarAsync(connection, sql);
        async Task Migrate()
        {
            // DELIMITER is a mysql client directive. Submit the routine as a single command.
            var parts = SnapshotMigration.Split(new[] { "DELIMITER //\n", "//\nDELIMITER ;\n" }, StringSplitOptions.None);
            Assert.Equal(3, parts.Length);
            foreach (string part in parts) await Execute(part);
        }
        await Execute($"CREATE DATABASE {name} CHARACTER SET utf8mb4");
        try
        {
            await connection.ChangeDatabaseAsync(name);
            await Execute("CREATE TABLE player (id BIGINT PRIMARY KEY, createTime BIGINT NOT NULL)");
            await Migrate();
            await Execute("""
                ALTER TABLE player ADD COLUMN initial_items_json LONGTEXT NULL;
                INSERT INTO player VALUES (1, 100, '{"Items":{}}'), (3, 101, NULL), (7, 0, '{"GemInstances":[]}');
                INSERT INTO player_initial_items_snapshot VALUES (1, '{"items":{}}', 100);
                """);
            var conflict = await Assert.ThrowsAsync<MySqlException>(Migrate);
            Assert.Equal("45000", conflict.SqlState);
            Assert.Equal(2, await Count("SELECT COUNT(initial_items_json) FROM player"));
            await Execute("DELETE FROM player_initial_items_snapshot WHERE player_id=1");
            await Migrate();
            await Migrate();
            Assert.Equal(0, await Count("SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=DATABASE() AND table_name='player' AND column_name='initial_items_json'"));
            Assert.Equal(3, await Count("SELECT COUNT(*) FROM player"));
            Assert.Equal(2, await Count("SELECT COUNT(*) FROM player_initial_items_snapshot"));
            Assert.Equal(1, await Count("""SELECT COUNT(*) FROM player_initial_items_snapshot WHERE player_id=1 AND create_time=100 AND BINARY initial_items_json='{"Items":{}}'"""));
            Assert.Equal(1, await Count("SELECT COUNT(*) FROM player_initial_items_snapshot WHERE player_id=7 AND create_time=0"));
        }
        finally
        {
            await Execute($"DROP DATABASE {name}");
        }
    }

    [Fact]
    public void MailAttachmentOptionsUseTheSameCatalogAsInventory()
    {
        var option = Assert.Single(GM_PlayerAdminMgr.GetItemOptions(), x => x.Id == 10001);
        Assert.True(GM_PlayerAdminMgr.HasItem(option.Id));
        Assert.Equal(GM_PlayerAdminMgr.FindItem(option.Id).name_cn, option.Name);
        var json = JsonSerializer.SerializeToElement(option);
        Assert.Equal(10001, json.GetProperty("Id").GetInt32());
        Assert.Equal(option.Name, json.GetProperty("Name").GetString());
    }

    [Fact]
    public void OnlinePreviewGroupsGemsAndDoesNotMutateCachedBalances()
    {
        var previous = GM_EntityMgr.Instance;
        var items = GM_ItemMgr.Instance;
        try
        {
            GM_EntityMgr.Instance = new GM_EntityMgr();
            GM_EntityMgr.Instance.Init();
            items.ConfigureStamina(new[]
            {
                new StaminaRecoveryConfiguration { ItemId = 10093, NaturalCap = 3, InventoryLimit = 9999 }
            });
            items.ConfigureActivityPoints(new Dictionary<int,int> { [10099] = 1 });
            var entity = GachaMySqlTestEnvironment.AddOnlinePlayer(4821, new Dictionary<int,long>
                { [10093] = 1, [10099] = 20 });
            entity.uPlayer.playerInfo = new Player { id = 4821 };
            entity.uItem.staminaStates = new() { [10093] = new StaminaSettlementState
                { Quantity = 1, SettledAtUtc = DateTime.UtcNow.AddDays(-2) } };
            entity.uItem.activityPointCycles = new() { [10099] = 1 };
            entity.uGem.isLoaded = true;
            entity.uGem.slots = new();
            entity.uGem.instances = new()
            {
                [42] = new GemInstanceSnapshot { ItemId = 3001, InstanceUid = 42, AffixId = 11, IsOnUse = true },
                [43] = new GemInstanceSnapshot { ItemId = 3001, InstanceUid = 43, AffixId = 19 }
            };
            var filter = new ResourceFilter(0, "", 0, 0, default, default);
            var manager = new GM_PlayerAdminMgr();
            for (int i = 0; i < 2; i++)
            {
                var rows = JsonSerializer.SerializeToElement(manager.GetPlayerResources(4821,filter,1)).GetProperty("rows");
                Assert.Equal(2, rows.GetArrayLength());
                Assert.Equal(2, rows[0].GetProperty("gems").GetArrayLength());
                Assert.Equal(2, rows[0].GetProperty("quantity").GetInt64());
                Assert.Equal(3, rows[1].GetProperty("quantity").GetInt64());
            }
            Assert.Equal(1, entity.uItem.quantities[10093]);
            Assert.Equal(20, entity.uItem.quantities[10099]);
        }
        finally
        {
            items.ConfigureStamina(null);
            items.ConfigureActivityPoints(new Dictionary<int,int>());
            GM_EntityMgr.Instance = previous;
        }
    }

    [DatabaseFact, Trait("Category", "Database")]
    public async Task IncomeUsesCommittedRewardsOnceAndReadsDoNotSettleInventory()
    {
        string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
        string name = "resource_test_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var connection = new MySqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        async Task Execute(string sql)
        {
            await using var command = new MySqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
        var field = typeof(DBService).GetField("connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var old = field.GetValue(DBService.Instance);
        await Execute($"CREATE DATABASE {name} CHARACTER SET utf8mb4");
        try
        {
            await connection.ChangeDatabaseAsync(name);
            builder.Database = name;
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            foreach (var table in new[] { "player", "player_initial_items_snapshot", "player_item", "player_gem_slot", "player_battle",
                "player_chapter_sweep_operation", "player_shop_purchase_record", "player_gacha_record",
                "player_equipment_decompose_operation", "player_item_use_operation", "player_gem_operation",
                "player_sign_in_record", "player_sign_in_operation", "player_task_reward_claim",
                "player_activity_point_reward_claim", "mailmessage", "mailrecord", "player_talent_operation", "player_item_recovery_record" })
            {
                await Execute(Regex.Match(schema, "CREATE TABLE IF NOT EXISTS `" + table + "` .*?\\) ENGINE=[^;]+;",
                    RegexOptions.Singleline).Value);
            }
            await Execute("""
                SET @t='2026-12-15 16:00:00'; SET @s=TIMESTAMPDIFF(SECOND,'1970-01-01',@t),
                    @r='{"Rewards":{"10001":1},"GemInstances":[{"ItemId":10001}]}',
                    @a='[{"itemId":10001,"quantity":1}]',
                    @c='[{"ItemId":10001,"BeforeQuantity":5,"AfterQuantity":6}]';
                INSERT INTO player(id,accountId,createTime) VALUES(31,31,@s);
                INSERT INTO player_initial_items_snapshot(player_id,create_time,initial_items_json)
                    VALUES(31,@s,'{"Items":{"10001":1},"GemInstances":[{"ItemId":3001},{"ItemId":3001}]}');
                INSERT INTO player_item(player_id,item_id,quantity) VALUES(31,10001,19);
                INSERT INTO player_battle(battle_id,player_id,battle_type,stage_id,status,reward_json,settled_at,expires_at)
                    VALUES(1,31,1,2,1,@r,@t,@t),(2,31,2,3,1,@r,@t,@t);
                INSERT INTO player_chapter_sweep_operation(id,player_id,operation_id,stage_id,request_hash,response_json,created_at,completed_at,expires_at)
                    VALUES(1,31,'a',1,'h',@r,@t,@t,@t);
                INSERT INTO player_shop_purchase_record(id,player_id,operation_id,product_id,purchase_count,shop_type,pay_type,reward_json,purchased_at)
                    VALUES(1,31,'s',1,1,1,1,'{"10001":1}',@t);
                INSERT INTO player_gacha_record(id,batch_id,player_id,pool_id,character_id,fragment_item_id,fragment_num,created_at)
                    VALUES(1,1,31,1,1,10001,1,@t);
                INSERT INTO player_equipment_decompose_operation(player_id,operation_id,item_id,response_json,created_at,expires_at)
                    VALUES(31,'d',1,'{"Rewards":[{"ItemId":10001,"Quantity":1}]}',@t,@t);
                INSERT INTO player_item_use_operation(player_id,operation_id,item_id,response_json,created_at)
                    VALUES(31,'u',1,@r,@t);
                INSERT INTO player_gem_operation(player_id,operation_id,operation_type,request_hash,response_json,created_at,expires_at)
                    VALUES(31,'g',1,'h','{"ResultGem":{"ItemId":10001}}',@t,@t);
                INSERT INTO player_sign_in_record(player_id,record_type,sign_date,is_makeup,reward_snapshot_json,created_at)
                    VALUES(31,1,'2026-12-16',0,@r,@t),(31,1,'2026-12-14',1,@r,@t);
                INSERT INTO player_sign_in_operation(id,player_id,operation_id,operation_type,target_value,request_hash,response_json,created_at,completed_at)
                    VALUES(1,31,'c',2,1,'h',@r,@t,@t);
                INSERT INTO player_task_reward_claim(player_id,task_category,period_id,reward_kind,target_id,reward_snapshot_json,claimed_at,operation_id)
                    VALUES(31,1,1,1,1,@a,@t,'t');
                INSERT INTO player_activity_point_reward_claim(player_id,activity_type,activity_period_id,reward_id,point_item_id,required_points,reward_snapshot_json,claimed_at,operation_id)
                    VALUES(31,1,1,1,10099,1,@a,@t,'p');
                INSERT INTO mailmessage(toPlayerId,msgBody,sendTime,claim_snapshot_json)
                    VALUES(31,'',@s-123,JSON_ARRAY(JSON_OBJECT('ClaimedAt',@s,'Rewards',JSON_OBJECT('10001',1),'Remaining',JSON_OBJECT('10001',99)),
                        JSON_OBJECT('ClaimedAt',@s+86400,'Rewards',JSON_OBJECT('10001',99))));
                INSERT INTO player_talent_operation(player_id,operation_id,season_id,request_hash,response_json,created_at,expires_at,item_changes_json)
                    VALUES(31,'tt',1,'h',@r,@t,@t,@c);
                INSERT INTO player_item_recovery_record(player_id,recovery_type,item_changes_json,created_at)
                    VALUES(31,1,@c,@t),(31,2,@c,@t),(31,3,@c,@t),(31,1,@c,@t-INTERVAL 1 SECOND);
                """);
            var manager = new GM_PlayerAdminMgr();
            var day = new DateOnly(2026,12,16);
            var filter = new ResourceFilter(10001,"金",0,0,day,day);
            JsonElement Query(ResourceFilter f, int page = 1) =>
                JsonSerializer.SerializeToElement(manager.GetPlayerIncome(31, f, page, ResourceFilter.Utc(day.AddDays(1))), new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var all = Query(filter);
            Assert.Equal(0, all.GetProperty("missing").GetInt32());
            Assert.Equal(Enumerable.Range(1,18), all.GetProperty("rows").EnumerateArray().Select(x=>x.GetProperty("source").GetInt32()));
            Assert.Equal(18, all.GetProperty("totals").EnumerateArray().Sum(x=>x.GetProperty("quantity").GetInt64()));
            Assert.Equal(2, Query(filter with { ItemId=3001, Name="", Source=1 }).GetProperty("rows")[0].GetProperty("quantity").GetInt64());
            Assert.Equal(0, Query(filter with { Name="没有这个道具" }).GetProperty("total").GetInt32());
            await Execute("INSERT INTO player_item_recovery_record(player_id,recovery_type,item_changes_json,created_at) " +
                "SELECT 31,1,@c,@t FROM information_schema.columns LIMIT 50");
            var next = Query(filter with { Source=17 }, 2);
            Assert.Equal(51,next.GetProperty("total").GetInt32());
            Assert.Equal(1,next.GetProperty("rows").GetArrayLength());
            Assert.Equal(51,next.GetProperty("totals")[0].GetProperty("quantity").GetInt64());
            var current = JsonSerializer.SerializeToElement(manager.GetPlayerResources(31,filter,1));
            Assert.Equal(19,current.GetProperty("rows")[0].GetProperty("quantity").GetInt64());
            Assert.Equal(1,await GachaMySqlTestEnvironment.ReadScalarAsync(connection,"SELECT COUNT(*) FROM player_item"));
            await Execute("""
                INSERT INTO mailmessage(toPlayerId,msgBody,sendTime,claimTime,claim_snapshot_json)
                    VALUES(31,'',@s-123,@s,'[{}]');
                INSERT INTO player_battle(battle_id,player_id,battle_type,stage_id,status,started_at,expires_at)
                    VALUES(3,31,1,1,0,@t,@t),(4,31,1,1,0,@t,@t+INTERVAL 100 DAY);
                """);
            using var db = DBService.Instance.GetGameInstance();
            var retention = new EconomicOperationCleanupService.SnapshotRetention();
            var deadline = ResourceFilter.Utc(day.AddDays(90));
            Assert.Equal(0, retention.Purge(db, deadline.AddSeconds(-1)));
            Assert.Equal(0, EconomicOperationCleanupService.PurgeResourceHistory(db, deadline.AddSeconds(-1)));
            Assert.Equal(6, retention.Purge(db, deadline));
            Assert.Equal(1, retention.Purge(db, deadline));
            Assert.Equal(4, EconomicOperationCleanupService.PurgeResourceHistory(db, deadline));
            Assert.Equal(0, retention.Purge(db, deadline));
            Assert.Equal(0, EconomicOperationCleanupService.PurgeResourceHistory(db, deadline));
            Assert.Equal(4, db.Ado.GetInt("SELECT battle_id FROM player_battle"));
            Assert.Equal(19, db.Ado.GetInt("SELECT quantity FROM player_item WHERE player_id=31"));
            Assert.Equal(0, db.Ado.GetInt("SELECT COUNT(*) FROM player_initial_items_snapshot WHERE player_id=31"));
            Assert.Equal(1, db.Ado.GetInt("SELECT COUNT(*) FROM player WHERE id=31"));
            Assert.Equal(1, Query(filter with { Source=1 }).GetProperty("missing").GetInt32());
            Assert.Equal(2, db.Ado.GetInt("SELECT COUNT(*) FROM player_sign_in_record WHERE reward_snapshot_json IS NULL"));
            Assert.Equal(1, db.Ado.GetInt("SELECT COUNT(*) FROM mailmessage WHERE claimTime=0 AND claim_snapshot_json IS NOT NULL"));
            Assert.Equal(1, db.Ado.GetInt("SELECT JSON_LENGTH(claim_snapshot_json) FROM mailmessage WHERE claimTime=0"));
            Assert.Equal(99, db.Ado.GetInt("SELECT JSON_EXTRACT(claim_snapshot_json,'$[0].Rewards.\"10001\"') FROM mailmessage WHERE claimTime=0"));
            Assert.Equal(1, db.Ado.GetInt("SELECT COUNT(*) FROM mailmessage WHERE claimTime>0 AND claim_snapshot_json IS NULL"));
            foreach (var table in new[] { "player_task_reward_claim", "player_activity_point_reward_claim" })
                Assert.Equal(1, db.Ado.GetInt($"SELECT COUNT(*) FROM {table} WHERE reward_snapshot_json='[]' AND operation_id IS NOT NULL"));
        }
        finally
        {
            field.SetValue(DBService.Instance, old);
            await Execute($"DROP DATABASE {name}");
        }
    }
}
