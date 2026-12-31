using System.Configuration;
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

    private static async Task WithResourceDatabase(Func<MySqlConnection, Task> verify)
    {
        string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
        string name = "resource_test_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var connection = new MySqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection, sql);
        var field = typeof(DBService).GetField("connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var old = field.GetValue(DBService.Instance);
        var previousConfig = AppContext.GetData("APP_CONFIG_FILE");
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
                "player_activity_point_reward_claim", "mailmessage", "mailrecord", "player_talent_operation", "player_item_recovery_record",
                "player_afk_claim_operation", "player_return", "player_gacha_operation", "player_character_starup_operation",
                "player_equipment_upgrade_record", "player_skill_upgrade_operation", "player_trap_operation" })
            {
                var definition = Regex.Match(schema, "CREATE TABLE IF NOT EXISTS `" + table + "` .*?\\) ENGINE=[^;]+;",
                    RegexOptions.Singleline);
                Assert.True(definition.Success, table);
                await Execute(definition.Value);
            }
            await verify(connection);
        }
        finally
        {
            field.SetValue(DBService.Instance, old);
            AppContext.SetData("APP_CONFIG_FILE", previousConfig);
            ConfigurationManager.RefreshSection("appSettings");
            await Execute($"DROP DATABASE {name}");
        }
    }

    [DatabaseFact, Trait("Category", "Database")]
    public Task IncomeUsesCommittedRewardsOnceAndReadsDoNotSettleInventory() =>
        WithResourceDatabase(async connection =>
        {
            Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection, sql);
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
                INSERT INTO player_chapter_sweep_operation(id,player_id,operation_id,stage_id,request_hash,result_status,response_json,created_at,completed_at,expires_at)
                    VALUES(1,31,'a',1,'h',1,@r,@t,@t,@t);
                INSERT INTO player_shop_purchase_record(id,player_id,operation_id,product_id,purchase_count,shop_type,pay_type,reward_json,purchased_at)
                    VALUES(1,31,'s',1,1,1,1,'{"10001":1}',@t);
                INSERT INTO player_gacha_record(id,batch_id,player_id,pool_id,character_id,fragment_item_id,fragment_num,created_at)
                    VALUES(1,1,31,1,1,10001,1,@t);
                INSERT INTO player_equipment_decompose_operation(player_id,operation_id,item_id,result_status,response_json,created_at,completed_at,expires_at)
                    VALUES(31,'d',1,0,'{"Rewards":[{"ItemId":10001,"Quantity":1}]}',@t,@t,@t);
                INSERT INTO player_item_use_operation(player_id,operation_id,item_id,response_json,created_at)
                    VALUES(31,'u',1,JSON_SET(@r,'$.Status',0),@t);
                INSERT INTO player_gem_operation(player_id,operation_id,operation_type,request_hash,result_status,response_json,created_at,completed_at,expires_at)
                    VALUES(31,'g',1,'h',0,'{"ResultGem":{"ItemId":10001}}',@t,@t,@t);
                INSERT INTO player_sign_in_record(player_id,record_type,sign_date,is_makeup,reward_snapshot_json,created_at)
                    VALUES(31,1,'2026-12-16',0,@r,@t),(31,1,'2026-12-14',1,@r,@t);
                INSERT INTO player_sign_in_operation(id,player_id,operation_id,operation_type,target_value,request_hash,result_status,response_json,created_at,completed_at)
                    VALUES(1,31,'c',2,1,'h',0,@r,@t,@t);
                INSERT INTO player_task_reward_claim(player_id,task_category,period_id,reward_kind,target_id,reward_snapshot_json,claimed_at,operation_id)
                    VALUES(31,1,1,1,1,@a,@t,'t');
                INSERT INTO player_activity_point_reward_claim(player_id,activity_type,activity_period_id,reward_id,point_item_id,required_points,reward_snapshot_json,claimed_at,operation_id)
                    VALUES(31,1,1,1,10099,1,@a,@t,'p');
                INSERT INTO mailmessage(toPlayerId,msgBody,sendTime,claim_snapshot_json)
                    VALUES(31,'',@s-123,JSON_ARRAY(JSON_OBJECT('ClaimedAt',@s,'Rewards',JSON_OBJECT('10001',1),'Remaining',JSON_OBJECT('10001',99)),
                        JSON_OBJECT('ClaimedAt',@s+86400,'Rewards',JSON_OBJECT('10001',99))));
                INSERT INTO player_talent_operation(player_id,operation_id,season_id,request_hash,result_status,response_json,created_at,completed_at,expires_at,item_changes_json)
                    VALUES(31,'tt',1,'h',0,@r,@t,@t,@t,@c);
                INSERT INTO player_item_recovery_record(player_id,recovery_type,item_changes_json,created_at)
                    VALUES(31,1,@c,@t),(31,2,@c,@t),(31,3,@c,@t),(31,1,@c,@t-INTERVAL 1 SECOND);
                """);
            var manager = new GM_PlayerAdminMgr();
            var day = new DateOnly(2026,12,16);
            var filter = new ResourceFilter(10001,"金",0,0,day,day, Direction: 1);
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
        });

    private static readonly DateOnly LedgerDay = new(2026, 12, 16);
    private static readonly ResourceFilter AllFlows = new(0, "", 0, 0, LedgerDay, LedgerDay);

    [DatabaseFact, Trait("Category", "Database")]
    public Task MainSchemaPreservesLegacyReturnReceiptsOnRepeatedUpgrade() =>
        WithResourceDatabase(async connection =>
        {
            Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection, sql);
            Task<long> Count(string condition) => GachaMySqlTestEnvironment.ReadScalarAsync(connection,
                $"SELECT COUNT(*) FROM player_return WHERE {condition}");
            // Simulate the original one-row-per-player shape inside the disposable database.
            await Execute("""
                ALTER TABLE player_return DROP PRIMARY KEY, ADD PRIMARY KEY(player_id), DROP COLUMN version;
                INSERT INTO player(id,accountId,createTime) VALUES (32,32,1),(33,33,1),(34,34,1);
                SET @t='2026-12-15 16:00:00';
                INSERT INTO player_return(player_id,last_login_at,return_id,return_at,is_claimed,claimed_at,reward_json)
                VALUES (32,@t,82,@t,1,@t,'{"Receipt":{"Rewards":{"10001":7}}}'),
                       (33,@t,0,NULL,0,NULL,NULL),
                       (34,@t,83,@t,0,NULL,'{"Items":[{"ItemId":10001,"Quantity":8}]}');
                """);
            string main = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            int start = main.IndexOf("CREATE TABLE IF NOT EXISTS `player_return`", StringComparison.Ordinal);
            int end = main.IndexOf("CREATE TABLE IF NOT EXISTS `player_afk_state`", start, StringComparison.Ordinal);
            string upgrade = main[start..end];
            await Execute(upgrade);
            await Execute("""
                INSERT INTO player_return(player_id,version,last_login_at,return_id,return_at,is_claimed,claimed_at,reward_json)
                VALUES(32,2,@t,84,@t,1,@t,'{"Receipt":{"Rewards":{"10001":9}}}');
                """);
            await Execute(upgrade);
            Assert.Equal(1, await Count("player_id=33 AND version=0 AND return_id=0 AND reward_json IS NULL"));
            Assert.Equal(1, await Count("player_id=34 AND version=1 AND return_id=83 AND is_claimed=0 AND claimed_at IS NULL"));
            Assert.Equal(1, await Count("player_id=32 AND version=1 AND return_id=82 AND is_claimed=1"));
            Assert.Equal(new[] { (20,10001,7L), (20,10001,9L) }, Flows(Ledger(AllFlows with { Source = 20 })));
        });

    [Fact]
    public void LedgerFilterAcceptsNewSourcesAndRejectsUnknownValues()
    {
        ResourceFilter Parse(int source, int direction) => ResourceFilter.Parse(
            JsonSerializer.Serialize(AllFlows with { Source = source, Direction = direction }), true);

        var sources = Enumerable.Range(1, 38);
        var old = ResourceFilter.Parse(JsonSerializer.Serialize(new { Start = LedgerDay, End = LedgerDay }), true);
        Assert.Equal(Enumerable.Range(1, 18), sources.Where(old.Includes));
        Assert.Equal(sources, sources.Where(Parse(0, 0).Includes));
        Assert.Equal(Enumerable.Range(1, 20), sources.Where(Parse(0, 1).Includes));
        Assert.Equal(Enumerable.Range(21, 15), sources.Where(Parse(0, 2).Includes));
        Assert.Equal(Enumerable.Range(36, 3), sources.Where(Parse(0, 3).Includes));
        Assert.Equal(new[] { 38 }, sources.Where(Parse(38, 3).Includes));
        Assert.Throws<InvalidResourceFilterException>(() => Parse(39, 0));
        Assert.Throws<InvalidResourceFilterException>(() => Parse(0, -1));
        Assert.Throws<InvalidResourceFilterException>(() => Parse(0, 4));
    }

    private static JsonElement Ledger(ResourceFilter filter) =>
        JsonSerializer.SerializeToElement(new GM_PlayerAdminMgr().GetPlayerIncome(
            32, filter, 1, ResourceFilter.Utc(LedgerDay.AddDays(1))), new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static IEnumerable<(int Source, int Item, long Quantity)> Flows(JsonElement page, string field = "rows") =>
        page.GetProperty(field).EnumerateArray()
            .Select(row => (row.GetProperty("source").GetInt32(), row.GetProperty("itemId").GetInt32(),
                row.GetProperty("quantity").GetInt64())).OrderBy(x => x);

    [DatabaseFact, Trait("Category", "Database")]
    public Task LedgerSeparatesActualGrantsCostsAndResetsWithSignedTotals() =>
        WithResourceDatabase(async connection =>
        {
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection, """
                SET @t='2026-12-15 16:00:00';
                SET @reward='{"Rewards":{"10001":3},"Overflow":{"10001":99},"GemInstances":[{"ItemId":10001}]}',
                    @receipt='{"Items":[{"ItemId":10001,"Quantity":102}],"Receipt":{"OperationId":"r1","Rewards":{"10001":3},"Overflow":{"10001":99}}}',
                    @cost='[{"ItemId":10001,"BeforeQuantity":12,"AfterQuantity":10}]',
                    @price='[{"ItemId":10001,"Quantity":2}]',
                    @reset='[{"ItemId":10099,"BeforeQuantity":5,"AfterQuantity":0}]',
                    @used='{"Status":0,"Rewards":[{"ItemId":10001,"Quantity":3}]}';
                INSERT INTO player(id,accountId,createTime) VALUES(32,32,1);
                INSERT INTO player_afk_claim_operation(id,player_id,operation_id,stage_id,request_hash,result_status,response_json,created_at,completed_at,expires_at)
                    VALUES(1,32,'afk',2,'h',1,@reward,@t,@t,@t),
                          (2,32,'overflow',2,'h',1,'{"Rewards":{},"Overflow":{"10001":99}}',@t,@t,@t);
                INSERT INTO player_return(player_id,version,return_id,last_login_at,return_at,claimed_at,is_claimed,reward_json)
                    VALUES(32,1,41,@t,@t-INTERVAL 1 DAY,@t,1,@receipt),
                          (32,2,42,@t,@t,@t,1,JSON_SET(@receipt,'$.Receipt.OperationId','r2')),
                          (32,3,43,@t,@t,NULL,0,'{"Items":[{"ItemId":10001,"Quantity":102}]}');
                INSERT INTO player_battle(battle_id,player_id,battle_type,stage_id,status,stamina_item_id,stamina_cost,item_changes_json,started_at,expires_at)
                    VALUES(1,32,1,5,0,10027,4,'[{"ItemId":10027,"BeforeQuantity":7,"AfterQuantity":3}]',@t,@t);
                INSERT INTO player_chapter_sweep_operation(id,player_id,operation_id,stage_id,request_hash,result_status,response_json,item_changes_json,created_at,completed_at,expires_at)
                    VALUES(1,32,'sweep',5,'h',1,@reward,'[{"ItemId":10093,"BeforeQuantity":5,"AfterQuantity":4}]',@t,@t,@t);
                INSERT INTO player_shop_purchase_record(id,player_id,operation_id,product_id,purchase_count,shop_type,pay_type,cost_item_id,cost_quantity,item_changes_json,reward_json,purchased_at)
                    VALUES(1,32,'shop',1,1,1,3,10001,2,@cost,'{"10001":3}',@t);
                INSERT INTO player_gacha_operation(id,player_id,operation_id,pool_id,draw_count,request_hash,result_status,response_json,created_at,completed_at,expires_at)
                    VALUES(1,32,'draw',1,10,'h',0,
                        '{"TicketItemId":10003,"UsedTicketCount":8,"TicketQuantity":0,"DiamondItemId":10002,"UsedDiamondCount":120,"DiamondQuantity":8}',@t,@t,@t);
                INSERT INTO player_character_starup_operation(id,player_id,operation_id,character_id,target_star,request_hash,result_status,did_upgrade,used_fragment_num,remaining_fragment_num,response_json,created_at,completed_at,expires_at)
                    VALUES(1,32,'star',1,2,'h',0,1,6,4,'{"PieceItemId":10005,"ConsumedPieceCount":6,"RemainingPieceQuantity":4}',@t,@t,@t);
                INSERT INTO player_equipment_upgrade_record(player_id,slot_type,previous_level,target_level,item_changes_json,created_at)
                    VALUES(32,1,1,2,@cost,@t),(32,1,2,3,@cost,@t);
                INSERT INTO player_equipment_decompose_operation(player_id,operation_id,item_id,result_status,response_json,item_changes_json,created_at,completed_at,expires_at)
                    VALUES(32,'decompose',0,0,@used,'[{"ItemId":20001,"BeforeQuantity":3,"AfterQuantity":1}]',@t,@t,@t);
                INSERT INTO player_item_use_operation(player_id,operation_id,item_id,response_json,item_changes_json,created_at)
                    VALUES(32,'use',10009,@used,'[{"ItemId":10009,"BeforeQuantity":1,"AfterQuantity":0}]',@t);
                INSERT INTO player_gem_operation(player_id,operation_id,operation_type,request_hash,result_status,response_json,item_changes_json,created_at,completed_at,expires_at)
                    VALUES(32,'gem',1,'h',0,'{"ResultGem":{"ItemId":3002}}',
                        '[{"ItemId":3001,"InstanceUid":123,"AffixId":12,"BeforeQuantity":1,"AfterQuantity":0}]',@t,@t,@t);
                INSERT INTO player_sign_in_record(player_id,record_type,sign_date,is_makeup,reward_snapshot_json,created_at)
                    VALUES(32,1,'2026-12-14',1,@reward,@t);
                INSERT INTO player_sign_in_operation(id,player_id,operation_id,operation_type,target_value,request_hash,result_status,response_json,item_changes_json,created_at,completed_at)
                    VALUES(1,32,'makeup',1,'2026-12-14','h',0,@reward,@cost,@t,@t);
                INSERT INTO player_talent_operation(player_id,operation_id,season_id,request_hash,result_status,response_json,item_changes_json,created_at,completed_at,expires_at)
                    VALUES(32,'allocate',1,'h',0,'{}',@cost,@t,@t,@t),
                          (32,'refund',1,'h',0,'{}','[{"ItemId":10001,"BeforeQuantity":10,"AfterQuantity":12}]',@t,@t,@t);
                INSERT INTO player_skill_upgrade_operation(player_id,operation_id,skill_id,expected_level,request_hash,result_status,response_json,cost_snapshot_json,item_changes_json,created_at,completed_at,expires_at)
                    VALUES(32,'skill',1,1,'h',1,'{}',@price,@cost,@t,@t,@t);
                INSERT INTO player_trap_operation(player_id,operation_id,trap_id,operation_type,expected_level,request_hash,result_status,response_json,cost_snapshot_json,item_changes_json,created_at,completed_at,expires_at)
                    VALUES(32,'unlock',1,1,0,'h',1,'{}',@price,@cost,@t,@t,@t),
                          (32,'upgrade',1,2,1,'h',1,'{}',@price,@cost,@t,@t,@t),
                          (32,'grid',7,3,0,'h',1,'{"Changed":true}',@price,@cost,@t,@t,@t),
                          (32,'opened',7,3,0,'h',1,'{"Changed":false}',NULL,NULL,@t,@t,@t);
                INSERT INTO player_item_recovery_record(player_id,recovery_type,item_changes_json,created_at)
                    VALUES(32,3,@reset,@t),(32,4,@reset,@t),(32,5,@reset,@t),(32,5,@reset,@t+INTERVAL 1 DAY);
                """);

            var all = Ledger(ResourceFilter.Parse(JsonSerializer.Serialize(AllFlows), true));
            Assert.True(all.GetProperty("ledger").GetBoolean());
            Assert.Equal(0, all.GetProperty("missing").GetInt32());
            var expected = new (int Source, int Item, long Quantity)[]
            {
                (3,10001,3), (5,10001,3), (7,10001,3), (8,10001,3), (9,3002,1), (11,10001,3),
                (16,10001,2), (19,10001,3), (20,10001,3), (20,10001,3),
                (21,10027,-4), (22,10093,-1), (23,10001,-2), (24,10002,-120), (24,10003,-8),
                (25,10005,-6), (26,10001,-2), (26,10001,-2), (27,20001,-2), (28,10009,-1),
                (29,3001,-1), (30,10001,-2), (31,10001,-2), (32,10001,-2), (33,10001,-2),
                (34,10001,-2), (35,10001,-2), (36,10099,-5), (37,10099,-5), (38,10099,-5)
            };
            Assert.Equal(expected.Length, all.GetProperty("total").GetInt32());
            Assert.Equal(expected, Flows(all));
            Assert.Equal(expected.GroupBy(x => (x.Source, x.Item))
                .Select(g => (g.Key.Source, g.Key.Item, g.Sum(x => x.Quantity))), Flows(all, "totals"));
            Assert.Equal(2, Assert.Single(all.GetProperty("totals").EnumerateArray(),
                row => row.GetProperty("source").GetInt32() == 26).GetProperty("count").GetInt32());

            var rows = all.GetProperty("rows").EnumerateArray().ToArray();
            void CheckBalances(int source, int item, long before, long after)
            {
                var row = Assert.Single(rows, x => x.GetProperty("source").GetInt32() == source && x.GetProperty("itemId").GetInt32() == item);
                Assert.Equal(before, row.GetProperty("before").GetInt64());
                Assert.Equal(after, row.GetProperty("after").GetInt64());
            }
            CheckBalances(21, 10027, 7, 3);
            CheckBalances(23, 10001, 12, 10);
            CheckBalances(24, 10002, 128, 8);
            CheckBalances(24, 10003, 8, 0);
            CheckBalances(25, 10005, 10, 4);
            CheckBalances(35, 10001, 12, 10);
            CheckBalances(37, 10099, 5, 0);
            var gem = Assert.Single(rows, row => row.GetProperty("source").GetInt32() == 29);
            Assert.Contains("123", gem.GetProperty("detail").GetString());
            Assert.Contains("InstanceUid", all.GetProperty("snapshots")[gem.GetProperty("snapshot").GetInt32()].GetString());
            Assert.Equal(expected.Where(x => x.Quantity > 0), Flows(Ledger(AllFlows with { Direction = 1 })));
            Assert.Equal(expected.Where(x => x.Source is >= 21 and <= 35), Flows(Ledger(AllFlows with { Direction = 2 })));
            Assert.Equal(expected.Where(x => x.Source >= 36), Flows(Ledger(AllFlows with { Direction = 3 })));
            Assert.Empty(Flows(Ledger(AllFlows with { Direction = 1, Source = 35 })));
            Assert.Equal(expected.Where(x => x.Source == 35), Flows(Ledger(AllFlows with { Direction = 2, Source = 35, ItemId = 10001 })));

            var oldJson = JsonSerializer.Serialize(new { ItemId = 0, Name = "", Type = 0, Source = 0, Start = LedgerDay, End = LedgerDay });
            Assert.Equal(expected.Where(x => x.Source <= 18), Flows(Ledger(ResourceFilter.Parse(oldJson, true))));
        });

    [DatabaseFact, Trait("Category", "Database")]
    public Task LedgerUsesRecordedLegacyCostsAndDoesNotGuessMissingItemsOrBalances() =>
        WithResourceDatabase(async connection =>
        {
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(connection, """
                SET @t='2026-12-15 16:00:00', @price='[{"ItemId":10001,"Quantity":8}]',
                    @reward='{"Rewards":{"10001":9}}', @cost='[{"ItemId":10001,"BeforeQuantity":12,"AfterQuantity":3}]';
                INSERT INTO player(id,accountId,createTime) VALUES(32,32,1);
                INSERT INTO player_item_use_operation(player_id,operation_id,item_id,response_json,item_changes_json,created_at)
                    VALUES(32,'denied',10009,JSON_SET(@reward,'$.Status',2),@cost,@t);
                INSERT INTO player_battle(battle_id,player_id,battle_type,stage_id,status,stamina_item_id,stamina_cost,started_at,expires_at)
                    VALUES(1,32,1,2,2,10027,4,@t,@t);
                INSERT INTO player_shop_purchase_record(id,player_id,operation_id,product_id,purchase_count,shop_type,pay_type,cost_item_id,cost_quantity,reward_json,purchased_at)
                    VALUES(1,32,'shop',1,1,1,3,10002,16,'{}',@t),(2,32,'free',2,1,1,1,0,0,'{}',@t);
                INSERT INTO player_skill_upgrade_operation(player_id,operation_id,skill_id,expected_level,request_hash,result_status,response_json,cost_snapshot_json,created_at,completed_at,expires_at)
                    VALUES(32,'skill',1,1,'h',1,'{}',@price,@t,@t,@t);
                INSERT INTO player_trap_operation(player_id,operation_id,trap_id,operation_type,expected_level,request_hash,result_status,response_json,cost_snapshot_json,created_at,completed_at,expires_at)
                    VALUES(32,'upgrade',1,2,1,'h',1,'{}',@price,@t,@t,@t),
                          (32,'not-enough',1,2,2,'h',-3,'{}',@price,@t,@t,@t);
                INSERT INTO player_gacha_operation(id,player_id,operation_id,pool_id,draw_count,request_hash,result_status,response_json,created_at,completed_at,expires_at)
                    VALUES(1,32,'legacy',1,1,'h',0,'{"UsedTicketCount":1,"UsedDiamondCount":0,"TicketQuantity":3}',@t,@t,@t),
                          (2,32,'failed',1,1,'h',2,'{"TicketItemId":10003,"UsedTicketCount":1,"TicketQuantity":3}',@t,@t,@t);
                INSERT INTO player_chapter_sweep_operation(id,player_id,operation_id,stage_id,request_hash,result_status,response_json,item_changes_json,created_at,completed_at,expires_at)
                    VALUES(1,32,'legacy',1,'h',1,'{"Rewards":{}}',NULL,@t,@t,@t),
                          (2,32,'failed',1,'h',-100,@reward,@cost,@t,@t,@t);
                INSERT INTO player_character_starup_operation(id,player_id,operation_id,character_id,target_star,request_hash,result_status,did_upgrade,response_json,created_at,completed_at,expires_at)
                    VALUES(1,32,'unchanged',1,2,'h',0,0,'{"PieceItemId":10005,"ConsumedPieceCount":6,"RemainingPieceQuantity":4}',@t,@t,@t);
                INSERT INTO player_afk_claim_operation(id,player_id,operation_id,stage_id,request_hash,result_status,response_json,created_at,completed_at,expires_at)
                    VALUES(1,32,'failed',2,'h',-100,@reward,@t,@t,@t);
                """);

            var all = Ledger(AllFlows);
            Assert.Equal(new (int, int, long)[] { (21,10027,-4), (23,10002,-16), (32,10001,-8), (34,10001,-8) }, Flows(all));
            Assert.All(all.GetProperty("rows").EnumerateArray(), row =>
            {
                Assert.Equal(JsonValueKind.Null, row.GetProperty("before").ValueKind);
                Assert.Equal(JsonValueKind.Null, row.GetProperty("after").ValueKind);
            });
            Assert.Equal(2, all.GetProperty("missing").GetInt32());
            Assert.Equal(1, Ledger(AllFlows with { Source = 22 }).GetProperty("missing").GetInt32());
            Assert.Equal(1, Ledger(AllFlows with { Source = 24 }).GetProperty("missing").GetInt32());
            Assert.Equal(0, Ledger(AllFlows with { Direction = 1 }).GetProperty("missing").GetInt32());
        });
}
