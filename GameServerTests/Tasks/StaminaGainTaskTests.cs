using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Auth;
using Game.Core.GM_Config;
using Game.Core.GM_Item;
using Game.Core.GM_MailMessage;
using Game.Core.GM_Task;
using Game.Datas.Excels;
using Game.Datas.Messages;
using MySqlConnector;
using System.Configuration;
using System.Text.RegularExpressions;
using TestDatabase = GameServerTests.Gacha.GachaMySqlTestEnvironment;

namespace GameServerTests.Tasks;

[Collection("System.Threading.Tasks.Task database")]
public sealed class StaminaGainTaskTests
{
    private const int Stamina = 10027;

    private static TaskConfiguration Missions()
    {
        static Mission Row(int id, string target) => new()
        {
            ID = id.ToString(), Type = "1", Task_Type = "21", task_value = target
        };
        int[] cycles = [1, 2, 3];
        return TaskConfiguration.Build(cycles.Select(cycle => new Activity
        {
            ID = cycle.ToString(), Activity_ID = "1", Activity_Group = cycle.ToString(),
            Activity_Priority = "1", Activity_DataID = cycle.ToString(), Activity_Cycle = cycle.ToString(),
            Activity_Switch = "1", Activity_OpenSever = "0", Activity_OpenLevel = "1"
        }).ToArray(), cycles.Select(cycle => new Activity_Data
        {
            Activity_DataID = cycle.ToString(), Day_Task_IDS = (2110 + cycle).ToString()
        }).ToArray(), [], [Row(2101, "1"), Row(2102, "500"), Row(2111, "500"), Row(2112, "500"), Row(2113, "500")]);
    }

