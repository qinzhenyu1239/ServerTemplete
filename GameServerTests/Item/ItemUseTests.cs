using System.Reflection;
using System.Text.RegularExpressions;
using DotNetty.Transport.Channels.Embedded;
using Framework.Core.Net;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Item;
using Game.Core.GM_MailMessage;
using Game.Datas.Excels;
using Game.Datas.Messages;
using Game.Entries.Modules;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests.ItemUse;

public sealed class ItemUseTests
{
    [Fact]
    public void UseContractsPreserveLargeRewardsAndOperationId()
    {
        var response = new ResUseItem { result = new ItemUseResultMessage { status = 1, itemId = 10,
            operationId = Guid.NewGuid().ToString("N"), rewards = new() { new() { itemId = 1, quantity = long.MaxValue - 1 } } } };
        using var google = new MemoryStream();
        Assert.True(Framework.Core.Serializer.GoogleProtocolCodec.TrySerialize(response, google, out var error), error);
        google.Position = 0;
        var proto = Assert.IsType<ResUseItem>(Framework.Core.Serializer.GoogleProtocolCodec.ReadPayload(typeof(ResUseItem), google));
        Assert.Equal(long.MaxValue - 1, Assert.Single(proto.result.rewards).quantity);
        Assert.Equal(response.result.operationId, proto.result.operationId);
    }
    [DatabaseFact]
    public async System.Threading.Tasks.Task UseDeductsOneAndDuplicateReturnsSameResult() => await Run(async e =>
    {
        await e.Stock(10, 2); string op = Guid.NewGuid().ToString("N");
        var result = e.Use(10, op); Assert.Equal(1, result.status); Assert.Equal(3, Assert.Single(result.rewards).quantity);
        Assert.Equal(1, await e.Quantity(10)); Assert.Equal(3, await e.Quantity(1));
        var again = e.Use(10, op); Assert.Equal(3, Assert.Single(again.rewards).quantity);
        Assert.Equal(1, await e.Quantity(10)); Assert.Equal(3, await e.Quantity(1));
        Assert.Equal(1, again.status); Assert.Equal(op, again.operationId); Assert.Equal(10, again.itemId);
        Assert.Equal((int)Game.Respones.EconomicOperationConflict, e.Use(20, op).status);
    });

    [DatabaseFact]
    public async System.Threading.Tasks.Task SameItemRewardDoesNotCancelRecordedConsumption() => await Run(async e =>
    {
        e.Bases[0].ItemID = "10,1,100";
        e.Configure();
        await e.Stock(10, 2);
        string op = Guid.NewGuid().ToString("N");
        Assert.Equal(1, e.Use(10, op).status);
        Assert.Equal(1, e.Use(10, op).status);
        Assert.Equal(2, await e.Quantity(10));
        Assert.Equal(1, await e.Scalar("SELECT COUNT(*) FROM player_item_use_operation WHERE " +
            "JSON_EXTRACT(item_changes_json,'$[0].ItemId')=10 AND JSON_EXTRACT(item_changes_json,'$[0].Delta')=-1 " +
            "AND JSON_EXTRACT(item_changes_json,'$[0].BeforeQuantity')=2 AND JSON_EXTRACT(item_changes_json,'$[0].AfterQuantity')=1"));
    });

    [DatabaseFact]
    public async System.Threading.Tasks.Task ExistingStacksSkipInsertAndLeaveAffixedRowsAlone() => await Run(async e =>
    {
        await e.Stock(10, 2);
        await e.Stock(1, 4);
        await e.Sql($"INSERT INTO player_item(player_id,item_id,quantity,affix_id) VALUES({e.PlayerId},1,1,42)");
        await e.Sql("CREATE TRIGGER reject_insert BEFORE INSERT ON player_item FOR EACH ROW " +
            "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='unexpected stack insert'");

        Assert.Equal(1, e.Use(10).status);
        Assert.Equal(1, await e.Quantity(10));
        Assert.Equal(7, await e.Scalar("SELECT quantity FROM player_item WHERE aggregate_item_id=1"));
        Assert.Equal(1, await e.Scalar("SELECT quantity FROM player_item WHERE affix_id=42"));
    });

