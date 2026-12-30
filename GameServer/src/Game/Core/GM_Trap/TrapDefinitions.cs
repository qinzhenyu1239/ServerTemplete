using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.GM_Resonance;
using Game.Datas.Excels;

namespace Game.Core.GM_Trap;

public enum TrapStatus
{
    Success = 1, MaxLevel = -1, ChapterRequired = -2, InsufficientItems = -3, LevelChanged = -4,
    Failed = -100, Invalid = -103, Unauthorized = -108, OperationConflict = -130
}

public enum TrapOperation : short { Unlock = 1, Upgrade = 2 }
public sealed record TrapItem(int ItemId, long Quantity);
public sealed record TrapState(int TrapId, int Level, int MaxLevel, int ChapterType, int StageId, bool ChapterMet, TrapItem[] Costs);
public sealed record TrapCommand(long PlayerId, int TrapId, int ExpectedLevel, TrapOperation Operation, string OperationId);
public sealed record TrapResult(TrapStatus Status, TrapState Trap = null, TrapItem[] Items = null, int MissingItemId = 0);
public sealed record TrapQueryResult(TrapStatus Status, TrapState[] Traps = null);

internal sealed class TrapConfiguration
{
    private sealed record Definition(int Type, int Quality, int ChapterType, int StageId, TrapItem[] Unlock,
        TrapItem[][] Levels, long[] ResonanceExperience);
    private readonly Dictionary<int, Definition> traps;
    internal IEnumerable<int> TrapIds => traps.Keys.OrderBy(id => id);
    internal bool Contains(int id) => traps.ContainsKey(id);
    internal int Quality(int id) => traps[id].Quality;
    internal (int Type, int Quality)[] Deployment(IEnumerable<TrapPlacement> placements) =>
        placements.Select(p => p.TrapId).Distinct().Where(traps.ContainsKey)
            .Select(id => (traps[id].Type, traps[id].Quality)).ToArray();
    internal long ResonanceExperience(int id, int level) => traps[id].ResonanceExperience[level - 1];

    internal IReadOnlyDictionary<int, IReadOnlyList<Trap>> RowsById { get; }

    private static IReadOnlyDictionary<int, IReadOnlyList<Trap>> GroupRows(IEnumerable<Trap> rows) =>
        rows.GroupBy(row => Positive(row.TrapID)).ToDictionary(group => group.Key,
            group => (IReadOnlyList<Trap>)Array.AsReadOnly(group.OrderBy(row => Positive(row.Level)).ToArray()));

    internal TrapConfiguration(IEnumerable<Trap> rows)
    {
        RowsById = GroupRows(rows);
        traps = RowsById.ToDictionary(group => group.Key, group =>
        {
            var levels = group.Value;
            for (int index = 0; index < levels.Count; index++)
                if (Positive(levels[index].Level) != index + 1)
                    throw new InvalidOperationException($"Trap {group.Key} must have unique consecutive levels.");
            string[] chapter = (levels[0].Chapter ?? "").Trim().Split(',');
            int chapterType = 0, stageId = 0;
            if (chapter[0] != "0" && chapter[0] != "")
            {
                if (chapter.Length != 2 || !int.TryParse(chapter[0], out chapterType) || chapterType is not (1 or 2))
                    throw new FormatException($"Invalid chapter prerequisite for trap {group.Key}.");
                stageId = Positive(chapter[1]);
            }
            // Type and quality identify the trap, independently of its current upgrade level.
            int.TryParse(levels[0].Type, out int type);
            return new Definition(type, Positive(levels[0].TrapLevel), chapterType, stageId, Costs(levels[0].Unlock),
                levels.Select(row => Costs(row.Price)).ToArray(),
                levels.Select(row => GM_ResonanceMgr.ParseReward(row.ResonanceEXP)).ToArray());
        });
        if (traps.Count == 0) throw new InvalidOperationException("Trap configuration is empty.");
    }

    internal TrapState Describe(int id, int level, Func<int, int, bool> chapterMet)
    {
        var trap = traps[id];
        int maxLevel = trap.Levels.Length;
        if (level < 0 || level > maxLevel) throw new InvalidOperationException($"Invalid saved trap level {id}/{level}.");
        return new TrapState(id, level, maxLevel, trap.ChapterType, trap.StageId,
            level > 0 || trap.StageId == 0 || chapterMet(trap.ChapterType, trap.StageId),
            level == 0 ? trap.Unlock : level == maxLevel ? Array.Empty<TrapItem>() : trap.Levels[level - 1]);
    }

    private static int Positive(string text) => int.TryParse(text, out int number) && number > 0
        ? number : throw new FormatException($"Invalid trap configuration value '{text}'.");

    private static TrapItem[] Costs(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim() == "0") return Array.Empty<TrapItem>();
        var costs = new List<TrapItem>();
        foreach (string token in text.Split('|'))
        {
            string[] pair = token.Split(',');
            if (pair.Length != 2 || !long.TryParse(pair[1], out long amount) || amount < 0)
                throw new FormatException($"Invalid trap material '{token}'.");
            int id = Positive(pair[0]);
            if (amount > 0) costs.Add(new TrapItem(id, amount));
        }
        // Report shortages in configuration order, combining duplicate material requirements.
        return costs.GroupBy(item => item.ItemId)
            .Select(group => new TrapItem(group.Key, group.Sum(item => item.Quantity))).ToArray();
    }
}