    [Fact]
    public void OnlyServerGainsAdvanceStaminaByQuantity()
    {
        var tasks = Missions().Tasks;
        Assert.All(tasks, task => Assert.False(task.AllowsClientProgress));
        Assert.Equal(1, tasks.Single(task => task.Id == 2101).Target);
        Assert.Equal(500, tasks.Single(task => task.Id == 2102).Target);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1,30")]
    public void StaminaRequiresOnePositiveTarget(string value)
    {
        var row = new Mission { ID = "2101", Type = "1", Task_Type = "21", task_value = value };
        Assert.Throws<InvalidOperationException>(() => TaskConfiguration.Build([], [], [], [row]));
    }

    private static ConfigSnapshot Configuration()
    {
        var stamina = new Item { id = Stamina, type = 1, ItemMAX = 75 };
        return new ConfigSnapshot(typeof(Item), new() { ["10027"] = stamina })
        {
            Tasks = Missions(),
            InitialInventory = [new(stamina, 12)],
            Stamina = new Dictionary<int, StaminaRecoveryConfiguration>
            {
                [Stamina] = new()
                {
                    ItemId = Stamina, NaturalCap = 60, InventoryLimit = 75, RecoverySeconds = 600,
                    // Keep the reset boundary away from the natural recovery window at any test start time.
                    BusinessUtcOffset = TimeSpan.Zero, DailyResetTime = DateTime.UtcNow.AddHours(-6).TimeOfDay
                },
                [10093] = new() { ItemId = 10093, NaturalCap = 3, InventoryLimit = 3 }
            }
        };
    }

    [DatabaseFact, Trait("Category", "Database")]
    public async Task CreationRecoveryAndCappedGrantsOnlyCreditCommittedStamina()
    {
        using var config = GM_ConfigMgr.Instance.Use(Configuration());
        string database = "task_stamina_gain_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(TestDatabase.ReadConnectionString()) { Database = "" };
        await using var admin = await TestDatabase.OpenConnectionAsync(builder.ConnectionString);
        Task Execute(string sql) => TestDatabase.ExecuteNonQueryAsync(admin, sql);
        Task<long> Scalar(string sql) => TestDatabase.ReadScalarAsync(admin, sql);
        var originalDb = DBService.Instance;
        var originalEntities = GM_EntityMgr.Instance;
        object previousConfig = AppContext.GetData("APP_CONFIG_FILE");
        var accounts = GM_AccountEntityMgr.Instance;
        await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
        try
        {
            await Execute($"USE `{database}`");
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_item", "player_initial_items_snapshot",
                "player_item_recovery_record", "player_task_progress", "player_task_reward_claim", "player_battle_operation",
                "mailmessage", "mailrecord", "mailattachment" })
            {
                string ddl = Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` [(].*?[)] ENGINE=[^;]+;", RegexOptions.Singleline).Value;
                Assert.NotEmpty(ddl);
                await Execute(ddl);
            }
            builder.Database = database;
            DBService.Instance = new DBService();
            GM_EntityMgr.Instance = new GM_EntityMgr();
            TestDatabase.InitializeServerServices(builder.ConnectionString);
            accounts.Init();
            var creation = new PlayerCreationCommand { Name = "gain", Job = 1 };
            var binding = accounts.PreparePlayer(210027, creation);
            Assert.NotNull(binding.Created);
            long id = binding.Player.id;
            var online = TestDatabase.AddOnlinePlayer(id, new Dictionary<int, long>());
            online.uPlayer.playerInfo = binding.Player;
            GM_EntityMgr.InitializeCreatedPlayer(online, binding.Created);
            var items = GM_ItemMgr.Instance;
            var tasks = GM_TaskMgr.Instance;

            void Check(long expected)
            {
                var shortTask = Assert.Single(tasks.GetTasks(id, 2, 2101));
                Assert.Equal(1, shortTask.progress);
                Assert.Equal(3, shortTask.state);
                Assert.Equal(expected, Assert.Single(tasks.GetTasks(id, 2, 2102)).progress);
                var periodic = tasks.GetTasks(id, 5);
                Assert.Equal(3, periodic.Count);
                foreach (var row in periodic)
                {
                    Assert.Equal(TaskConfiguration.CycleStart(row.taskId - 2110, DateTime.UtcNow), row.cycleStartAt);
                    Assert.Equal(expected, row.progress);
                }
            }

            async Task AgeCursor(int seconds)
            {
                await Execute($"UPDATE player_item SET stamina_settled_at=UTC_TIMESTAMP(6)-INTERVAL {seconds} SECOND " +
                    $"WHERE item_id={Stamina} AND player_id={id}");
                items.ReloadItemComponent(online);
            }

            ItemGrantResult Grant(long amount, bool rollback = false, bool mailOverflow = false)
            {
                using var db = DBService.Instance.GetGameInstance();
                db.Ado.BeginTran();
                db.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@id FOR UPDATE", new { id });
                var grant = items.GrantRewardsLocked(db, id, new Dictionary<int, long> { [Stamina] = amount },
                    deliverOverflowByMail: mailOverflow);
                if (rollback) db.Ado.RollbackTran();
                else
                {
                    db.Ado.CommitTran();
                    Assert.True(items.SyncCommittedGrant(id, grant, grant.Quantities));
                }
                return grant;
            }

            long ReadBalance() => items.GetAllItems(id).Items.Single(item => item.ItemId == Stamina).Quantity;
            Assert.Equal(3, online.uItem.quantities[10093]);
            Check(12);
            Assert.Null(accounts.PreparePlayer(210027, creation).Created);
            Assert.Equal((int)Game.Respones.InvalidParams, tasks.UpdateTaskProgress(id, new ReqUpdateTaskProgress
                { operationId = Guid.NewGuid().ToString("N"), taskProgress = new() { [2102] = 30 } }).status);
            await Execute("INSERT INTO player_task_progress(player_id,task_category,period_id,cycle_start_at,task_id,progress,updated_at) " +
                "SELECT player_id,task_category,period_id,cycle_start_at-86400,task_id,9,updated_at FROM player_task_progress WHERE task_id=2111");
            Assert.Equal(30, Grant(30, rollback: true).Rewards[Stamina]);
            Assert.Equal(12, await Scalar("SELECT quantity FROM player_item WHERE item_id=10027"));
            Assert.Equal(12, await Scalar("SELECT progress FROM player_task_progress WHERE task_id=2102"));
            Check(12);
            Assert.Equal(30, Grant(30).Rewards[Stamina]);
            Check(42);

            await AgeCursor(1205);
            await Execute("CREATE TRIGGER reject_recovery_progress BEFORE INSERT ON player_task_progress FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='rollback stamina recovery'");
            Assert.Equal(ItemInventoryStatus.Failed, items.GetAllItems(id).Status);
            await Execute("DROP TRIGGER reject_recovery_progress");
            Assert.Equal(42, await Scalar("SELECT quantity FROM player_item WHERE item_id=10027"));
            Check(42);
            Assert.Equal(44, ReadBalance());
            Assert.Equal(44, ReadBalance());
            Check(44);
            await AgeCursor(1205);
            using (var db = DBService.Instance.GetGameInstance())
            {
                db.Ado.BeginTran();
                db.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@id FOR UPDATE", new { id });
                var debit = items.SpendStaminaLocked(db, id, Stamina, 5);
                db.Ado.CommitTran();
                items.SyncCommittedDebit(id, debit);
                Assert.Equal(46, debit.Before);
                Assert.Equal(41, debit.After);
            }
            Check(46); // Two recovered even though the net balance fell by three.

            await AgeCursor(172800);
            Assert.Equal(60, ReadBalance());
            Check(65); // The reset restored the missing 19 points.
            var capped = Grant(30, mailOverflow: true);
            Assert.Equal(15, capped.Rewards[Stamina]);
            Assert.Equal(15, capped.Overflow[Stamina]);
            Check(80);
            Assert.Equal(30, Grant(30).Overflow[Stamina]);
            Assert.Equal(75, ReadBalance());
            tasks.InvalidateTaskComponent(id);
            Check(80);

            // The overflow only advances the task when there is room to claim the attachment.
            var mailbox = GM_MailMsgMgr.Instance;
            if (mailbox.Capacity == 0) mailbox.Configure(20);
            long mailId = await Scalar("SELECT id FROM mailmessage");
            Assert.Equal(MailStatus.NotAllowed, mailbox.Execute(id, MailAction.Claim, mailId).Status);
            Check(80);
            using (var db = DBService.Instance.GetGameInstance())
            {
                db.Ado.BeginTran();
                db.Ado.SqlQuery<long>("SELECT id FROM player WHERE id=@id FOR UPDATE", new { id });
                var debit = items.SpendStaminaLocked(db, id, Stamina, 30);
                db.Ado.CommitTran();
                items.SyncCommittedDebit(id, debit);
            }
            // The same transaction recovers 2 naturally and grants 15 from the overflow mail.
            await AgeCursor(1205);
            Assert.Equal(MailStatus.Success, mailbox.Execute(id, MailAction.Claim, mailId).Status);
            Assert.Equal(62, ReadBalance());
            Check(97);
            Assert.Empty(mailbox.Execute(id, MailAction.Claim, mailId).ItemQuantities);
            Check(97);
            Assert.Equal(9, await Scalar("SELECT progress FROM player_task_progress WHERE task_id=2111 ORDER BY cycle_start_at LIMIT 1"));
        }
        finally
        {
            accounts.Init();
            DBService.Instance = originalDb;
            GM_EntityMgr.Instance = originalEntities;
            AppContext.SetData("APP_CONFIG_FILE", previousConfig);
            ConfigurationManager.RefreshSection("appSettings");
            await Execute($"DROP DATABASE `{database}`");
        }
    }
}