    [DatabaseFact]
    public async System.Threading.Tasks.Task DeadlockAfterDeductionReplaysWholeOperationOnce() => await Run(async e =>
    {
        await e.Stock(10, 2);
        // InnoDB rolls back the row but does not reuse its auto-increment value.
        await e.Sql("CREATE TABLE attempts(n INT AUTO_INCREMENT PRIMARY KEY) ENGINE=InnoDB");
        await e.Sql("CREATE TRIGGER deadlock_once BEFORE INSERT ON player_item FOR EACH ROW BEGIN " +
            "INSERT INTO attempts VALUES(NULL); IF LAST_INSERT_ID()=1 THEN " +
            "SIGNAL SQLSTATE '40001' SET MYSQL_ERRNO=1213, MESSAGE_TEXT='test deadlock'; END IF; END");
        string operation = Guid.NewGuid().ToString("N");
        Assert.Equal(1, e.Use(10, operation).status);
        Assert.Equal(1, e.Use(10, operation).status);
        Assert.Equal(2, await e.Scalar("SELECT n FROM attempts"));
        Assert.Equal(1, await e.Quantity(10));
        Assert.Equal(3, await e.Quantity(1));
        Assert.Equal(1, await e.Scalar("SELECT COUNT(*) FROM player_item_use_operation"));
    });

    [DatabaseFact]
    public async System.Threading.Tasks.Task PersistentDeadlockStopsAfterOneRetryAndTimeoutIsNotRetried() => await Run(async e =>
    {
        await e.Stock(10, 2);
        await e.Sql("CREATE TABLE attempts(n INT AUTO_INCREMENT PRIMARY KEY) ENGINE=InnoDB");
        foreach (int code in new[] { 1213, 1205 })
        {
            await e.Sql("CREATE TRIGGER reject_reward BEFORE INSERT ON player_item FOR EACH ROW BEGIN " +
                "INSERT INTO attempts VALUES(NULL); " +
                $"SIGNAL SQLSTATE 'HY000' SET MYSQL_ERRNO={code}, MESSAGE_TEXT='reject reward'; END");
            Assert.Equal((int)Game.Respones.ItemUseFailed, e.Use(10).status);
            await e.Sql("DROP TRIGGER reject_reward");
            Assert.Equal(2, await e.Quantity(10));
            Assert.Equal(0, await e.Quantity(1));
            Assert.Equal(0, await e.Scalar("SELECT COUNT(*) FROM player_item_use_operation"));
            await e.Sql("INSERT INTO attempts VALUES(NULL)");
            Assert.Equal(code == 1213 ? 3 : 2, await e.Scalar("SELECT n FROM attempts"));
            await e.Sql("TRUNCATE TABLE attempts");
        }
    });

    [DatabaseFact]
    public async System.Threading.Tasks.Task ConcurrentDuplicateNeverConsumesTwice() => await Run(async e =>
    {
        await e.Stock(10, 3); string op = Guid.NewGuid().ToString("N");
        var results = await System.Threading.Tasks.Task.WhenAll(Enumerable.Range(0, 12).Select(_ => System.Threading.Tasks.Task.Run(() => e.Use(10, op))));
        Assert.All(results, result => Assert.Equal(1, result.status));
        Assert.Equal(2, await e.Quantity(10)); Assert.Equal(3, await e.Quantity(1));
    });

