using System;
using System.Collections.Generic;
using System.Linq;
using Game.Datas.Excels;

namespace Game.Core.GM_Trap;

public enum TrapLayoutStatus
{
    Success = 1, InsufficientItems = -3, Conflict = -4, LockedTrap = -5, LockedCell = -6, OccupiedCell = -7,
    WrongShape = -8, OverPower = -9, Failed = -100, Invalid = -103, Unauthorized = -108, OperationConflict = -130
}

public sealed record TrapPlacement(int TrapId, int[] CellIds);
public sealed record TrapLayoutSnapshot(ulong Version, int[] UnlockedCellIds, int PowerLimit, TrapPlacement[] Placements)
{
    public int OpenCells => UnlockedCellIds.Length;
}
public sealed record TrapLayoutResult(TrapLayoutStatus Status, TrapLayoutSnapshot Layout = null);
public sealed record TrapCellUnlockResult(TrapLayoutStatus Status, int CellId, bool Changed = false, TrapItem[] Items = null);

internal sealed class TrapLayoutConfiguration
{
    private const int Rows = 8;
    internal const int CellLimit = Rows * 6;
    private sealed record Shape(int Height, int Width, int Size, int Power);
    // These legacy footprints list height before width. Match the placement prefab's collider.
    private static readonly HashSet<string> HeightFirstPrefabs = new(StringComparer.OrdinalIgnoreCase)
    {
        "trap_UI_trap_1305", "trap_UI_trap_1404", "trap_UI_trap_1406", "trap_UI_trap_1502",
        "trap_UI_trap_1503", "trap_UI_trap_1504", "trap_UI_trap_1506"
    };
    private readonly Dictionary<int, TrapGrid> cells;
    private readonly Dictionary<int, int> powerByBaseLevel;
    private readonly HashSet<int> defaultCells = new();
    private readonly Dictionary<int, TrapItem> unlockCosts = new();
    private readonly Dictionary<(int, int), Shape> traps;

    internal TrapLayoutConfiguration(IEnumerable<TrapGrid> grid, IEnumerable<LevelRole> levels,
        IEnumerable<Trap> definitions, Func<int, bool> itemExists = null)
    {
        cells = grid.ToDictionary(cell => cell.ID);
        int columns = cells.Count / Rows;
        if (columns is not (4 or 6) || cells.Count != Rows * columns ||
            !Enumerable.Range(1, cells.Count).All(cells.ContainsKey) ||
            !cells.Values.Select(cell => cell.UnlockOrder).OrderBy(order => order).SequenceEqual(Enumerable.Range(1, cells.Count)) ||
            cells.Values.Select(cell => (cell.Row, cell.Column)).Distinct().Count() != cells.Count ||
            cells.Values.Any(cell => cell.Row is < 0 or >= Rows || cell.Column < 0 || cell.Column >= columns))
            throw new InvalidOperationException("Invalid trap grid configuration.");
        foreach (var cell in cells.Values)
        {
            if (!bool.TryParse(cell.DefaultUnlock, out bool open))
                throw new InvalidOperationException($"TrapGrid {cell.ID} has invalid DefaultUnlock.");
            if (open)
            {
                defaultCells.Add(cell.ID);
                continue;
            }
            var cost = (cell.UnlockCost ?? "").Split(',');
            if (cost.Length != 2 || !int.TryParse(cost[0], out int itemId) || itemId != 10001 ||
                !long.TryParse(cost[1], out long gold) || gold <= 0 || itemExists?.Invoke(itemId) == false)
                throw new InvalidOperationException($"TrapGrid {cell.ID} must have a positive gold UnlockCost.");
            unlockCosts.Add(cell.ID, new TrapItem(itemId, gold));
        }
        powerByBaseLevel = levels.ToDictionary(row => int.Parse(row.ID), row => int.Parse(row.ElectricQuantity));
        if (powerByBaseLevel.Count == 0 || powerByBaseLevel.Values.Any(limit => limit < 0))
            throw new InvalidOperationException("Invalid trap deployment limits.");
        traps = definitions.ToDictionary(row => (int.Parse(row.TrapID), int.Parse(row.Level)), row =>
        {
            var sides = row.HorVer.Split('|');
            int first = int.Parse(sides[0]), second = int.Parse(sides[1]);
            bool heightFirst = HeightFirstPrefabs.Contains(row.PreUI);
            var shape = new Shape(heightFirst ? first : second, heightFirst ? second : first,
                int.Parse(row.Count), int.Parse(row.Cost));
            bool validSize = row.TrapID == "4" ? shape is { Height: 3, Width: 3, Size: 5 } : shape.Size == shape.Height * shape.Width;
            if (shape.Height <= 0 || shape.Width <= 0 || shape.Power < 0 || !validSize)
                throw new InvalidOperationException($"Invalid trap shape for {row.TrapID}/{row.Level}.");
            return shape;
        });
    }

    internal bool HasCell(int id) => cells.ContainsKey(id);
    internal TrapItem UnlockCost(int id) => unlockCosts.GetValueOrDefault(id);

    internal TrapLayoutSnapshot Snapshot(int baseLevel, ulong version, TrapPlacement[] placements,
        int[] unlockedCellIds = null)
    {
        var open = defaultCells.Union(unlockedCellIds ?? Array.Empty<int>()).Where(HasCell).OrderBy(id => id).ToArray();
        return new(version, open, powerByBaseLevel[baseLevel], placements);
    }

    internal TrapLayoutStatus Validate(TrapLayoutSnapshot snapshot, IReadOnlyDictionary<int, ushort> levels, TrapPlacement[] placements)
    {
        var usedTraps = new HashSet<int>();
        var usedCells = new HashSet<int>();
        long power = 0;
        foreach (var placement in placements)
        {
            if (placement == null || placement.TrapId <= 0 || !usedTraps.Add(placement.TrapId)) return TrapLayoutStatus.Invalid;
            if (!levels.TryGetValue(placement.TrapId, out ushort level) || !traps.TryGetValue((placement.TrapId, level), out var shape))
                return TrapLayoutStatus.LockedTrap;
            if (placement.CellIds == null || placement.CellIds.Length != shape.Size) return TrapLayoutStatus.WrongShape;
            var points = new List<TrapGrid>(shape.Size);
            foreach (int id in placement.CellIds)
            {
                if (!cells.TryGetValue(id, out var cell) || !snapshot.UnlockedCellIds.Contains(id)) return TrapLayoutStatus.LockedCell;
                if (!usedCells.Add(id)) return TrapLayoutStatus.OccupiedCell;
                points.Add(cell);
            }
            int top = points.Min(cell => cell.Row), left = points.Min(cell => cell.Column);
            if (points.Max(cell => cell.Row) - top + 1 != shape.Height || points.Max(cell => cell.Column) - left + 1 != shape.Width ||
                placement.TrapId == 4 && points.Any(cell => cell.Row != top + 1 && cell.Column != left + 1))
                return TrapLayoutStatus.WrongShape;
            power += shape.Power;
        }
        return power > snapshot.PowerLimit ? TrapLayoutStatus.OverPower : TrapLayoutStatus.Success;
    }
}
