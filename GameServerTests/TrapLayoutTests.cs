using System.Configuration;
using System.Reflection;
using System.Text.RegularExpressions;
using Framework.Core.Net;
using Framework.Core.Serializer;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Config;
using Game.Core.GM_Trap;
using Game.Datas.Excels;
using Game.Datas.Messages;
using Game.Entries.Controllers;
using Game.Entries.Modules;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests;

public sealed class TrapLayoutTests
{
    private static ConfigSnapshot Load() =>
        GM_ConfigMgr.Instance.Build(TrapModule.Instance.Init, type =>
        {
            Assert.NotEqual(typeof(TrapGrid), type);
            return File.ReadAllText(Path.Combine("Configs", "Csvs", type.Name + ".csv"));
        }, publish: false, beforeCommit: null);

    [Fact]
    public void GridOpensExactCellsAndBaseLevelOnlyChangesPower()
    {
        var config = Load().TrapLayout;
        var start = config.Snapshot(1, 0, []);
        var upgraded = config.Snapshot(11, 0, []);
        Assert.Equal(6, start.OpenCells);
        Assert.Equal(Enumerable.Range(1, 6), start.UnlockedCellIds);
        Assert.Equal(start.UnlockedCellIds, upgraded.UnlockedCellIds);
        Assert.Equal(50, start.PowerLimit);
        Assert.Equal(100, upgraded.PowerLimit);

        var levels = new Dictionary<int, ushort> { [1] = 1, [5] = 1, [51] = 1 };
        TrapPlacement[] board = [new(1, [1, 2]), new(5, [3, 4]), new(51, [5, 6])];
        Assert.Equal(TrapLayoutStatus.OverPower, config.Validate(start, levels, board));
        Assert.Equal(TrapLayoutStatus.Success, config.Validate(upgraded, levels, board));
        var sparse = config.Snapshot(1, 0, [], [48, 47]);
        Assert.Equal(8, sparse.OpenCells);
        Assert.Equal(TrapLayoutStatus.Success, config.Validate(sparse, levels, [new(1, [47, 48])]));
        Assert.Equal(TrapLayoutStatus.LockedCell, config.Validate(sparse, levels, [new(1, [7, 8])]));
    }

