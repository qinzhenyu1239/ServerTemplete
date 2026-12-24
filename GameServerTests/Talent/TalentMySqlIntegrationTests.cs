using System.Configuration;
using System.Reflection;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Talent;
using Game.Core.GM_Tower;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests.Talent;

public sealed class TalentMySqlIntegrationTests
{
    [DatabaseFact]
    [Trait("Category", "Database")]
    public async Task SaveReplayRefundConflictAndRollback_AreAtomic()
    {
        // All writes and deliberate SQL failures are confined to a newly created database.
        string database = "codex_talent_test_" + Guid.NewGuid().ToString("N");
        var builder = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString())
            { Database = "", AllowUserVariables = true, ConnectionTimeout = 5 };
        await using var admin = new MySqlConnection(builder.ConnectionString);
        await admin.OpenAsync();
        FieldInfo field = typeof(DBService).GetField("connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic);
        object previous = field.GetValue(DBService.Instance);
        try
        {
            await Execute(admin, $"CREATE DATABASE `{database}` CHARACTER SET utf8mb4");
            await Execute(admin, $"USE `{database}`");
            await Execute(admin, "CREATE TABLE player(id bigint NOT NULL PRIMARY KEY) ENGINE=InnoDB;" +
                "CREATE TABLE player_item(player_id bigint NOT NULL,item_id int NOT NULL,quantity bigint NOT NULL DEFAULT 0," +
                "affix_id int NULL, aggregate_item_id INT GENERATED ALWAYS AS (item_id) STORED, UNIQUE KEY uk_player_item(player_id,aggregate_item_id)) ENGINE=InnoDB;" +
                "INSERT INTO player VALUES(1); INSERT INTO player_item(player_id,item_id,quantity) VALUES(1,9001,6);");
            string migration = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/20261202_001_player_talent.sql"));
            await Execute(admin, migration.Replace("USE `zombie_game`;", $"USE `{database}`;"));
            // The additive migration must also be safe to rerun.
            await Execute(admin, migration.Replace("USE `zombie_game`;", $"USE `{database}`;"));
            await Execute(admin, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,
                "sql/20261215_001_item_change_snapshots.sql")));
            builder.Database = database;
            field.SetValue(DBService.Instance, new ConnectionStringSettings("connGameDataStr", builder.ConnectionString));
            GM_EntityMgr.Instance.Init();
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(1, new Dictionary<int, long> { [9001] = 6 });
            online.uPlayer.playerInfo = new Game.Datas.DBEntities.Player { id = 1 };
            var rows = new[]
            {
                Node(101, 1, 1, 1, 2), Node(102, 1, 1, 2, 0), Node(103, 1, 1, 2, 0),
                Node(111, 1, 2, 1, 1), Node(112, 1, 2, 2, 0),
                Node(201, 2, 3, 1, 2), Node(202, 2, 3, 2, 0)
            };
            GM_TalentMgr.Instance.Configure(TalentConfiguration.Build(rows,
                new[] { new TowerSeasonDefinition { SeasonId = 1, PointItemId = 9001, PointItemMaximum = 100 } }), _ => 1);

            TalentSaveCommand first = Command(0, State(101,1,1,1), State(102,1,1,1), State(103,1,1,0),
                State(201,2,3,2), State(202,2,3,1));
            TalentSaveResult saved = GM_TalentMgr.Instance.Save(first);
            Assert.Equal(TalentStatus.Success, saved.Status);
            Assert.Equal(0, saved.Snapshot.TalentPointBalance);
            Assert.Equal(0, online.uItem.quantities[9001]);
            Assert.Equal(1, saved.Snapshot.Revision);
            Assert.Equal(0, GM_TalentMgr.Instance.Save(first).Snapshot.TalentPointBalance);
            Assert.Null(online.uItem.quantities);
            Assert.Equal(1, await Scalar(admin, "SELECT COUNT(*) FROM player_talent_operation"));
            Assert.Equal(1, await Scalar(admin, "SELECT COUNT(*) FROM player_talent_operation WHERE " +
                "JSON_EXTRACT(item_changes_json,'$[0].ItemId')=9001 AND JSON_EXTRACT(item_changes_json,'$[0].Delta')=-6 " +
                "AND JSON_EXTRACT(item_changes_json,'$[0].BeforeQuantity')=6 AND JSON_EXTRACT(item_changes_json,'$[0].AfterQuantity')=0"));
            Assert.Equal(TalentStatus.Conflict, GM_TalentMgr.Instance.Save(Command(0,
                first.Nodes.Select(node => State(node.TalentId,node.TreeType,node.TreeId,0)).ToArray(), first.OperationId)).Status);

