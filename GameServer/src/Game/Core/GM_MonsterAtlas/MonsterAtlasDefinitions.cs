using System.Collections.Generic;
using System.Linq;
using Framework.Core.Idempotency;
using Game.Datas.Excels;

namespace Game.Core.GM_MonsterAtlas;

public readonly record struct MonsterEncounter(int MonsterId, int Wave);
public sealed record MonsterAtlasEntry(int AtlasId, long UnlockedAtUnix, bool HasNew = false);
public sealed record MonsterAtlasQueryResult(int Status, IReadOnlyList<MonsterAtlasEntry> Entries);

internal sealed class MonsterAtlasConfiguration
{
    internal IReadOnlyDictionary<int, string> Names { get; }
    private readonly Dictionary<int, int[]> atlasByMonster;
    private readonly HashSet<(int Type, int StageId, int Wave, int MonsterId)> spawns = new();

    internal MonsterAtlasConfiguration(IEnumerable<MonsterAtlas> atlas, IEnumerable<EnemyStageData> enemies, IEnumerable<Monster> monsters)
    {
        var rows = atlas.ToArray();
        Names = rows.ToDictionary(row => int.Parse(row.ID), row => row.Name_cn);
        atlasByMonster = rows.GroupBy(row => int.Parse(row.MonsterID))
            .ToDictionary(group => group.Key, group => group.Select(row => int.Parse(row.ID)).Distinct().OrderBy(id => id).ToArray());
        var byStatsId = monsters.ToDictionary(row => row.ID, row => row.MonsterID);
        foreach (var row in enemies)
        {
            string[] stage = row.StageID.Split('-');
            if (stage.Length != 2 || !int.TryParse(stage[0], out int stageId) ||
                !int.TryParse(stage[1], out int wave) || stageId <= 0 || wave <= 0 ||
                !int.TryParse(row.Type, out int type) || type is not (1 or 2) ||
                !byStatsId.TryGetValue(row.StatsID, out var monster))
                throw new System.InvalidOperationException($"Invalid monster spawn row {row.ID}.");

            if (int.Parse(row.CountMax) > 0 && int.TryParse(monster, out int monsterId) && atlasByMonster.ContainsKey(monsterId))
                spawns.Add((type, stageId, wave, monsterId));
        }

        if (atlasByMonster.Count == 0 || spawns.Count == 0)
            throw new System.InvalidOperationException("Monster atlas or spawn configuration is empty.");
    }

    internal int[] Resolve(int type, int stageId, int maximumWave, IReadOnlyList<MonsterEncounter> encounters) =>
        encounters.Where(row => row.Wave > 0 && row.Wave <= maximumWave &&
                spawns.Contains((type, stageId, row.Wave, row.MonsterId)))
            .SelectMany(row => atlasByMonster[row.MonsterId]).Distinct().OrderBy(id => id).ToArray();
}

internal static class MonsterAtlasSettlement
{
    internal const int MaxEncounters = 256;

    internal static string Hash(string kind, long battleId, int result, int wave, int elapsed,
        IReadOnlyList<MonsterEncounter> encounters)
    {
        if (encounters == null || encounters.Count == 0)
            return OperationRequestHasher.Compute(kind, battleId, result, wave, elapsed);

        string report = string.Join(",", encounters.Distinct().OrderBy(row => row.MonsterId).ThenBy(row => row.Wave)
            .Select(row => System.FormattableString.Invariant($"{row.MonsterId}:{row.Wave}")));
        return OperationRequestHasher.Compute(kind, battleId, result, wave, elapsed, report);
    }
}
