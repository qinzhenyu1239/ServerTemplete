using Game.Core.GM_Config;
using System;
using System.Linq;
using System.Collections.Generic;
using Framework.Core.Utils;
using Game.Core.EntityMgr;
using Game.Datas.DBEntities;
using Game.Datas.Excels;
using SqlSugar;

namespace Game.Core.GM_Resonance;

internal static class GM_ResonanceMgr
{
    private static long[] Thresholds => GM_ConfigMgr.Instance.Current.ResonanceThresholds.Value;

    internal static void Init() => _ = Thresholds;

    internal static long ParseReward(string value) =>
        string.IsNullOrWhiteSpace(value) ? 0 : ParseExperience(value);

    internal static void GrantExperienceLocked(SqlSugarClient db, Player player, long earned)
    {
        long experience = checked(player.resonance_exp + earned);
        int level = 0;
        long[] thresholds = Thresholds;
        while (level + 1 < thresholds.Length && experience >= thresholds[level])
            level++;

        if (experience == player.resonance_exp && level == player.resonanceLevel) return;
        if (db.Ado.ExecuteCommand("UPDATE player SET resonance_exp=@experience,resonanceLevel=@level WHERE id=@playerId",
                new { experience, level, playerId = player.id }) != 1)
            throw new InvalidOperationException("Failed to write resonance progression.");
        player.resonance_exp = experience;
        player.resonanceLevel = level;
    }

    internal static void SyncCommitted(Player player) =>
        GM_AccountEntityMgr.Instance.ApplyCommittedResonanceProgress(player.id, player.resonanceLevel, player.resonance_exp);

    internal static long[] LoadThresholds(IReadOnlyList<ResonanceLv> rows)
    {
        var levels = rows
            .Select(row => (Level: int.Parse(row.ID), Experience: ParseExperience(row.ResonanceEXP)))
            .OrderBy(row => row.Level).ToArray();
        if (levels.Length == 0) throw new InvalidOperationException("ResonanceLv configuration is empty.");
        for (int level = 0; level < levels.Length; level++)
            if (levels[level].Level != level || level > 0 && levels[level].Experience < levels[level - 1].Experience)
                throw new InvalidOperationException($"Invalid ResonanceLv configuration at level {level}.");
        return levels.Select(row => row.Experience).ToArray();
    }

    private static long ParseExperience(string value) =>
        long.TryParse(value, out long experience) && experience >= 0
            ? experience : throw new FormatException($"Invalid ResonanceEXP value '{value}'.");
}
