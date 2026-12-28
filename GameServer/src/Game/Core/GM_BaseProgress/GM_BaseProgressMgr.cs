using Game.Core.GM_Config;
using Game.Core.GM_AFK;
using Game.Core.GM_Task;
using System;
using System.Collections.Generic;
using System.Linq;
using Framework.Core.Utils;
using Game.Core.EntityMgr;
using Game.Datas.DBEntities;
using Game.Datas.Excels;
using SqlSugar;

namespace Game.Core.GM_BaseProgress;

public sealed record BaseProgress(int Level, long Exp, long ExpToNextLevel, int MaxLevel);

public sealed class GM_BaseProgressMgr
{
    public const int ExperienceItemId = 10004;
    public static GM_BaseProgressMgr Instance { get; } = new();

    private long[] thresholds
    { get => GM_ConfigMgr.Instance.Current.BaseThresholds; set => GM_ConfigMgr.Instance.Writable.BaseThresholds = value; }

    public void Init() => Configure(GM_ConfigMgr.Instance.GetAll<LevelRole>());

    internal void Configure(IEnumerable<LevelRole> rows)
    {
        var sorted = rows.Select(row => (Level: int.Parse(row.ID), Exp: long.Parse(row.Exp)))
            .OrderBy(row => row.Level).ToArray();
        if (sorted.Length == 0) throw new InvalidOperationException("LevelRole configuration is empty.");
        for (int i = 0; i < sorted.Length; i++)
            if (sorted[i].Level != i + 1 || sorted[i].Exp < 0 || i + 1 < sorted.Length && sorted[i].Exp == 0)
                throw new InvalidOperationException($"Invalid LevelRole configuration at level {i + 1}.");
        thresholds = sorted.Select(row => row.Exp).ToArray();
    }

    public BaseProgress Describe(Player player) => Calculate(player.baseLevel, player.base_exp, 0);

    internal int LockBaseLevel(SqlSugarClient db, long playerId) =>
        db.Ado.SqlQuery<int>("SELECT baseLevel FROM player WHERE id=@playerId FOR UPDATE",
            new { playerId }).Single();

    internal BaseProgress Calculate(int level, long current, long earned)
    {
        int max = thresholds.Length;
        if (level <= 0 || level > max || current < 0 || earned < 0)
            throw new InvalidOperationException("Invalid base progress or configuration.");
        long remaining = level == max ? 0 : checked(current + earned);
        while (level < max && remaining >= thresholds[level - 1])
        {
            remaining -= thresholds[level - 1];
            level++;
        }
        return level == max
            ? new BaseProgress(level, 0, 0, max)
            : new BaseProgress(level, remaining, thresholds[level - 1], max);
    }

    internal BaseProgress GrantExperienceLocked(SqlSugarClient db, long playerId, long amount)
    {
        var player = db.Ado.SqlQuery<Player>(
            "SELECT baseLevel,base_exp FROM player WHERE id=@playerId FOR UPDATE", new { playerId }).Single();
        BaseProgress next = Calculate(player.baseLevel, player.base_exp, amount);
        if (next.Level == player.baseLevel && next.Exp == player.base_exp) return next;
        int affected = db.Ado.ExecuteCommand("UPDATE player SET baseLevel=@level,base_exp=@exp WHERE id=@playerId",
            new { playerId, level = next.Level, exp = next.Exp });
        if (affected != 1) throw new InvalidOperationException("Failed to write base progression.");
        if (next.Level != player.baseLevel)
        {
            DateTime now = DateTime.UtcNow;
            GM_AFKMgr.Instance.OnLevelChangedLocked(db, playerId, player.baseLevel, next.Level, now);
            GM_TaskMgr.Instance.ApplyTaskProgressLocked(db, playerId, now, new TaskProgressEvent(1, next.Level));
        }
        return next;
    }

    internal static void SyncCommitted(long playerId, BaseProgress progress)
    {
        if (progress != null)
            GM_AccountEntityMgr.Instance.ApplyCommittedBaseProgress(playerId, progress.Level, progress.Exp);
    }
}
