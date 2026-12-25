using System;
using System.Collections.Generic;
using System.Linq;
using Game.Core.GM_Resonance;
using Game.Datas.Excels;

namespace Game.Core.GM_SkillUpgrade;

public enum SkillUpgradeStatus
{
    Success = 1, Invalid = -103, Unauthorized = -108, Failed = -100,
    MaxLevel = -1, LevelRequired = -2, InsufficientItems = -3, LevelChanged = -4, OperationConflict = -130
}

public sealed record SkillCost(int ItemId, long Quantity);
public sealed record SkillState(int SkillId, int Level, int MaxLevel, int RequiredBaseLevel, SkillCost[] Costs)
{
    internal int FirstMissingItemId(IReadOnlyDictionary<int, long> quantities) =>
        Costs.FirstOrDefault(cost => quantities[cost.ItemId] < cost.Quantity)?.ItemId ?? 0;
}
public sealed record SkillUpgradeCommand(long PlayerId, int SkillId, int ExpectedLevel, string OperationId);
public sealed record SkillUpgradeResult(SkillUpgradeStatus Status, SkillState Skill = null, SkillCost[] Items = null,
    int MissingItemId = 0);
public sealed record SkillQueryResult(SkillUpgradeStatus Status, SkillState[] Skills = null);

internal sealed record SkillUpgradeLevel(int Level, int UnlockLevel, SkillCost[] Costs, long ResonanceExperience);
internal sealed class SkillUpgradeConfiguration
{
    private readonly Dictionary<int, SkillUpgradeLevel[]> skills;
    private readonly Dictionary<int, SkillState[]> descriptions;
    public IEnumerable<int> SkillIds { get; }
    public bool Contains(int id) => skills.ContainsKey(id);
    internal long ResonanceExperience(int id, int level) => skills[id][level - 1].ResonanceExperience;

    internal IReadOnlyDictionary<int, IReadOnlyList<SkillUpgrade>> RowsById { get; }

    private static IReadOnlyDictionary<int, IReadOnlyList<SkillUpgrade>> GroupRows(IEnumerable<SkillUpgrade> rows) =>
        rows.GroupBy(row => Positive(row.SkillID)).ToDictionary(group => group.Key,
            group => (IReadOnlyList<SkillUpgrade>)Array.AsReadOnly(group.OrderBy(row => Positive(row.Level)).ToArray()));

    public SkillUpgradeConfiguration(IEnumerable<SkillUpgrade> rows, Func<int, bool> hasItem)
    {
        RowsById = GroupRows(rows);
        skills = RowsById.ToDictionary(group => group.Key, group =>
        {
            var levels = group.Value.Select(row => new SkillUpgradeLevel(
                Positive(row.Level), Positive(row.Level_unlock), ParseCosts(row.ItemID, hasItem),
                GM_ResonanceMgr.ParseReward(row.ResonanceEXP))).ToArray();
            for (int index = 0; index < levels.Length; index++)
                if (levels[index].Level != index + 1 || (levels[index].Costs.Length == 0) != (index == levels.Length - 1))
                    throw new InvalidOperationException($"Invalid skill upgrade configuration for skill {group.Key}, level {index + 1}.");
            return levels;
        });
        if (skills.Count == 0) throw new InvalidOperationException("SkillUpgrade configuration is empty.");
        SkillIds = Array.AsReadOnly(skills.Keys.OrderBy(id => id).ToArray());
        descriptions = skills.ToDictionary(pair => pair.Key, pair => pair.Value.Select((row, index) =>
            new SkillState(pair.Key, index + 1, pair.Value.Length,
                index + 1 == pair.Value.Length ? 0 : Math.Max(row.UnlockLevel, pair.Value[index + 1].UnlockLevel),
                row.Costs)).ToArray());
    }

    public SkillState Describe(int skillId, int level)
    {
        var levels = descriptions[skillId];
        if (level < 1 || level > levels.Length)
            throw new InvalidOperationException($"Invalid saved skill level {skillId}/{level}.");
        return levels[level - 1];
    }

    private static int Positive(string value) =>
        int.TryParse(value, out int id) && id > 0 ? id : throw new FormatException($"Invalid skill configuration value: {value}");

    private static SkillCost[] ParseCosts(string value, Func<int, bool> hasItem)
    {
        if (string.IsNullOrWhiteSpace(value)) return Array.Empty<SkillCost>();
        var costs = new List<SkillCost>();
        foreach (string token in value.Split('|'))
        {
            string[] parts = token.Split(',');
            if (parts.Length != 2 || !long.TryParse(parts[1], out long quantity) || quantity <= 0)
                throw new FormatException($"Invalid skill upgrade cost: {token}");
            int id = Positive(parts[0]);
            if (!hasItem(id)) throw new FormatException($"Unknown skill upgrade item: {id}");
            costs.Add(new SkillCost(id, quantity));
        }
        // GroupBy preserves first occurrence, which determines shortage reporting order.
        return costs.GroupBy(cost => cost.ItemId)
            .Select(group => new SkillCost(group.Key, group.Sum(cost => cost.Quantity))).ToArray();
    }
}