            Assert.Equal(TalentStatus.PointNotEnough, GM_TalentMgr.Instance.Save(Command(1,
                State(101,1,1,2), State(102,1,1,1), State(103,1,1,0), State(201,2,3,2), State(202,2,3,1))).Status);
            TalentSaveResult switched = GM_TalentMgr.Instance.Save(Command(1,
                State(111,1,2,1), State(112,1,2,1), State(201,2,3,2), State(202,2,3,1)));
            Assert.Equal(TalentStatus.Success, switched.Status);
            Assert.Equal(1, switched.Snapshot.TalentPointBalance);
            Assert.Equal(2, switched.Snapshot.Nodes.Single(node => node.TalentId == 201).Level);
            Assert.DoesNotContain(switched.Snapshot.Nodes, node => node.TreeId == 1);
            Assert.Equal(TalentStatus.VersionConflict, GM_TalentMgr.Instance.Save(Command(1, switched.Snapshot.Nodes.ToArray())).Status);

            TalentSaveResult cleared = GM_TalentMgr.Instance.Save(Command(2,
                switched.Snapshot.Nodes.Select(node => State(node.TalentId,node.TreeType,node.TreeId,0)).ToArray()));
            Assert.Equal(TalentStatus.Success, cleared.Status);
            Assert.Equal(6, cleared.Snapshot.TalentPointBalance);
            Assert.Equal(5, await Scalar(admin, "SELECT JSON_EXTRACT(item_changes_json,'$[0].Delta') " +
                $"FROM player_talent_operation WHERE operation_id='{cleared.OperationId}'"));
            Assert.Equal(3, await Scalar(admin, "SELECT COUNT(item_changes_json) FROM player_talent_operation"));
            Assert.Equal(3, GM_TalentMgr.Instance.GetState(1).Snapshot.Revision);
            Assert.Equal(4, cleared.Snapshot.Nodes.Count);

            TalentSaveResult[] concurrent = await Task.WhenAll(Enumerable.Range(1,2).Select(level => Task.Run(() =>
                GM_TalentMgr.Instance.Save(Command(3, State(111,1,2,level), State(112,1,2,1),
                    State(201,2,3,0), State(202,2,3,0))))));
            Assert.Single(concurrent.Where(result => result.Status == TalentStatus.Success));
            Assert.Single(concurrent.Where(result => result.Status == TalentStatus.VersionConflict));

            TalentSnapshot before = GM_TalentMgr.Instance.GetState(1).Snapshot;
            long operations = await Scalar(admin, "SELECT COUNT(*) FROM player_talent_operation");
            await Execute(admin, "CREATE TRIGGER fail_talent_insert BEFORE INSERT ON player_talent_node FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='talent test rollback'");
            TalentSaveResult failed = GM_TalentMgr.Instance.Save(Command(before.Revision,
                State(111,1,2,3), State(112,1,2,1), State(201,2,3,0), State(202,2,3,0)));
            Assert.Equal(TalentStatus.Failed, failed.Status);
            TalentSnapshot after = GM_TalentMgr.Instance.GetState(1).Snapshot;
            Assert.Equal(before.Revision, after.Revision);
            Assert.Equal(before.TalentPointBalance, after.TalentPointBalance);
            Assert.Equal(operations, await Scalar(admin, "SELECT COUNT(*) FROM player_talent_operation"));
        }
        finally
        {
            field.SetValue(DBService.Instance, previous);
            GM_EntityMgr.Instance.RemovePlayer(1);
            await Execute(admin, $"DROP DATABASE IF EXISTS `{database}`");
        }
    }

    private static Game.Datas.Excels.TalentTree Node(int id, int type, int tree, int talentType, int cost) => new()
    {
        ID=id.ToString(), Season="1", TreeType=type.ToString(), TreeID=tree.ToString(),
        TalentType=talentType.ToString(), TalentID=id.ToString(), Floor="0", PointCost=cost.ToString(),
        TalentLv=talentType == 2 ? "1" : "5", Unlock=""
    };
    private static TalentNodeSnapshot State(int id, int type, int tree, int level) => new()
        { TalentId=id, TreeType=type, TreeId=tree, Level=level };
    private static TalentSaveCommand Command(long revision, params TalentNodeSnapshot[] nodes) => Command(revision,nodes,null);
    private static TalentSaveCommand Command(long revision, TalentNodeSnapshot[] nodes, string operationId) => new()
        { PlayerId=1, SeasonId=1, ExpectedRevision=revision, OperationId=operationId ?? Guid.NewGuid().ToString("N"), Nodes=nodes };
    private static async Task Execute(MySqlConnection connection, string sql)
    { await using var command = new MySqlCommand(sql, connection); await command.ExecuteNonQueryAsync(); }
    private static async Task<long> Scalar(MySqlConnection connection, string sql)
    { await using var command = new MySqlCommand(sql, connection); return Convert.ToInt64(await command.ExecuteScalarAsync()); }
}
