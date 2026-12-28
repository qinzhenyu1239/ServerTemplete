using Game.Datas.Excels;
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Game.Core.GM_AFK;

internal readonly record struct AFKDrop(int ItemId, int Quantity, int Probability);

public sealed class AFKStage
{
    public int IntervalSeconds { get; }
    public IReadOnlyDictionary<int, long> HourlyRewards { get; }
    internal IReadOnlyDictionary<int, long> Guaranteed { get; }
    internal IReadOnlyList<AFKDrop> RandomDrops { get; }

    internal AFKStage(int intervalSeconds, Dictionary<int, long> guaranteed, List<AFKDrop> randomDrops)
    {
        IntervalSeconds = intervalSeconds;
        Guaranteed = guaranteed.ToFrozenDictionary();
        HourlyRewards = guaranteed.ToFrozenDictionary(pair => pair.Key,
            pair => checked(pair.Value * 3600) / intervalSeconds);
        RandomDrops = randomDrops.AsReadOnly();
    }
}

public sealed class AFKConfiguration
{
    public const int MaxSeconds = 8 * 60 * 60;
    public int RequiredBaseLevel { get; }
    public IReadOnlyDictionary<int, AFKStage> Stages { get; }

    private AFKConfiguration(int requiredBaseLevel, Dictionary<int, AFKStage> stages)
    {
        RequiredBaseLevel = requiredBaseLevel;
        Stages = stages.ToFrozenDictionary();
    }

    internal static bool IsUnlock(FeatureUnlock row) => row.FeatureKey?.Trim() == "AFK";

    public static AFKConfiguration Build(IEnumerable<FeatureUnlock> unlocks, IEnumerable<ChapterOverall> chapters,
        IReadOnlyList<int> normalStageIds, Func<int, bool> hasItem)
    {
        var rows = unlocks.Where(IsUnlock).ToArray();
        if (rows.Length != 1)
            throw new InvalidOperationException($"featureunlock.json 需要且只能有一行 FeatureKey=AFK，实际有 {rows.Length} 行。");
        if (!Number(rows[0].BaseLevel, out int level) || level < 1)
            throw new InvalidOperationException($"featureunlock.json 中 AFK 行 ID={rows[0].ID} 的 BaseLevel 必须是正整数。");

        var active = normalStageIds.ToHashSet();
        if (active.Count == 0)
            throw new InvalidOperationException("AFK requires an active normal chapter.");
        var stages = new Dictionary<int, AFKStage>();
        foreach (var chapter in chapters)
        {
            if (chapter.Type?.Trim() != "1") continue;
            if (!Number(chapter.StageID, out int id) || id <= 0)
                throw new InvalidOperationException($"ChapterOverall row {chapter.ID} has an invalid StageID.");
            // Future stages without all battle checkpoints aren't active yet.
            if (!active.Contains(id)) continue;
            if (!stages.TryAdd(id, ParseStage(chapter, hasItem)))
                throw new InvalidOperationException($"Duplicate AFK chapter {id}.");
        }
        foreach (int id in active)
            if (!stages.ContainsKey(id))
                throw new InvalidOperationException($"Missing AFK configuration for normal chapter {id}.");
        return new AFKConfiguration(level, stages);
    }

    private static AFKStage ParseStage(ChapterOverall chapter, Func<int, bool> hasItem)
    {
        if (!Number(chapter.AFKRewardTime, out int interval) || interval is < 1 or > MaxSeconds)
            throw new InvalidOperationException($"Chapter {chapter.StageID} has invalid AFKRewardTime.");
        var guaranteed = new Dictionary<int, long>();
        var random = new List<AFKDrop>();
        foreach (string entry in (chapter.AFKReward ?? "").Split('|'))
        {
            string[] fields = entry.Split(',');
            if (fields.Length != 3 || !Number(fields[0], out int id) || id <= 0 || !hasItem(id) ||
                !Number(fields[1], out int quantity) || quantity <= 0 ||
                !Number(fields[2], out int probability) || probability is < 0 or > 100)
                throw new InvalidOperationException($"Chapter {chapter.StageID} has invalid AFKReward '{entry}'.");

            if (probability == 100)
                guaranteed[id] = checked(guaranteed.GetValueOrDefault(id) + quantity);
            else if (probability > 0)
                random.Add(new AFKDrop(id, quantity, probability));
        }
        // A full cycle must always be claimable, even when every random check fails.
        if (guaranteed.Count == 0)
            throw new InvalidOperationException($"Chapter {chapter.StageID} requires a guaranteed AFKReward.");
        return new AFKStage(interval, guaranteed, random);
    }

    private static bool Number(string value, out int result) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
}
