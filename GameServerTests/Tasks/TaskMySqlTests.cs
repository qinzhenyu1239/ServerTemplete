using Game.Core.GM_Chapter;
using Game.Core.GM_Config;
using Game.Core.GM_Equipment;
using Game.Core.GM_Gem;
using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Core.GM_Item;
using Game.Datas.Excels;
using Game.Datas.DBEntities;
using Game.Entries.Modules;
using System.Configuration;
using System.Reflection;
using System.Text.RegularExpressions;
using Game;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Task;
using Game.Core.GM_Trap;
using Game.Datas.Messages;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests.Tasks;

[CollectionDefinition("System.Threading.Tasks.Task database", DisableParallelization = true)]
public sealed class TaskDatabaseCollection { }

[Collection("System.Threading.Tasks.Task database")]
public sealed class TaskMySqlTests
{
    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task OnlineMinutesShareTheCallerTransactionAndRespectCyclesAndTargets()
    {
        using var scope = GM_ConfigMgr.Instance.Use(new ConfigSnapshot(1) { Tasks = OnlineTaskTests.Configuration() });
        string database = "task_online_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = await GachaMySqlTestEnvironment.OpenConnectionAsync(builder.ConnectionString);
        await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{database}`");
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player_task_progress", "player_task_reward_claim" })
            {
                string ddl = Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` \\(.*?;", RegexOptions.Singleline).Value;
                Assert.NotEmpty(ddl);
                await Execute(ddl);
            }
            builder.Database = database;
            using var db = DBService.Instance.CreateClient(builder.ConnectionString);
            var midnight = new DateTime(2026, 12, 29, 16, 0, 0, DateTimeKind.Utc);
            var start = midnight.AddSeconds(-95);
            var role = new Player { id = 54, createTime = new DateTimeOffset(start).ToUnixTimeSeconds(), baseLevel = 1 };
            int Settle(int from, int through, bool rollback = false)
            {
                db.Ado.BeginTran();
                var pending = GM_TaskMgr.Instance.ApplyOnlineTimeLocked(db, role, start,
                    start.AddSeconds(from), start.AddSeconds(through));
                if (rollback) db.Ado.RollbackTran();
                else db.Ado.CommitTran();
                return pending.Count;
            }

            Assert.Equal(5, Settle(0, 80, rollback: true));
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_task_progress"));
            Assert.Equal(0, Settle(0, 59));
            Assert.Equal(5, Settle(59, 80));
            Assert.Equal(4, Settle(80, 120));
            Assert.Equal(2, await Scalar("SELECT progress FROM player_task_progress WHERE task_id=2102"));
            Assert.Equal(1, Settle(120, 155));
            Assert.Equal(2, await Scalar("SELECT COUNT(DISTINCT cycle_start_at) FROM player_task_progress WHERE task_id=2002 AND progress=1"));
            Assert.Equal(4, Settle(155, 690));
            Assert.Equal(5, await Scalar("SELECT progress FROM player_task_progress WHERE task_id=2102 AND completed_at IS NOT NULL"));
            Assert.Equal(11, await Scalar("SELECT progress FROM player_task_progress WHERE task_id=1074"));
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_task_progress WHERE task_id=1015"));
        }
        finally
        {
            await Execute($"DROP DATABASE `{database}`");
        }

        Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(admin, sql);
        Task<long> Scalar(string sql) => GachaMySqlTestEnvironment.ReadScalarAsync(admin, sql);
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task LevelTasksCountDistinctIdsAndRejectInflatedProgress()
    {
        const long playerId = 53;
        var snapshot = new ConfigSnapshot(typeof(Item), new() { ["10001"] = new Item { id = 10001, type = 1 } })
        {
            Traps = new TrapConfiguration(new[] { 3, 2, 4 }.SelectMany((quality, i) =>
                Enumerable.Range(1, 7).Select(level => new Trap
                {
                    TrapID = (i + 1).ToString(), Level = level.ToString(), TrapLevel = quality.ToString()
                })))
        };
        using var config = GM_ConfigMgr.Instance.Use(snapshot);
        string database = "task_list_test_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = await GachaMySqlTestEnvironment.OpenConnectionAsync(builder.ConnectionString);
        var manager = GM_TaskMgr.Instance;
        const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        var connection = typeof(DBService).GetField("connGameDataStr", privateInstance)!;
        object previousConnection = connection.GetValue(DBService.Instance);
        object previousConfig = AppContext.GetData("APP_CONFIG_FILE");
        await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{database}`");
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_skill", "player_trap", "player_item",
                "player_battle_operation", "player_task_progress", "player_task_reward_claim" })
            {
                string ddl = Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` \\(.*?;", RegexOptions.Singleline).Value;
                Assert.NotEmpty(ddl);
                await Execute(ddl);
            }

            long created = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds();
            await Execute($"INSERT INTO player(id,accountId,name,baseLevel,createTime) VALUES({playerId},1,'wear',1,{created});");
            builder.Database = database;
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(playerId, new Dictionary<int, long>());
            online.uPlayer.playerInfo = new Player { id = playerId, baseLevel = 1, createTime = created };
            var session = new IdSession { playerId = playerId };
            online.uPlayer.s = session;
            int[] serverTypes = [1, 2, 3, 5, 6, 7, 8, 14, 30];
            snapshot.Tasks = TaskConfiguration.Build([], [], [], serverTypes.Append(11).Append(26).Select(type => new Mission
            {
                ID = type.ToString(), Type = "1", Task_Type = type.ToString(),
                task_value = type switch { 3 or 7 => "3,5", 6 => "3,2", 8 => "3,2,5", 11 => "3,3", _ => "5" },
                reward_item = "10001,1"
            }).ToArray());
            await Execute($"INSERT INTO player_skill(player_id,skill_id,level) VALUES({playerId},6001,5),({playerId},6085,4);" +
                $"INSERT INTO player_trap(player_id,trap_id,level) VALUES({playerId},1,5),({playerId},2,4);");
            long Progress(int type) => Assert.Single(TaskModule.Instance.GetTaskProgress(session,
                new ReqGetTaskProgress { category = 2, taskId = type }, playerId).tasks).progress;
            Task<long> Stored(int type) => GachaMySqlTestEnvironment.ReadScalarAsync(admin,
                $"SELECT progress FROM player_task_progress WHERE task_id={type}");
            Assert.Equal(1, Progress(1));
            foreach (int type in serverTypes)
                Assert.Equal((int)Respones.InvalidParams, manager.UpdateTaskProgress(playerId, new ReqUpdateTaskProgress
                { operationId = Guid.NewGuid().ToString("N"), taskProgress = new() { [type] = 1 } }).status);

            manager.ApplyTaskProgress(playerId, new TaskProgressEvent(2, 1), new TaskProgressEvent(6, 1, Variant: 2),
                new TaskProgressEvent(14, 1, SubjectId: 5), new TaskProgressEvent(30, 1));
            foreach (int type in new[] { 2, 6, 14, 30 }) Assert.Equal(1, await Stored(type));

            var kills = new ReqUpdateTaskProgress
            {
                operationId = Guid.NewGuid().ToString("N"), taskProgress = new() { [11] = 1, [26] = 1 }
            };
            Assert.Equal((int)Respones.OK, manager.UpdateTaskProgress(playerId, kills).status);
            Assert.Equal((int)Respones.OK, manager.UpdateTaskProgress(playerId, kills).status);
            Assert.Equal(1, await Stored(11));
            Assert.Equal(1, await Stored(26));
            Assert.Equal((int)Respones.OK, manager.UpdateTaskProgress(playerId, new ReqUpdateTaskProgress
            { operationId = Guid.NewGuid().ToString("N"), taskProgress = new() { [26] = 6 } }).status);
            Assert.Equal(1, await Stored(11));
            Assert.Equal(5, await Stored(26));

            foreach (var (type, table, first, second) in new[] { (3, "skill", 6001, 6085), (7, "trap", 1, 2) })
            {
                Assert.Equal(1, Progress(type));
                await Execute($"INSERT INTO player_task_progress(player_id,task_category,period_id,cycle_start_at,task_id,progress,updated_at) " +
                    $"VALUES({playerId},2,0,0,{type},3,UTC_TIMESTAMP(6))");
                manager.InvalidateTaskComponent(playerId);
                Assert.Equal(1, Progress(type));
                Assert.Throws<TaskRequestException>(() => manager.ClaimTask(playerId, new ReqClaimTaskReward
                    { category = 2, taskId = type, operationId = Guid.NewGuid().ToString("N") }));
                await Execute($"UPDATE player_{table} SET level=6 WHERE {table}_id={first}");
                manager.ApplyTaskProgress(playerId, new TaskProgressEvent(type, 1, 6, first));
                Assert.Equal(1, await Stored(type));
                await Execute($"UPDATE player_{table} SET level=5 WHERE {table}_id={second}");
                manager.ApplyTaskProgress(playerId, new TaskProgressEvent(type, 1, 5, second));
                Assert.Equal(2, await Stored(type));
            }

            // Traps 1 and 2 have reached level 5, but only trap 1 has the required quality.
            await Execute($"INSERT INTO player_trap(player_id,trap_id,level) VALUES({playerId},3,4)");
            online.uTrapLevels = null;
            Assert.Equal(1, Progress(8));
            await Execute($"INSERT INTO player_task_progress(player_id,task_category,period_id,cycle_start_at,task_id,progress,updated_at) " +
                $"VALUES({playerId},2,0,0,8,2,UTC_TIMESTAMP(6))");
            manager.InvalidateTaskComponent(playerId);
            Assert.Equal(1, Progress(8));
            ReqClaimTaskReward ClaimTrapTask() => new() { category = 2, taskId = 8, operationId = Guid.NewGuid().ToString("N") };
            Assert.Throws<TaskRequestException>(() => manager.ClaimTask(playerId, ClaimTrapTask()));
            await Execute($"UPDATE player_trap SET level=7 WHERE player_id={playerId} AND trap_id=1");
            manager.ApplyTaskProgress(playerId, new TaskProgressEvent(8, 1, Variant: 3, SubjectId: 1, Level: 7));
            Assert.Equal(1, await Stored(8));
            await Execute($"UPDATE player_trap SET level=5 WHERE player_id={playerId} AND trap_id=3");
            manager.ApplyTaskProgress(playerId, new TaskProgressEvent(8, 1, Variant: 4, SubjectId: 3, Level: 5));
            Assert.Equal(2, await Stored(8)); // Quality 4 also qualifies for quality 3.
            online.uTrapLevels = null;
            Assert.Equal(2, Progress(8));
            Assert.Equal(1, Assert.Single(manager.ClaimTask(playerId, ClaimTrapTask()).Rewards).quantity);

            var bases = Game.Core.GM_BaseProgress.GM_BaseProgressMgr.Instance;
            bases.Configure([new LevelRole { ID = "1", Exp = "50" }, new LevelRole { ID = "2", Exp = "50" },
                new LevelRole { ID = "3", Exp = "0" }]);
            using (var db = DBService.Instance.GetGameInstance())
            {
                db.Ado.BeginTran();
                var next = bases.GrantExperienceLocked(db, playerId, 101);
                db.Ado.CommitTran();
                Game.Core.GM_BaseProgress.GM_BaseProgressMgr.SyncCommitted(playerId, next);
                Assert.Equal(3, await Stored(1));
                Assert.Equal(3, Progress(1));
            }
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(playerId);
            connection.SetValue(DBService.Instance, previousConnection);
            AppContext.SetData("APP_CONFIG_FILE", previousConfig);
            ConfigurationManager.RefreshSection("appSettings");
            await Execute($"DROP DATABASE `{database}`");
        }

        Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(admin, sql);
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task WearTasksCountCommittedChangesOnce()
    {
        const long playerId = 53;
        string database = "task_list_test_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = await GachaMySqlTestEnvironment.OpenConnectionAsync(builder.ConnectionString);
        var manager = GM_TaskMgr.Instance;
        const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        var connection = typeof(DBService).GetField("connGameDataStr", privateInstance)!;
        var configuration = typeof(GM_TaskMgr).GetProperty("configuration", privateInstance)!;
        object previousConnection = connection.GetValue(DBService.Instance);
        object previousTasks = configuration.GetValue(manager);
        object previousConfig = AppContext.GetData("APP_CONFIG_FILE");
        await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{database}`");
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_item", "player_equipment_slot", "player_gem_slot",
                "player_gem_operation", "player_battle_operation", "player_task_progress", "player_task_reward_claim", "player_activity_point_reward_claim" })
            {
                string ddl = Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` \\(.*?;", RegexOptions.Singleline).Value;
                Assert.NotEmpty(ddl);
                await Execute(ddl);
            }

            long created = DateTimeOffset.UtcNow.AddDays(-1).ToUnixTimeSeconds();
            await Execute($"INSERT INTO player(id,accountId,name,baseLevel,createTime) VALUES({playerId},1,'wear',1,{created});" +
                "INSERT INTO player_item(id,player_id,item_id,affix_id,quantity) VALUES " +
                $"(1,{playerId},2001,NULL,1),(2,{playerId},2002,NULL,1)," +
                $"(3,{playerId},3001,1,1),(4,{playerId},3001,2,1),(5,{playerId},3001,3,1);");
            builder.Database = database;
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            manager.Init();
            GM_GemMgr.Instance.Configure(ExcelUtils.GetConfigDatas<Item>(nameof(Item)),
                ExcelUtils.GetConfigDatas<GemID>(nameof(GemID)));
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(playerId, new Dictionary<int, long>());
            online.uPlayer.playerInfo = new Player { id = playerId, baseLevel = 1, createTime = created };
            var session = new IdSession { playerId = playerId };
            online.uPlayer.s = session;
            long Progress(int id) => Assert.Single(TaskModule.Instance.GetTaskProgress(session,
                new ReqGetTaskProgress { category = 5, taskId = id }, playerId).tasks).progress;
            EquipmentStatus Wear(int item) => GM_EquipmentMgr.Instance.SetEquipment(playerId, 1,
                item == 0 ? null : new EquipmentDefinition { ItemId = item, SlotType = 1 }).Status;
            GemStatus Socket(long uid, string operation = null) => GM_GemMgr.Instance.SetSlot(new GemSlotCommand
            {
                PlayerId = playerId, EquipType = 1, SlotIndex = 0, InstanceUid = uid,
                OperationId = operation ?? Guid.NewGuid().ToString("N")
            }).Status;

            foreach (int id in new[] { 2004, 2005 })
            {
                Assert.Equal((int)Respones.InvalidParams, manager.UpdateTaskProgress(playerId,
                    new ReqUpdateTaskProgress { operationId = Guid.NewGuid().ToString("N"),
                        taskProgress = new() { [id] = 1 } }).status);
                Assert.Equal(0, Progress(id));
            }
            await Execute("CREATE TRIGGER reject_progress BEFORE INSERT ON player_task_progress FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rollback wear'");
            Assert.Equal(EquipmentStatus.Failed, Wear(2001));
            Assert.Equal(GemStatus.Failed, Socket(3));
            await Execute("DROP TRIGGER reject_progress");
            Assert.Equal(EquipmentStatus.ItemNotOwned, Wear(9999));
            Assert.Equal(EquipmentStatus.Success, Wear(2001));
            Assert.Equal(1, Progress(2004));
            Assert.Equal(EquipmentStatus.Success, Wear(2001));
            Assert.Equal(EquipmentStatus.Success, Wear(0));
            Assert.Equal(1, Progress(2004));
            Assert.Equal(EquipmentStatus.Success, Wear(2001));
            Assert.Equal(2, Progress(2004));
            Assert.Equal(EquipmentStatus.Success, Wear(2002));
            Assert.Equal(2, Progress(2004));
            Assert.Equal(0, Progress(2005));

            string operation = Guid.NewGuid().ToString("N");
            Assert.Equal(GemStatus.NotOwned, Socket(9999));
            Assert.Equal(GemStatus.Success, Socket(3, operation));
            Assert.Equal(1, Progress(2005));
            Assert.Equal(GemStatus.Success, Socket(3, operation));
            Assert.Equal(GemStatus.Success, Socket(3));
            Assert.Equal(GemStatus.Success, Socket(0));
            Assert.Equal(1, Progress(2005));
            Assert.Equal(GemStatus.Success, Socket(4));
            Assert.Equal(2, Progress(2005));
            Assert.Equal(GemStatus.Success, Socket(5));
            Assert.Equal(3, Progress(2005));
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(playerId);
            configuration.SetValue(manager, previousTasks);
            connection.SetValue(DBService.Instance, previousConnection);
            AppContext.SetData("APP_CONFIG_FILE", previousConfig);
            ConfigurationManager.RefreshSection("appSettings");
            await Execute($"DROP DATABASE `{database}`");
        }

        Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(admin, sql);
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task TaskListBatchesCurrentScopesAndDefersActivityClaims()
    {
        const long playerId = 52;
        string database = "task_list_test_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = await GachaMySqlTestEnvironment.OpenConnectionAsync(builder.ConnectionString);
        var manager = GM_TaskMgr.Instance;
        const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        var connection = typeof(DBService).GetField("connGameDataStr", privateInstance)!;
        var configuration = typeof(GM_TaskMgr).GetProperty("configuration", privateInstance)!;
        object previousConnection = connection.GetValue(DBService.Instance);
        object previousTasks = configuration.GetValue(manager);
        object previousConfig = AppContext.GetData("APP_CONFIG_FILE");
        await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{database}`");
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_item", "player_item_recovery_record", "player_task_progress", "player_task_reward_claim", "player_activity_point_reward_claim" })
            {
                string ddl = Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` \\(.*?;", RegexOptions.Singleline).Value;
                Assert.NotEmpty(ddl);
                await Execute(ddl);
            }

            TaskConfiguration config = TaskTestConfiguration.Stamina();
            var reward = config.Activities.Single().Rewards.Single();
            long cycle = TaskConfiguration.CycleStart(1, DateTime.UtcNow);
            long created = DateTimeOffset.UtcNow.AddDays(-7).ToUnixTimeSeconds();
            await Execute($"INSERT INTO player(id,accountId,name,createTime) VALUES({playerId},1,'task-list',{created});" +
                "INSERT INTO player_task_progress(player_id,task_category,period_id,cycle_start_at,task_id,progress,updated_at) VALUES " +
                $"({playerId},5,3,{cycle - 86400},1013,59,UTC_TIMESTAMP(6)),({playerId},5,3,{cycle},1013,7,UTC_TIMESTAMP(6));" +
                "INSERT INTO player_task_reward_claim(player_id,task_category,period_id,cycle_start_at,reward_kind,target_id,reward_snapshot_json,claimed_at) VALUES " +
                $"({playerId},5,3,{cycle - 86400},1,1013,'[]',UTC_TIMESTAMP(6));" +
                "INSERT INTO player_activity_point_reward_claim(player_id,activity_type,activity_period_id,cycle_start_at,reward_id,point_item_id,required_points,reward_snapshot_json,claimed_at) VALUES " +
                $"({playerId},2,3,{cycle},{reward.Id},{reward.ItemId},{reward.Threshold},'[]',UTC_TIMESTAMP(6));");
            builder.Database = database;
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            configuration.SetValue(manager, config);
            GM_ItemMgr.Instance.ConfigureActivityPoints(new Dictionary<int, int> { [10099] = 1 });
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(playerId, new Dictionary<int, long>());
            online.uPlayer.playerInfo = new Player { id = playerId, baseLevel = 1, createTime = created };
            var session = new IdSession { playerId = playerId };
            online.uPlayer.s = session;
            var request = new ReqGetTaskProgress { category = 5, taskId = 1013 };
            ResGetTaskProgress Read() => TaskModule.Instance.GetTaskProgress(session, request, playerId);

            var task = Assert.Single(Read().tasks);
            Assert.Equal(7, task.progress);
            Assert.Equal(2, task.state);
            Assert.Equal(cycle, task.cycleStartAt);
            var cached = online.uTask;
            Assert.Equal(2, cached.Periods.Length);
            Assert.Null(cached.ActivityClaims);

            object liveConnection = connection.GetValue(DBService.Instance);
            connection.SetValue(DBService.Instance, null);
            Assert.Equal(7, Assert.Single(Read().tasks).progress);
            Assert.Same(cached, online.uTask);
            connection.SetValue(DBService.Instance, liveConnection);

            manager.ApplyTaskProgress(playerId, new TaskProgressEvent(20, 4));
            Assert.Null(online.uTask);
            Assert.Equal(11, Assert.Single(Read().tasks).progress);
            cached = online.uTask;
            Assert.Null(cached.ActivityClaims);
            var activity = Assert.Single(manager.GetActivities(playerId, 2, activityId: 3));
            Assert.Equal(4, Assert.Single(activity.rewards).state);
            Assert.Equal(0, Assert.Single(activity.rewards).points);
            Assert.Equal(0, await GachaMySqlTestEnvironment.ReadScalarAsync(admin, "SELECT COUNT(*) FROM player_item"));
            Assert.Same(cached, online.uTask);

            // A full online refresh loads current activity claims in the same snapshot.
            manager.InvalidateTaskComponent(playerId);
            Assert.Contains(manager.GetTasks(playerId, 0), row => row.taskId == 1013 && row.progress == 11);
            var full = online.uTask;
            Assert.Contains((2, 3L, cycle, reward.Id), full.ActivityClaims);
            connection.SetValue(DBService.Instance, null);
            Assert.Equal(4, Assert.Single(Assert.Single(manager.GetActivities(playerId, 2, 3)).rewards).state);
            Assert.Same(full, online.uTask);
            connection.SetValue(DBService.Instance, liveConnection);

            manager.ApplyTaskProgress(playerId, new TaskProgressEvent(20, 60));
            var claim = new ReqClaimTaskReward
            {
                category = 5, periodId = 3, cycleStartAt = cycle, taskId = 1013,
                operationId = Guid.NewGuid().ToString("N")
            };
            await Execute("CREATE TRIGGER reject_claim BEFORE INSERT ON player_task_reward_claim FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rollback activity points'");
            Assert.ThrowsAny<Exception>(() => manager.ClaimTask(playerId, claim));
            Assert.Equal(0, await GachaMySqlTestEnvironment.ReadScalarAsync(admin, "SELECT COUNT(*) FROM player_item"));
            Assert.Equal(0, GM_ItemMgr.Instance.GetQuantity(playerId, 10099));
            await Execute("DROP TRIGGER reject_claim");
            manager.ClaimTask(playerId, claim);
            manager.ClaimTask(playerId, claim);
            Assert.Equal(10, await GachaMySqlTestEnvironment.ReadScalarAsync(admin,
                "SELECT quantity FROM player_item WHERE item_id=10099 AND stamina_settled_at IS NOT NULL"));
            Assert.Equal(10, Assert.Single(Assert.Single(manager.GetActivities(playerId, 2, 3)).rewards).points);
            var afterClaim = online.uTask;
            Assert.NotNull(afterClaim.ActivityClaims);
            Assert.Contains((5, 3L, cycle, 1013), afterClaim.TaskClaims);
            Assert.Contains((5, 3L, cycle, 1013), afterClaim.Progress.Keys);
            connection.SetValue(DBService.Instance, null);
            Assert.Single(Read().tasks);
            Assert.Same(afterClaim, online.uTask);
            Assert.Equal(10, GM_ItemMgr.Instance.GetQuantity(playerId, 10099));
            Assert.Equal(0, GM_ItemMgr.Instance.GetQuantitiesLocked(playerId, new[] { 10099 },
                DateTime.UtcNow.AddDays(1))[10099]);
            connection.SetValue(DBService.Instance, liveConnection);

            // The first live read persists the reset. A preview above must not touch storage.
            await Execute("UPDATE player_item SET stamina_settled_at=UTC_TIMESTAMP(6)-INTERVAL 2 DAY WHERE item_id=10099;" +
                "DELETE FROM player_task_reward_claim WHERE target_id=1013");
            online.uItem = default;
            manager.InvalidateTaskComponent(playerId);
            Assert.Equal(0, Assert.Single(Assert.Single(manager.GetActivities(playerId, 2, 3)).rewards).points);
            Assert.Equal(0, await GachaMySqlTestEnvironment.ReadScalarAsync(admin,
                "SELECT quantity FROM player_item WHERE item_id=10099"));
            Assert.Equal(1, await GachaMySqlTestEnvironment.ReadScalarAsync(admin,
                "SELECT COUNT(*) FROM player_item_recovery_record WHERE recovery_type=3 AND JSON_EXTRACT(item_changes_json,'$[0].Delta')=-10"));
            claim.operationId = Guid.NewGuid().ToString("N");
            manager.ClaimTask(playerId, claim);
            Assert.Equal(10, GM_ItemMgr.Instance.GetQuantity(playerId, 10099));
            Assert.Equal(10, await GachaMySqlTestEnvironment.ReadScalarAsync(admin,
                "SELECT quantity FROM player_item WHERE item_id=10099"));
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(playerId);
            GM_ItemMgr.Instance.ConfigureActivityPoints(new Dictionary<int, int>());
            configuration.SetValue(manager, previousTasks);
            connection.SetValue(DBService.Instance, previousConnection);
            AppContext.SetData("APP_CONFIG_FILE", previousConfig);
            ConfigurationManager.RefreshSection("appSettings");
            await Execute($"DROP DATABASE `{database}`");
        }

        Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(admin, sql);
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public async System.Threading.Tasks.Task ProgressReplayAndRewardClaimsAreAtomic()
    {
        const long playerId = 51;
        string database = "task_test_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString())
            { Database = "", AllowUserVariables = true, ConnectionTimeout = 5 };
        await using var admin = await GachaMySqlTestEnvironment.OpenConnectionAsync(builder.ConnectionString);
        var connectionField = typeof(DBService).GetField("connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object previous = connectionField.GetValue(DBService.Instance);
        object previousConfig = AppContext.GetData("APP_CONFIG_FILE");
        var chapterConfigField = typeof(GM_ChapterMgr).GetProperty("configuration", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var previousChapter = chapterConfigField.GetValue(GM_ChapterMgr.Instance);
        var taskConfigField = typeof(GM_TaskMgr).GetProperty("configuration", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var previousTasks = taskConfigField.GetValue(GM_TaskMgr.Instance);
        await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{database}`");
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_item", "player_item_recovery_record", "player_battle", "player_battle_operation", "player_chapter_progress", "player_skill", "player_trap" })
            {
                string ddl = Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` \\(.*?;", RegexOptions.Singleline).Value;
                Assert.NotEmpty(ddl);
                await Execute(ddl);
            }
            var migrations = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "sql"), "2026120*_*.sql")
                .Where(name => Path.GetFileName(name).StartsWith("20261203_") || Path.GetFileName(name).StartsWith("20261204_")).OrderBy(name => name);
            foreach (string migration in migrations) await Execute(await File.ReadAllTextAsync(migration));
            foreach (string migration in migrations) await Execute(await File.ReadAllTextAsync(migration));
            long created = DateTimeOffset.UtcNow.AddDays(-7).ToUnixTimeSeconds();
            await Execute($"INSERT INTO player(id,accountId,name,createTime) VALUES({playerId},1,'tasks',{created});" +
                $"INSERT INTO player_item(player_id,item_id,quantity) VALUES({playerId},10026,80);");

            builder.Database = database;
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            var manager = GM_TaskMgr.Instance;
            typeof(GM_TaskMgr).GetProperty("configuration", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(manager, TaskTestConfiguration.Fixed());
            GM_ItemMgr.Instance.ConfigureUse(ItemModule.BuildUseConfiguration(
                ExcelUtils.GetConfigDatas<Item>(nameof(Item)),
                ExcelUtils.GetConfigDatas<Dropgroup>(nameof(Dropgroup)),
                ExcelUtils.GetConfigDatas<Dropbase>(nameof(Dropbase))));
            var invalid = manager.UpdateTaskProgress(playerId, new ReqUpdateTaskProgress
            {
                operationId = Guid.NewGuid().ToString("N"),
                taskProgress = new() { [1015] = 3, [1013] = 60 }
            });
            Assert.Equal((int)Respones.InvalidParams, invalid.status);
            var onlineReport = manager.UpdateTaskProgress(playerId, new ReqUpdateTaskProgress
            {
                operationId = Guid.NewGuid().ToString("N"),
                taskProgress = new() { [1014] = 2 }
            });
            Assert.Equal((int)Respones.InvalidParams, onlineReport.status);
            using (GM_ConfigMgr.Instance.Use(new ConfigSnapshot(1) { Tasks = LoginDayTests.Configuration() }))
            {
                foreach (int id in new[] { 2001, 2101 })
                {
                    var loginReport = manager.UpdateTaskProgress(playerId, new ReqUpdateTaskProgress
                    {
                        operationId = Guid.NewGuid().ToString("N"),
                        taskProgress = new() { [id] = 1, [1015] = 1 }
                    });
                    Assert.Equal((int)Respones.InvalidParams, loginReport.status);
                }
            }
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_task_progress"));
            var report = new ReqUpdateTaskProgress
            {
                operationId = Guid.NewGuid().ToString("N"),
                taskProgress = new()
                {
                    [1015] = 3,
                    [1016] = 2,
                    [1025] = 2
                }
            };
            var first = manager.UpdateTaskProgress(playerId, report);
            Assert.Equal((int)Respones.OK, first.status);
            Assert.Contains(first.tasks, row => row.taskId == 1015 && row.progress == 3 && row.state == 3);
            Assert.Equal(1, await Dot(2013, 1015));
            Assert.Equal(1, await Dot(2013, -1));
            Assert.Equal(1, await Dot(2013, 0));
            Assert.Equal(0, await Dot(2012, 0));
            Assert.Contains(first.tasks, row => row.taskId == 1016 && row.progress == 2);
            Assert.Contains(first.tasks, row => row.taskId == 1025 && row.progress == 2);
            var replay = manager.UpdateTaskProgress(playerId, report);
            Assert.Equal(first.tasks.Select(row => row.taskId), replay.tasks.Select(row => row.taskId));
            Assert.Contains(replay.tasks, row => row.taskId == 1016 && row.progress == 2);
            report.operationId = Guid.NewGuid().ToString("N");
            report.taskProgress = new() { [1016] = 3 };
            var next = manager.UpdateTaskProgress(playerId, report);
            Assert.Equal((int)Respones.OK, next.status);
            Assert.Equal(5, Assert.Single(next.tasks).progress);
            Assert.Equal(5, Assert.Single(manager.UpdateTaskProgress(playerId, report).tasks).progress);
            report.taskProgress[1016] = 4;
            Assert.Equal((int)Respones.EconomicOperationConflict, manager.UpdateTaskProgress(playerId, report).status);
            Assert.Equal(5, await Scalar("SELECT progress FROM player_task_progress WHERE task_id=1016"));

            var activityClaim = new ReqClaimActivityReward
            { activityType = 1, periodId = 2, rewardId = 1, operationId = Guid.NewGuid().ToString("N") };
            long pointsBefore = await Balance(10026);
            await Execute("CREATE TRIGGER task_claim_failed BEFORE INSERT ON player_activity_point_reward_claim FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='task transaction test'");
            Assert.ThrowsAny<Exception>(() => manager.ClaimActivity(playerId, activityClaim));
            Assert.Equal(1, await Dot(2013, -1));
            Assert.Equal(0, await Scalar("SELECT COUNT(*) FROM player_activity_point_reward_claim"));
            Assert.Equal(0, await Scalar("SELECT COALESCE(SUM(quantity),0) FROM player_item WHERE item_id=10001"));
            await Execute("DROP TRIGGER task_claim_failed");

            var results = await System.Threading.Tasks.Task.WhenAll(Enumerable.Range(0, 2).Select(_ => System.Threading.Tasks.Task.Run(() =>
                manager.ClaimActivity(playerId, activityClaim))));
            Assert.All(results, result => Assert.Contains(result.Rewards, row => row.itemId == 10001 && row.quantity == 10000));
            Assert.Equal(1, await Scalar("SELECT COUNT(*) FROM player_activity_point_reward_claim"));
            Assert.Equal(10000, await Balance(10001));
            Assert.Equal(pointsBefore, await Balance(10026));
            var state = Assert.Single(manager.GetActivities(playerId, 1));
            Assert.Contains(state.rewards, row => row.rewardId == 1 && row.state == 4);
            Assert.DoesNotContain(state.rewards, row => row.state == 3);
            Assert.Equal(1, await Dot(2013, 0));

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

            var firstStage = new ChapterStageDefinition { StageId = 1, NormalStageId = 1 };
            manager.ApplyTaskProgress(playerId, GM_ChapterMgr.ClearTaskEvents(firstStage, 0.5f));
            Assert.Contains(manager.GetTasks(playerId, 2), task => task.taskId == 10001 && task.state == 3);
            Assert.Contains(manager.GetTasks(playerId, 2), task => task.taskId == 10002 && task.state == 2);
            foreach (int taskId in new[] { 10001, 10002, 10003 })
            {
                var reportClear = new ReqUpdateTaskProgress
                {
                    operationId = Guid.NewGuid().ToString("N"), taskProgress = new() { [taskId] = 1 }
                };
                Assert.Equal((int)Respones.InvalidParams, manager.UpdateTaskProgress(playerId, reportClear).status);
            }
            manager.ApplyTaskProgress(playerId, GM_ChapterMgr.ClearTaskEvents(firstStage, 1f));
            foreach (int taskId in new[] { 10001, 10002, 10003 })
            {
                Assert.Contains(manager.GetTasks(playerId, 2), task => task.taskId == taskId &&
                    task.periodId == 0 && task.progress == 1 && task.state == 3);
                var claim = new ReqClaimTaskReward
                {
                    category = 2, periodId = 0, taskId = taskId, operationId = Guid.NewGuid().ToString("N")
                };
                long inventoryBefore = await Scalar("SELECT COALESCE(SUM(quantity),0) FROM player_item");
                var actualRewards = manager.ClaimTask(playerId, claim).Rewards;
                Assert.NotEmpty(actualRewards);
                long inventoryAfter = await Scalar("SELECT COALESCE(SUM(quantity),0) FROM player_item");
                Assert.Equal(inventoryBefore + actualRewards.Sum(reward => reward.quantity), inventoryAfter);
                Assert.Equal(actualRewards.Select(reward => (reward.itemId, reward.quantity)),
                    manager.ClaimTask(playerId, claim).Rewards.Select(reward => (reward.itemId, reward.quantity)));
                Assert.Equal(inventoryAfter, await Scalar("SELECT COALESCE(SUM(quantity),0) FROM player_item"));
                Assert.Contains(manager.GetTasks(playerId, 2), task => task.taskId == taskId && task.state == 4);
            }
            Assert.True(await Balance(10006) >= 10);
            Assert.Equal(0, await Balance(30001));
            Assert.Equal(0, await Balance(40001));
            Assert.Contains(manager.GetTasks(playerId, 2), task => task.taskId == 10004 && task.progress == 0);
            Assert.Equal(4, await Scalar("SELECT COUNT(*) FROM player_task_reward_claim"));
            typeof(GM_TaskMgr).GetProperty("configuration", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(manager, TaskTestConfiguration.Daily());
            manager.InvalidateTaskComponent(playerId);
            GM_ItemMgr.Instance.ConfigureActivityPoints(new Dictionary<int, int> { [10099] = 1, [10100] = 2 });
            long batch = TaskConfiguration.CycleStart(1, DateTime.UtcNow);
            await Execute($"INSERT INTO player_task_progress(player_id,task_category,period_id,cycle_start_at,task_id,progress,updated_at) VALUES({playerId},5,3,{batch - 86400},1008,1,UTC_TIMESTAMP(6));" +
                $"INSERT INTO player_item(player_id,item_id,quantity,stamina_settled_at) VALUES({playerId},10099,70,DATE_SUB(UTC_TIMESTAMP(6),INTERVAL 2 DAY));");
            var current = Assert.Single(manager.GetTasks(playerId, 5));
            Assert.Equal(batch, current.cycleStartAt);
            Assert.Equal(0, current.progress);
            Assert.Equal(0, await Dot(2011, 1008));
            Assert.Equal(0, await Dot(2013, 0));
            Assert.Throws<TaskRequestException>(() => manager.ClaimTask(playerId,
                new ReqClaimTaskReward { category = 5, periodId = 3, cycleStartAt = batch - 86400, taskId = 1008, operationId = Guid.NewGuid().ToString("N") }));
            Assert.Equal((int)Respones.OK, manager.UpdateTaskProgress(playerId,
                new ReqUpdateTaskProgress { operationId = Guid.NewGuid().ToString("N"), taskProgress = new() { [1008] = 1 } }).status);
            var dailyClaim = new ReqClaimTaskReward
            { category = 5, periodId = 3, cycleStartAt = batch, taskId = 1008, operationId = Guid.NewGuid().ToString("N") };
            await Execute("CREATE TRIGGER daily_claim_failed BEFORE INSERT ON player_task_reward_claim FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rollback points'");
            Assert.ThrowsAny<Exception>(() => manager.ClaimTask(playerId, dailyClaim));
            Assert.Equal(1, await Dot(2011, 1008));
            Assert.Equal(1, await Dot(2011, 0));
            Assert.Equal(70, await Balance(10099));
            await Execute("DROP TRIGGER daily_claim_failed");
            manager.ClaimTask(playerId, dailyClaim);
            manager.ClaimTask(playerId, dailyClaim);
            Assert.Equal(25, await Balance(10099));
            Assert.Equal(25, GM_ItemMgr.Instance.GetQuantity(playerId, 10099));
            var dailyActivity = Assert.Single(manager.GetActivities(playerId, 0));
            Assert.Equal(batch, dailyActivity.cycleStartAt);
            Assert.Equal(3, Assert.Single(dailyActivity.rewards).state);
            Assert.Equal(4, Assert.Single(dailyActivity.tasks).state);
            Assert.Equal(1, await Dot(2011, -8));
            Assert.Equal(1, await Dot(2011, 0));
            var pointClaim = new ReqClaimActivityReward
            { activityType = dailyActivity.activityType, periodId = 3, cycleStartAt = batch, rewardId = 8, operationId = Guid.NewGuid().ToString("N") };
            manager.ClaimActivity(playerId, pointClaim);
            manager.ClaimActivity(playerId, pointClaim);
            Assert.Equal(25, await Balance(10099));
            Assert.Equal(4, Assert.Single(Assert.Single(manager.GetActivities(playerId, 0)).rewards).state);
            Assert.Equal(0, await Dot(2011, -8));
            Assert.Equal(0, await Dot(2011, 0));
            await Execute($"UPDATE player_item SET stamina_settled_at=DATE_SUB(UTC_TIMESTAMP(6),INTERVAL 2 DAY) WHERE player_id={playerId} AND item_id=10099");
            player.uItem.activityPointCycles = null;
            Assert.Equal(0, GM_ItemMgr.Instance.GetQuantity(playerId, 10099));
            Assert.Equal(0, GM_ItemMgr.Instance.GetQuantity(playerId, 10099));

            typeof(GM_TaskMgr).GetProperty("configuration", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(manager, TaskTestConfiguration.Stamina());
            manager.InvalidateTaskComponent(playerId);
            GM_ChapterMgr.Instance.Configure(ChapterConfiguration.Build(
                ExcelUtils.GetConfigDatas<ChapterOverall>(nameof(ChapterOverall)),
                ExcelUtils.GetConfigDatas<Stagedrop>(nameof(Stagedrop)),
                _ => true));
            await Execute($"INSERT INTO player_item(player_id,item_id,quantity) VALUES({playerId},10027,100) ON DUPLICATE KEY UPDATE quantity=100");
            string startId = Guid.NewGuid().ToString("N");
            var started = GM_ChapterMgr.Instance.Start(playerId, 1, startId);
            Assert.Equal((int)Respones.OK, started.Status);
            Assert.True(started.StaminaCost > 0);
            long spent = started.StaminaCost;
            Assert.Equal(100 - spent, await Balance(10027));
            var staminaTask = Assert.Single(manager.GetTasks(playerId, 5));
            Assert.Equal(batch, staminaTask.cycleStartAt);
            Assert.Equal(spent, staminaTask.progress);
            Assert.Equal(spent, Assert.Single(manager.GetTasks(playerId, 2)).progress);
            GM_ChapterMgr.Instance.Start(playerId, 1, startId);
            Assert.Equal(spent, Assert.Single(manager.GetTasks(playerId, 5)).progress);
            Assert.Equal(100 - spent, await Balance(10027));

            string rollbackId = Guid.NewGuid().ToString("N");
            await Execute("CREATE TRIGGER stamina_progress_failed BEFORE INSERT ON player_task_progress FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rollback stamina'");
            var failedStart = GM_ChapterMgr.Instance.Start(playerId, 1, rollbackId);
            Assert.NotEqual((int)Respones.OK, failedStart.Status);
            Assert.Equal(100 - spent, await Balance(10027));
            Assert.Equal(spent, Assert.Single(manager.GetTasks(playerId, 5)).progress);
            await Execute("DROP TRIGGER stamina_progress_failed");
            Assert.Equal((int)Respones.OK, GM_ChapterMgr.Instance.Start(playerId, 1, rollbackId).Status);
            Assert.Equal(spent * 2, Assert.Single(manager.GetTasks(playerId, 5)).progress);
            await Execute($"UPDATE player_item SET quantity=0 WHERE player_id={playerId} AND item_id=10027");
            Assert.Equal((int)Respones.StageStaminaNotEnough,
                GM_ChapterMgr.Instance.Start(playerId, 1, Guid.NewGuid().ToString("N")).Status);
            Assert.Equal(spent * 2, Assert.Single(manager.GetTasks(playerId, 5)).progress);
            await Execute($"UPDATE player SET mainStage=2 WHERE id={playerId};" +
                $"UPDATE player_item SET quantity=100 WHERE player_id={playerId} AND item_id=10027;");
            string nightmareOperation = Guid.NewGuid().ToString("N");
            var nightmare = GM_ChapterMgr.Instance.Start(playerId, 10001, nightmareOperation);
            Assert.Equal((int)Respones.OK, nightmare.Status);
            Assert.Equal(spent * 2 + nightmare.StaminaCost, Assert.Single(manager.GetTasks(playerId, 5)).progress);
            Assert.Equal(spent * 2 + nightmare.StaminaCost, Assert.Single(manager.GetTasks(playerId, 2)).progress);
            GM_ChapterMgr.Instance.Start(playerId, 10001, nightmareOperation);
            Assert.Equal(100 - nightmare.StaminaCost, await Balance(10027));
            Assert.Equal(spent * 2 + nightmare.StaminaCost, Assert.Single(manager.GetTasks(playerId, 5)).progress);

            var currentConfig = TaskConfiguration.Load();
            taskConfigField.SetValue(manager, currentConfig);
            manager.InvalidateTaskComponent(playerId);
            var weekly = Assert.Single(manager.GetActivities(playerId, 3));
            var weeklyTask = weekly.tasks.First(task => task.state == 2);
            await Complete(weeklyTask);
            manager.GetActivities(playerId, 3);
            Assert.Equal(1, await Dot(2012, weeklyTask.taskId));
            Assert.Equal(1, await Dot(2012, 0));
            Assert.Equal(0, await Dot(2011, 0));

            var achievements = manager.GetTasks(playerId, 2);
            var main = achievements.First(task => task.state == 2 && currentConfig.AchievementGroups.GetValueOrDefault(task.taskId) == 1);
            var special = achievements.First(task => task.state == 2 && currentConfig.AchievementGroups.GetValueOrDefault(task.taskId) == 2);
            await Complete(main);
            manager.GetTasks(playerId, 2);
            Assert.Equal(1, await Dot(2014, main.taskId));
            Assert.Equal(0, await Dot(2015, 0));
            if (currentConfig.Tasks.Single(task => task.Id == special.taskId).Type == 1)
                await Execute($"UPDATE player SET baseLevel={special.target} WHERE id={playerId}");
            else
                await Complete(special);
            manager.GetTasks(playerId, 2);
            Assert.Equal(1, await Dot(2015, special.taskId));
            Assert.Equal(1, await Dot(2015, 0));




        }
        finally
        {
            chapterConfigField.SetValue(GM_ChapterMgr.Instance, previousChapter);
            taskConfigField.SetValue(GM_TaskMgr.Instance, previousTasks);
            GM_ItemMgr.Instance.ConfigureActivityPoints(new Dictionary<int, int>());
            GM_ItemMgr.Instance.ConfigureUse(null);
            GM_EntityMgr.Instance.RemovePlayer(playerId);
            connectionField.SetValue(DBService.Instance, previous);
            AppContext.SetData("APP_CONFIG_FILE", previousConfig);
            ConfigurationManager.RefreshSection("appSettings");
            await Execute($"DROP DATABASE `{database}`");
        }

        System.Threading.Tasks.Task Execute(string sql) => GachaMySqlTestEnvironment.ExecuteNonQueryAsync(admin, sql);
        Task<long> Scalar(string sql) => GachaMySqlTestEnvironment.ReadScalarAsync(admin, sql);
        Task Complete(TaskProgressState task) => Execute(
            $"INSERT INTO player_task_progress(player_id,task_category,period_id,cycle_start_at,task_id,progress,updated_at) " +
            $"VALUES({playerId},{task.category},{task.periodId},{task.cycleStartAt},{task.taskId},{task.target},UTC_TIMESTAMP(6)) " +
            $"ON DUPLICATE KEY UPDATE progress={task.target}");

        Task<long> Dot(int nodeId, long instanceId)
        {
            using var db = DBService.Instance.GetGameInstance();
            var states = GM_TaskMgr.Instance.EvaluateTaskRedDots(db, playerId);
            return System.Threading.Tasks.Task.FromResult(states.GetValueOrDefault(nodeId) ? 1L : 0L);
        }
        Task<long> Balance(int itemId) => Scalar($"SELECT quantity FROM player_item WHERE player_id={playerId} AND item_id={itemId}");
    }
}