    [Fact]
    public void ValidatesActualBoardIncludingTheFiveCellCross()
    {
        var snapshot = Load();
        var configuration = snapshot.TrapLayout;
        var grid = snapshot.GetAll<TrapGrid>();
        int width = grid.Count(cell => cell.Row == 0);
        var levels = new Dictionary<int, ushort> { [1] = 1, [4] = 1, [51] = 1, [66] = 1, [327] = 1 };
        var start = configuration.Snapshot(1, 0, []);
        var full = configuration.Snapshot(11, 0, [], grid.Select(cell => cell.ID).ToArray());
        Assert.Equal(48, full.OpenCells);
        Assert.Equal(TrapLayoutStatus.LockedCell, configuration.Validate(start, levels, [new(1, [7, 8])]));
        Assert.Equal(TrapLayoutStatus.Success, configuration.Validate(start, levels, [new(51, [1, 2])]));
        Assert.Equal(TrapLayoutStatus.Success, configuration.Validate(start, levels, [new(51, [1, 2]), new(1, [3, 4])]));
        Assert.Equal(TrapLayoutStatus.Success, configuration.Validate(full, levels, [new(1, [1, 2])]));
        Assert.Equal(TrapLayoutStatus.WrongShape, configuration.Validate(full, levels, [new(1, [1, 5])]));
        Assert.Equal(TrapLayoutStatus.Success, configuration.Validate(full, levels, [new(66, [1, width + 1])]));
        Assert.Equal(TrapLayoutStatus.Success, configuration.Validate(full with { PowerLimit = int.MaxValue }, levels,
            [new(327, [1, 2, 3, width + 1, width + 2, width + 3])]));
        Assert.Equal(TrapLayoutStatus.LockedCell, configuration.Validate(full, levels, [new(1, [1, 49])]));
        Assert.Equal(TrapLayoutStatus.Invalid, configuration.Validate(full, levels, [new(1, [1, 2]), new(1, [5, 6])]));
        Assert.Equal(TrapLayoutStatus.LockedTrap, configuration.Validate(full, levels, [new(2, [1, 5])]));
        TrapPlacement cross = new(4, [1, 2, 3, width + 2, width * 2 + 2]);
        Assert.Equal(TrapLayoutStatus.Success, configuration.Validate(full, levels, [cross]));
        Assert.Equal(TrapLayoutStatus.WrongShape, configuration.Validate(full, levels, [new(4, [1, 2, 3, 7, 10])]));
        Assert.Equal(TrapLayoutStatus.OccupiedCell, configuration.Validate(full, levels, [cross, new(1, [1, 2])]));
        Assert.Equal(TrapLayoutStatus.OverPower, configuration.Validate(full with { PowerLimit = 49 }, levels, [cross]));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    public void SupportedGridsMustContainEveryCoordinateExactlyOnce(int width)
    {
        var cells = Enumerable.Range(0, 8 * width).Select(i =>
        {
            bool open = i % 2 == 0 && i < 12;
            return new TrapGrid
            {
                ID = i + 1, UnlockOrder = i + 1, Row = i / width, Column = i % width,
                DefaultUnlock = open.ToString(), UnlockCost = open ? "" : $"10001,{1000 + i}"
            };
        }).ToArray();
        LevelRole[] levels = [new() { ID = "1", ElectricQuantity = "100" }];
        var grid = new TrapLayoutConfiguration(cells, levels, []);
        Assert.Equal(new[] { 1, 3, 5, 7, 9, 11 }, grid.Snapshot(1, 0, []).UnlockedCellIds);
        Assert.Null(grid.UnlockCost(1));
        Assert.Equal(new TrapItem(10001, 1001), grid.UnlockCost(2));
        Assert.Throws<InvalidOperationException>(() => new TrapLayoutConfiguration(cells[..^1], levels, []));
        cells[0].Column = 1;
        Assert.Throws<InvalidOperationException>(() => new TrapLayoutConfiguration(cells, levels, []));
    }

    [Theory]
    [InlineData("invalid", "10001,1000")]
    [InlineData("False", "")]
    [InlineData("False", "10001,0")]
    [InlineData("False", "10001,-1")]
    [InlineData("False", "10002,1")]
    [InlineData("False", "10001,1|10001,1")]
    public void GridRejectsInvalidUnlockRules(string defaultUnlock, string cost)
    {
        var cells = Enumerable.Range(0, 48).Select(i => new TrapGrid
        {
            ID = i + 1, UnlockOrder = i + 1, Row = i / 6, Column = i % 6,
            DefaultUnlock = (i < 6).ToString(), UnlockCost = i < 6 ? "" : "10001,1000"
        }).ToArray();
        cells[6].DefaultUnlock = defaultUnlock;
        cells[6].UnlockCost = cost;
        LevelRole[] levels = [new() { ID = "1", ElectricQuantity = "100" }];
        Assert.Throws<InvalidOperationException>(() => new TrapLayoutConfiguration(cells, levels, []));
    }

    [Fact]
    public void LayoutProtocolPreservesVersionAndCellIds()
    {
        var decoded = RoundTrip(new ReqSaveTrapLayout
        {
            expectedVersion = 9, placements = { new() { trapId = 4, cellIds = { 1, 2, 3, 6, 10 } } }
        });
        Assert.Equal(9UL, decoded.expectedVersion);
        Assert.Equal(new[] { 1, 2, 3, 6, 10 }, Assert.Single(decoded.placements).cellIds);
        var layout = RoundTrip(new ResGetTrapLayout { status = 1, layout = new() { openCells = 3, unlockedCellIds = { 1, 3, 48 } } });
        Assert.Equal(new[] { 1, 3, 48 }, layout.layout.unlockedCellIds);
        string op = Guid.NewGuid().ToString("N");
        var request = RoundTrip(new ReqUnlockTrapCell { cellId = 48, operationId = op, inventoryVersion = 100 });
        Assert.Equal((48, op, 100L), (request.cellId, request.operationId, request.inventoryVersion));
        var response = RoundTrip(new ResUnlockTrapCell
        {
            status = 1, changed = true, cellId = 48, operationId = op, items = { new() { itemId = 10001, quantity = 0 } }
        });
        Assert.Equal((1, true, 48, op), (response.status, response.changed, response.cellId, response.operationId));
        Assert.Equal(0, Assert.Single(response.items).quantity);
    }

    private static T RoundTrip<T>(T message) where T : Message
    {
        using var bytes = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(message, bytes, out string error), error);
        bytes.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(T), bytes, out var payload, out error), error);
        return Assert.IsType<T>(payload);
    }

    [DatabaseFact]
    [Trait("Category", "Database")]
    public Task SavesNewMovesAndEmptyLayoutsWithOptimisticVersionChecks() =>
        WithDatabase(async (_, manager) =>
        {
            var initial = manager.Get(1);
            Assert.Equal(TrapLayoutStatus.Success, initial.Status);
            Assert.Empty(initial.Layout.Placements);
            Assert.Equal(0UL, initial.Layout.Version);

            // Exercise the online read path, including invalidation after competing saves.
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(1, new Dictionary<int, long>());
            online.uPlayer.playerInfo = new Game.Datas.DBEntities.Player { id = 1, baseLevel = 11 };
            Assert.Empty(manager.Get(1).Layout.Placements);
            Assert.NotNull(online.uTrapLayout);
            var saves = await Task.WhenAll(Task.Run(() => manager.Save(1, 0, [new(1, [2, 1])])),
                Task.Run(() => manager.Save(1, 0, [new(1, [5, 6])])));
            var accepted = Assert.Single(saves, row => row.Status == TrapLayoutStatus.Success).Layout;
            Assert.Equal(1UL, accepted.Version);
            Assert.Single(saves, row => row.Status == TrapLayoutStatus.Conflict);
            Assert.Null(online.uTrapLayout);
            var firstView = manager.Get(1).Layout;
            firstView.Placements[0].CellIds[0] = -1;
            Assert.Equal(accepted.Placements[0].CellIds, manager.Get(1).Layout.Placements[0].CellIds);
            Assert.Equal(1UL, manager.Save(1, 0, [new(1, accepted.Placements[0].CellIds.Reverse().ToArray())]).Layout.Version);

            var moved = manager.Save(1, 1, [new(1, [3, 4])]);
            Assert.Equal(TrapLayoutStatus.Success, moved.Status);
            Assert.Equal(2UL, moved.Layout.Version);
            Assert.Equal(TrapLayoutStatus.WrongShape, manager.Save(1, 2, [new(1, [3, 5])]).Status);
            Assert.Equal(TrapLayoutStatus.LockedCell, manager.Save(1, 2, [new(1, [7, 8])]).Status);
            Assert.Equal(2UL, manager.Get(1).Layout.Version);
            Assert.Equal(TrapLayoutStatus.Success, manager.Save(1, 2, []).Status);
            Assert.Empty(manager.Get(1).Layout.Placements);
            Assert.Equal(3UL, manager.Get(1).Layout.Version);
        });

    [DatabaseFact]
    [Trait("Category", "Database")]
    public Task UnlockingSpecificCellsIsAtomicAndIndependentOfPlacementVersions() =>
        WithDatabase(async (db, manager) =>
        {
            const int gold = 10001;
            static string Op() => Guid.NewGuid().ToString("N");
            Task<long> Gold() => GachaMySqlTestEnvironment.ReadScalarAsync(db,
                "SELECT quantity FROM player_item WHERE player_id=1 AND item_id=10001");
            var online = GachaMySqlTestEnvironment.AddOnlinePlayer(1, new Dictionary<int, long> { [gold] = 2000 });
            online.uPlayer.playerInfo = new Game.Datas.DBEntities.Player { id = 1, baseLevel = 11 };
            var session = new IdSession { playerId = 1 };
            online.uPlayer.s = session;
            var controller = new TrapController();
            var request = new ReqUnlockTrapCell { cellId = 48, operationId = Op() };
            ResUnlockTrapCell Send(IdSession s) => RoundTrip(Assert.IsType<ResUnlockTrapCell>(
                controller.DoUnlockTrapCell(s, RoundTrip(request), 1)));
            Assert.Equal((int)TrapLayoutStatus.Unauthorized, Send(new IdSession { playerId = 1 }).status);
            Assert.Equal(TrapLayoutStatus.Invalid, manager.UnlockCell(1, 49, Op()).Status);
            Assert.Equal(TrapLayoutStatus.Invalid, manager.UnlockCell(1, 48, "bad").Status);
            var free = manager.UnlockCell(1, 6, Op());
            Assert.Equal(TrapLayoutStatus.Success, free.Status);
            Assert.False(free.Changed);
            Assert.Equal(6, manager.Get(1).Layout.OpenCells);
            Assert.Equal(2000, await Gold());

            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db,
                "CREATE TRIGGER fail_unlock BEFORE INSERT ON player_trap_operation FOR EACH ROW " +
                "SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='test transaction rollback'");
            Assert.Equal((int)TrapLayoutStatus.Failed, Send(session).status);
            Assert.Equal(2000, await Gold());
            Assert.DoesNotContain(48, manager.Get(1).Layout.UnlockedCellIds);
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db, "DROP TRIGGER fail_unlock");

            var purchased = Send(session);
            Assert.Equal((1, true, 48, request.operationId),
                (purchased.status, purchased.changed, purchased.cellId, purchased.operationId));
            Assert.Equal(1000, Assert.Single(purchased.items).quantity);
            Assert.Equal(1000, online.uItem.quantities[gold]);
            Assert.Equal(1000, await Gold());
            var layout = RoundTrip(Assert.IsType<ResGetTrapLayout>(controller.DoGetTrapLayout(session, new(), 1))).layout;
            Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 48 }, layout.unlockedCellIds);
            Assert.Equal(0UL, layout.version);
            Assert.True(Send(session).changed);
            Assert.Equal(TrapLayoutStatus.OperationConflict, manager.UnlockCell(1, 47, request.operationId).Status);
            Assert.Equal(TrapLayoutStatus.LockedCell, manager.Save(1, 0, [new(1, [47, 48])]).Status);

            var attempts = await Task.WhenAll(Task.Run(() => manager.UnlockCell(1, 47, Op())),
                Task.Run(() => manager.UnlockCell(1, 47, Op())));
            Assert.All(attempts, result => Assert.Equal(TrapLayoutStatus.Success, result.Status));
            Assert.Single(attempts, result => result.Changed);
            Assert.Equal(0, await Gold());
            Assert.Equal(0, online.uItem.quantities[gold]);
            Assert.True(Send(session).changed);
            Assert.Equal(0, online.uItem.quantities[gold]);
            Assert.Equal(2, await GachaMySqlTestEnvironment.ReadScalarAsync(db,
                "SELECT COUNT(*) FROM player_trap_operation WHERE player_id=1 AND operation_type=3 AND trap_id IN (47,48) " +
                "AND JSON_EXTRACT(item_changes_json,'$[0].Delta')=-1000"));
            string shortage = Op();
            Assert.Equal(TrapLayoutStatus.InsufficientItems, manager.UnlockCell(1, 7, shortage).Status);
            await GachaMySqlTestEnvironment.ExecuteNonQueryAsync(db,
                "UPDATE player_item SET quantity=1000 WHERE player_id=1 AND item_id=10001");
            Assert.Equal(TrapLayoutStatus.InsufficientItems, manager.UnlockCell(1, 7, shortage).Status);
            Assert.Equal(1000, await Gold());
            Assert.Equal(TrapLayoutStatus.Success, manager.Save(1, 0, [new(1, [47, 48])]).Status);
            online.uTrapLayout = null;
            var saved = manager.Get(1).Layout;
            Assert.Equal(1UL, saved.Version);
            Assert.Equal(new[] { 47, 48 }, Assert.Single(saved.Placements).CellIds);
            Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 47, 48 }, saved.UnlockedCellIds);
            Assert.Equal(TrapLayoutStatus.LockedCell, manager.Save(1, 1, [new(1, [7, 8])]).Status);
            Assert.True(manager.UnlockCell(1, 7, Op()).Changed);
            var extended = manager.Get(1).Layout;
            Assert.Equal(1UL, extended.Version);
            Assert.Equal(new[] { 47, 48 }, Assert.Single(extended.Placements).CellIds);
            Assert.Equal(TrapLayoutStatus.Success, manager.Save(1, 1, []).Status);
            Assert.Equal(new[] { 1, 2, 3, 4, 5, 6, 7, 47, 48 }, manager.Get(1).Layout.UnlockedCellIds);
            Assert.Equal(0, await Gold());
        });

    [DatabaseFact]
    [Trait("Category", "Database")]
    public Task MigratedLayoutRetainsOnlyPreviouslyOccupiedExtraCellsAfterClearing() =>
        WithDatabase((_, manager) =>
        {
            int[] expected = [1, 2, 3, 4, 5, 6, 19, 20];
            var original = manager.Get(2).Layout;
            Assert.Equal(5UL, original.Version);
            Assert.Equal(expected, original.UnlockedCellIds);
            Assert.Equal(new[] { 19, 20 }, Assert.Single(original.Placements).CellIds);
            Assert.Equal(TrapLayoutStatus.Success, manager.Save(2, 5, []).Status);
            var after = manager.Get(2).Layout;
            Assert.Empty(after.Placements);
            Assert.Equal(expected, after.UnlockedCellIds);
            Assert.Equal(TrapLayoutStatus.Success, manager.Save(2, 6, [new(1, [19, 20])]).Status);
            return Task.CompletedTask;
        });

    private static async Task WithDatabase(Func<MySqlConnection, GM_TrapLayoutMgr, Task> verify)
    {
        string database = "codex_traplayout_" + Guid.NewGuid().ToString("N");
        var settings = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var db = new MySqlConnection(settings.ConnectionString);
        await db.OpenAsync();
        var field = typeof(DBService).GetField("connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object previous = field.GetValue(DBService.Instance);
        object previousConfig = AppContext.GetData("APP_CONFIG_FILE");
        try
        {
            await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4; USE `{database}`");
            settings.Database = database;
            GachaMySqlTestEnvironment.InitializeServerServices(settings.ConnectionString);
            using var config = GM_ConfigMgr.Instance.Use(Load());
            string schema = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql/zombie_game.sql"));
            foreach (string table in new[] { "player", "player_item" })
            {
                var definition = Regex.Match(schema, $"CREATE TABLE IF NOT EXISTS `{table}` \\(.*?\\) ENGINE=[^;]+;", RegexOptions.Singleline);
                Assert.True(definition.Success, table);
                await Execute(definition.Value);
            }
            await Execute("INSERT INTO player(id,baseLevel) VALUES(1,11),(2,11);" +
                "INSERT INTO player_item(player_id,item_id,quantity) VALUES(1,10001,2000)");
            foreach (var migration in new[] { "20261207_004_player_trap.sql", "20261207_005_player_trap_layout.sql",
                         "20261216_001_business_item_snapshots.sql", "20261231_001_trap_grid_unlock.sql" })
            {
                string ddl = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql", migration));
                await Execute(ddl);
                await Execute(ddl);
                if (migration == "20261207_005_player_trap_layout.sql")
                    await Execute("""INSERT INTO player_trap_layout(player_id,placements_json,version) VALUES(2,'[{"TrapId":1,"CellIds":[19,20]}]',5)""");
            }
            await Execute("INSERT INTO player_trap(player_id,trap_id,level) VALUES(1,1,1),(2,1,1);");
            await verify(db, GM_TrapLayoutMgr.Instance);
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(1);
            field.SetValue(DBService.Instance, previous);
            AppContext.SetData("APP_CONFIG_FILE", previousConfig);
            ConfigurationManager.RefreshSection("appSettings");
            await Execute($"DROP DATABASE IF EXISTS `{database}`");
        }

        async Task Execute(string sql)
        {
            using var command = new MySqlCommand(sql, db);
            await command.ExecuteNonQueryAsync();
        }
    }
}