    [DatabaseFact]
    public async System.Threading.Tasks.Task QuantityChecksUnsupportedItemsAndUnconfirmedRead() => await Run(async e =>
    {
        Assert.Equal((int)Game.Respones.ItemUseNotEnough, e.Use(10).status);
        Assert.Equal(0, await e.Scalar("SELECT COUNT(item_changes_json) FROM player_item_use_operation"));
        e.Items["1"].isusable = 1; await e.Stock(1, 3);
        Assert.Equal((int)Game.Respones.ItemUseNotAllowed, e.Use(1).status);
        Assert.Equal(3, await e.Quantity(1));
        Assert.Equal((int)Game.Respones.ItemUseNotAllowed, e.Use(999).status);
        var foreign = new IdSession { playerId = e.PlayerId };
        Assert.Equal((int)Game.Respones.AccountIsNotLogin, ItemModule.Instance.HandlerUse(foreign,
            new ReqUseItem { itemId = 10, operationId = Guid.NewGuid().ToString("N") }, e.PlayerId).result.status);
        Assert.Equal((int)Game.Respones.InvalidParams, e.Use(10, "bad").status);
    });

    [DatabaseFact]
    public async System.Threading.Tasks.Task RewardCapMailsOnlyOverflowAndReplayDoesNotDuplicateMail() => await Run(async e =>
    {
        e.Items["1"].ItemMAX = 5; await e.Stock(1, 4); await e.Stock(10, 2);
        string operationId = Guid.NewGuid().ToString("N");
        var first = e.Use(10, operationId); Assert.Equal(1, Assert.Single(first.rewards).quantity);
        Assert.Equal(5, await e.Quantity(1)); Assert.Equal(1, await e.Quantity(10));
        Assert.Equal(1, Assert.Single(e.Use(10, operationId).rewards).quantity);
        var mailbox = GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.List);
        var mail = Assert.Single(mailbox.Items);
        Assert.Equal(0, mail.Mail.expireTime);
        Assert.Equal(2, Assert.Single(mail.Attachments).quantity);
        var second = e.Use(10); Assert.Equal(1, second.status); Assert.Empty(second.rewards);
        Assert.Equal(0, await e.Quantity(10)); Assert.Equal(5, await e.Quantity(1));
        mailbox = GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.List);
        Assert.Equal(2, mailbox.Count);
        Assert.Equal(3, Assert.Single(mailbox.Items.Single(item => item.Mail.id != mail.Mail.id).Attachments).quantity);
    });

    [DatabaseFact]
    public async System.Threading.Tasks.Task AutomaticAndNestedMailRewardsAreExpandedInClaimTransaction() => await Run(async e =>
    {
        var mail = e.Send(new MailReward { ItemId = 21, Quantity = 3 });
        var result = MailModule.Instance.HandlerClaimMail(e.Session, new ReqMailClaim { mailId = mail.MailId }, e.PlayerId);
        Assert.Equal(1, result.status); Assert.Equal(6, await e.Quantity(1));
        Assert.Equal(0, await e.Quantity(20)); Assert.Equal(0, await e.Quantity(21));
        Assert.Equal(6, result.itemQuantities.Single(item => item.itemId == 1).quantity);
        MailModule.Instance.HandlerClaimMail(e.Session, new ReqMailClaim { mailId = mail.MailId }, e.PlayerId);
        Assert.Equal(6, await e.Quantity(1));
    });

    [DatabaseFact]
    public async System.Threading.Tasks.Task ManualRewardsAlsoExpandAutomaticWrappers() => await Run(async e =>
    {
        e.Bases[0].ItemID = "21,2,100"; e.Configure(); await e.Stock(10, 1);
        var result = e.Use(10); Assert.Equal(1, result.status);
        Assert.Equal(4, Assert.Single(result.rewards).quantity); Assert.Equal(1, Assert.Single(result.rewards).itemId);
        Assert.Equal(4, await e.Quantity(1)); Assert.Equal(0, await e.Quantity(20));
    });

    [DatabaseFact]
    public async System.Threading.Tasks.Task AutomaticRangeRewardsExcludeDuplicatesPerWrapperOnly() => await Run(async e =>
    {
        e.Groups.Add(new Dropgroup { id = 4, Drop_ID = 200, Drop_Group_ID = 201, Probability = 10000 });
        e.Bases[1].Type = 1; e.Bases[1].ItemID = "1,1-1,50|2,1-1,50";
        e.Bases.Add(new Dropbase { id = 4, Drop_Group_ID = 201, Type = 1, ItemID = "1,1-1,50|2,1-1,50" });
        e.Configure();
        var mail = e.Send(new MailReward { ItemId = 20, Quantity = 2 });
        var result = GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.Claim, mail.MailId);
        Assert.Equal(MailStatus.Success, result.Status);
        Assert.Equal(2, await e.Quantity(1)); Assert.Equal(2, await e.Quantity(2));
    });

    [DatabaseFact]
    public async System.Threading.Tasks.Task ZeroAndFullProbabilitiesHaveExactMeaning() => await Run(async e =>
    {
        e.Bases[0].ItemID = "1,3,0|2,1,100"; e.Configure(); await e.Stock(10, 2);
        Assert.Equal(2, Assert.Single(e.Use(10).rewards).itemId);
        Assert.Equal(0, await e.Quantity(1)); Assert.Equal(1, await e.Quantity(2));
        e.Groups[0].Probability = 0; e.Configure(); Assert.Empty(e.Use(10).rewards);
        Assert.Equal(0, await e.Quantity(10)); Assert.Equal(1, await e.Quantity(2));
    });

    [DatabaseFact]
    public async System.Threading.Tasks.Task RandomResultIsPersistedAndNeverRolledAgain() => await Run(async e =>
    {
        e.Bases[0].Type = 1; e.Bases[0].ItemID = "1,1-5,50|2,1-3,50"; e.Configure(); await e.Stock(10, 2);
        string op = Guid.NewGuid().ToString("N"); var first = e.Use(10, op); var next = e.Use(10, op);
        var reward = Assert.Single(first.rewards); Assert.InRange(reward.quantity, 1, reward.itemId == 1 ? 5 : 3);
        Assert.Equal(reward.itemId, Assert.Single(next.rewards).itemId); Assert.Equal(reward.quantity, Assert.Single(next.rewards).quantity);
        Assert.Equal(1, await e.Quantity(10));
    });

    [DatabaseFact]
    public async System.Threading.Tasks.Task ConfigAndPersistenceFailureRollBackSourceAndRewards() => await Run(async e =>
    {
        await e.Stock(10, 2); await e.Stock(1, long.MaxValue);
        Assert.Equal((int)Game.Respones.ItemUseConfigError, e.Use(10).status);
        Assert.Equal(2, await e.Quantity(10)); Assert.Equal(long.MaxValue, await e.Quantity(1));
        await e.Sql("DELETE FROM player_item WHERE item_id=1; DROP TABLE player_item_use_operation;");
        Assert.Equal((int)Game.Respones.ItemUseFailed, e.Use(10).status);
        Assert.Equal(2, await e.Quantity(10)); Assert.Equal(0, await e.Quantity(1));
    });

    [DatabaseFact]
    public async System.Threading.Tasks.Task MissingConfigDoesNotConsumeMailOrInventory() => await Run(async e =>
    {
        await e.Stock(10, 1); GM_ItemMgr.Instance.ConfigureUse(null);
        Assert.Equal((int)Game.Respones.ItemUseConfigError, e.Use(10).status); Assert.Equal(1, await e.Quantity(10));
        var mail = e.Send(new MailReward { ItemId = 20, Quantity = 1 });
        Assert.Equal(MailStatus.InvalidReward, GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.Claim, mail.MailId).Status);
        Assert.Equal(0, await e.Scalar($"SELECT claimTime FROM mailmessage WHERE id={mail.MailId}"));
        Assert.Equal(0, await e.Quantity(1));
    });

    [Fact]
    public void ConfigurationRejectsCyclesAndInvalidProbabilities()
    {
        var items = new[] { new Item { id = 20, type = 4, drop_group_id = "200" } };
        var groups = new[] { new Dropgroup { id = 1, Drop_ID = 200, Drop_Group_ID = 200, Probability = 10000 } };
        var bases = new[] { new Dropbase { id = 1, Drop_Group_ID = 200, ItemID = "20,1,100" } };
        Assert.Throws<ItemRewardConfigurationException>(() => ItemModule.BuildUseConfiguration(items, groups, bases));
        groups[0].Probability = 10001;
        Assert.Throws<ItemRewardConfigurationException>(() => ItemModule.BuildUseConfiguration(items, groups, bases));
    }

    [DatabaseFact]
    public async System.Threading.Tasks.Task ExcessiveAutomaticExpansionRollsBackWholeClaim() => await Run(async e =>
    {
        var mail = e.Send(new MailReward { ItemId = 20, Quantity = 10001 });
        Assert.Equal(MailStatus.InvalidReward, GM_MailMsgMgr.Instance.Execute(e.PlayerId, MailAction.Claim, mail.MailId).Status);
        Assert.Equal(0, await e.Quantity(1));
        Assert.Equal(0, await e.Scalar($"SELECT claimTime FROM mailmessage WHERE id={mail.MailId}"));
    });

    private static async System.Threading.Tasks.Task Run(Func<Environment, System.Threading.Tasks.Task> test)
    {
        string database = "codex_itemuse_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var admin = new MySqlConnection(builder.ConnectionString); await admin.OpenAsync();
        await Command(admin, $"CREATE DATABASE `{database}` CHARACTER SET utf8mb4"); builder.Database = database;
        var field = typeof(DBService).GetField("connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic); var previous = field.GetValue(DBService.Instance);
        var channel = new EmbeddedChannel();
        try
        {
            await using var db = new MySqlConnection(builder.ConnectionString); await db.OpenAsync();
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !Directory.Exists(Path.Combine(root.FullName, "sql/migrations"))) root = root.Parent;
            string master = await File.ReadAllTextAsync(Path.Combine(root.FullName, "sql/zombie_game.sql"));
            await Command(db, Regex.Match(master, @"CREATE TABLE IF NOT EXISTS `player`[\s\S]*?\) ENGINE=[^;]+;").Value);
            await Command(db, "INSERT INTO player(id,accountId) VALUES(910001,910001),(910002,910002);" +
                "CREATE TABLE mailmessage(id BIGINT AUTO_INCREMENT PRIMARY KEY,fromPlayerId BIGINT NOT NULL DEFAULT -1,toPlayerId BIGINT NOT NULL,msgBody VARCHAR(256) NOT NULL,status INT NOT NULL DEFAULT 0,sendTime INT NOT NULL DEFAULT 0,userData BIGINT NOT NULL DEFAULT 0,readTime INT NOT NULL DEFAULT 0);");
            await Command(db, Regex.Match(master, @"CREATE TABLE IF NOT EXISTS `player_item`[\s\S]*?\) ENGINE=[^;]+;").Value);
            await Command(db, await File.ReadAllTextAsync(Path.Combine(root.FullName, "sql/migrations/20261026_001_mail.sql")));
            string migration = await File.ReadAllTextAsync(Path.Combine(root.FullName, "sql/migrations/20261117_001_item_use.sql"));
            await Command(db, migration); await Command(db, migration);
            await Command(db, await File.ReadAllTextAsync(Path.Combine(root.FullName,
                "sql/migrations/20261215_002_item_consumption_snapshots.sql")));
            await Command(db, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/20261216_001_business_item_snapshots.sql")));
            string unified = await File.ReadAllTextAsync(Path.Combine(root.FullName, "sql/migrations/20261216_004_unified_mail.sql"));
            await Command(db, unified);
            await Command(db, unified);
            GachaMySqlTestEnvironment.InitializeServerServices(builder.ConnectionString);
            var entity = GachaMySqlTestEnvironment.AddOnlinePlayer(910001, new Dictionary<int, long>());
            entity.uPlayer.playerInfo = new Game.Datas.DBEntities.Player { id = 910001 };
            var session = new IdSession { playerId = 910001, accountId = 910001, client = channel }; entity.uPlayer.s = session;
            var env = new Environment(db, session);
            using var configs = Game.Core.GM_Config.GM_ConfigMgr.Instance.Use(new Game.Core.GM_Config.ConfigSnapshot(
                typeof(Item), env.Items.ToDictionary(pair => pair.Key, pair => (object)pair.Value)));
            env.Configure(); GM_MailMsgMgr.Instance.Configure(20); await test(env);
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(910001); field.SetValue(DBService.Instance, previous);
            channel.FinishAndReleaseAll(); await Command(admin, $"DROP DATABASE `{database}`");
        }
    }
    private sealed class Environment
    {
        private readonly MySqlConnection db;
        public long PlayerId => 910001;
        public IdSession Session { get; }
        public Dictionary<string, Item> Items { get; } = new() {
            ["1"] = new Item { id = 1, type = 2 }, ["2"] = new Item { id = 2, type = 6, EquipTypeNum = 1 },
            ["10"] = new Item { id = 10, type = 3, ISBox = "1", isusable = 1, drop_group_id = "100" },
            ["20"] = new Item { id = 20, type = 4, drop_group_id = "200" },
            ["21"] = new Item { id = 21, type = 4, drop_group_id = "210" } };
        public List<Dropgroup> Groups { get; } = new() {
            new() { id = 1, Drop_ID = 100, Drop_Group_ID = 100, Probability = 10000 },
            new() { id = 2, Drop_ID = 200, Drop_Group_ID = 200, Probability = 10000 },
            new() { id = 3, Drop_ID = 210, Drop_Group_ID = 210, Probability = 10000 } };
        public List<Dropbase> Bases { get; } = new() {
            new() { id = 1, Drop_Group_ID = 100, ItemID = "1,3,100" },
            new() { id = 2, Drop_Group_ID = 200, ItemID = "1,2,100" },
            new() { id = 3, Drop_Group_ID = 210, ItemID = "20,1,100" } };
        public Environment(MySqlConnection connection, IdSession session) { db = connection; Session = session; }
        public void Configure() => GM_ItemMgr.Instance.ConfigureUse(ItemModule.BuildUseConfiguration(Items.Values, Groups, Bases));
        public ItemUseResultMessage Use(int id, string operation = null) => ItemModule.Instance.HandlerUse(Session,
            new ReqUseItem { itemId = id, operationId = operation ?? Guid.NewGuid().ToString("N") }, PlayerId).result;
        public System.Threading.Tasks.Task Sql(string sql) => Command(db, sql);
        public System.Threading.Tasks.Task Stock(int id, long quantity) => Sql($"INSERT INTO player_item(player_id,item_id,quantity) VALUES({PlayerId},{id},{quantity}) ON DUPLICATE KEY UPDATE quantity=VALUES(quantity)");
        public async Task<long> Scalar(string sql) { using var cmd = new MySqlCommand(sql, db); return Convert.ToInt64(await cmd.ExecuteScalarAsync()); }
        public Task<long> Quantity(int id) => Scalar($"SELECT COALESCE(SUM(quantity),0) FROM player_item WHERE player_id={PlayerId} AND item_id={id}");
        public MailResult Send(params MailReward[] rewards) => GM_MailMsgMgr.Instance.Send(new MailSendCommand {
            PlayerId = PlayerId, Title = "item-use-fixture", Body = "test", MailType = 1, LifetimeSeconds = 3600, Rewards = rewards });
    }
    private static async System.Threading.Tasks.Task Command(MySqlConnection db, string sql) { using var cmd = new MySqlCommand(sql, db); await cmd.ExecuteNonQueryAsync(); }
}
