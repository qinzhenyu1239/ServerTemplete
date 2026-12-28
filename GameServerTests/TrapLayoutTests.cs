using System.Configuration;
using System.Reflection;
using Framework.Core.Serializer;
using Framework.Core.Utils;
using Game.Core.Db;
using Game.Core.EntityMgr;
using Game.Core.GM_Trap;
using Game.Datas.Excels;
using Game.Datas.Messages;
using GameServerTests.Gacha;
using MySqlConnector;

namespace GameServerTests;

public sealed class TrapLayoutTests
{
    [Fact]
    public void ValidatesActualBoardIncludingTheFiveCellCross()
    {
        var configuration = Load();
        int width = ExcelUtils.GetConfigDatas<TrapGrid>(nameof(TrapGrid)).Count(cell => cell.Row == 0);
        var levels = new Dictionary<int, ushort> { [1] = 1, [4] = 1, [51] = 1, [66] = 1, [327] = 1 };
        var start = configuration.Snapshot(1, 0, []);
        var full = configuration.Snapshot(11, 0, []);
        Assert.Equal(4, start.OpenCells);
        Assert.Equal(32, full.OpenCells);
        Assert.Equal(TrapLayoutStatus.LockedCell, configuration.Validate(start, levels, [new(1, [1, 5])]));
        Assert.Equal(TrapLayoutStatus.Success, configuration.Validate(start, levels, [new(51, [1, 2])]));
        Assert.Equal(TrapLayoutStatus.Success, configuration.Validate(start, levels, [new(51, [1, 2]), new(1, [3, 4])]));
        Assert.Equal(TrapLayoutStatus.Success, configuration.Validate(full, levels, [new(1, [1, 2])]));
        Assert.Equal(TrapLayoutStatus.WrongShape, configuration.Validate(full, levels, [new(1, [1, 5])]));
        Assert.Equal(TrapLayoutStatus.Success, configuration.Validate(full, levels, [new(66, [1, width + 1])]));
        Assert.Equal(TrapLayoutStatus.Success, configuration.Validate(full with { PowerLimit = int.MaxValue }, levels,
            [new(327, [1, 2, 3, width + 1, width + 2, width + 3])]));
        Assert.Equal(TrapLayoutStatus.LockedCell, configuration.Validate(full, levels, [new(1, [1, 33])]));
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
        var cells = Enumerable.Range(0, 8 * width).Select(i => new TrapGrid
        {
            ID = i + 1, UnlockOrder = i + 1, Row = i / width, Column = i % width
        }).ToArray();
        LevelRole[] levels = [new() { ID = "1", TrapCount = "4", ElectricQuantity = "100" }];
        var grid = new TrapLayoutConfiguration(cells, levels, []);
        Assert.Equal(4, grid.Snapshot(1, 0, []).OpenCells);
        Assert.Throws<InvalidOperationException>(() => new TrapLayoutConfiguration(cells[..^1], levels, []));
        cells[0].Column = 1;
        Assert.Throws<InvalidOperationException>(() => new TrapLayoutConfiguration(cells, levels, []));
    }

    [Fact]
    public void LayoutProtocolPreservesVersionAndCellIds()
    {
        var request = new ReqSaveTrapLayout { expectedVersion = 9, placements = { new() { trapId = 4, cellIds = { 1, 2, 3, 6, 10 } } } };
        using var bytes = new MemoryStream();
        Assert.True(GoogleProtocolCodec.TrySerialize(request, bytes, out string error), error);
        bytes.Position = 0;
        Assert.True(GoogleProtocolCodec.TryDeserialize(typeof(ReqSaveTrapLayout), bytes, out var payload, out error), error);
        var decoded = Assert.IsType<ReqSaveTrapLayout>(payload);
        Assert.Equal(9UL, decoded.expectedVersion);
        Assert.Equal(new[] { 1, 2, 3, 6, 10 }, Assert.Single(decoded.placements).cellIds);
    }

    [DatabaseFact]
    public async Task SavesNewMovesAndEmptyLayoutsWithOptimisticVersionChecks()
    {
        string database = "codex_traplayout_" + Guid.NewGuid().ToString("N");
        var settings = new MySqlConnectionStringBuilder(GachaMySqlTestEnvironment.ReadConnectionString()) { Database = "" };
        await using var db = new MySqlConnection(settings.ConnectionString);
        await db.OpenAsync();
        var field = typeof(DBService).GetField("connGameDataStr", BindingFlags.Instance | BindingFlags.NonPublic)!;
        object previous = field.GetValue(DBService.Instance);
        var manager = GM_TrapLayoutMgr.Instance;
        try
        {
            await Execute($"CREATE DATABASE `{database}` CHARACTER SET utf8mb4; USE `{database}`");
            await Execute("CREATE TABLE player(id bigint PRIMARY KEY, baseLevel int NOT NULL);");
            foreach (var migration in new[] { "20261207_004_player_trap.sql", "20261207_005_player_trap_layout.sql" })
            {
                string ddl = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "sql", migration));
                await Execute(ddl);
                await Execute(ddl);
            }
            await Execute("INSERT INTO player VALUES(1,11); INSERT INTO player_trap(player_id,trap_id,level) VALUES(1,1,1);");
            settings.Database = database;
            field.SetValue(DBService.Instance, new ConnectionStringSettings("connGameDataStr", settings.ConnectionString));
            manager.Configure(Load());
            var initial = manager.Get(1);
            Assert.Equal(TrapLayoutStatus.Success, initial.Status);
            Assert.Empty(initial.Layout.Placements);
            Assert.Equal(0UL, initial.Layout.Version);

            // Exercise the online read path, including invalidation after competing saves.
            GM_EntityMgr.Instance.Init();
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
            Assert.Equal(TrapLayoutStatus.WrongShape, manager.Save(1, 2, [new(1, [3, 7])]).Status);
            Assert.Equal(2UL, manager.Get(1).Layout.Version);
            Assert.Equal(TrapLayoutStatus.Success, manager.Save(1, 2, []).Status);
            Assert.Empty(manager.Get(1).Layout.Placements);
            Assert.Equal(3UL, manager.Get(1).Layout.Version);
        }
        finally
        {
            GM_EntityMgr.Instance.RemovePlayer(1);
            field.SetValue(DBService.Instance, previous);
            await Execute($"DROP DATABASE IF EXISTS `{database}`");
        }

        async Task Execute(string sql)
        {
            using var command = new MySqlCommand(sql, db);
            await command.ExecuteNonQueryAsync();
        }
    }

    private static TrapLayoutConfiguration Load() => new(ExcelUtils.GetConfigDatas<TrapGrid>(nameof(TrapGrid)),
        ExcelUtils.GetConfigDatas<LevelRole>(nameof(LevelRole)), ExcelUtils.GetConfigDatas<Trap>(nameof(Trap)));
}
