using System;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace Game.Core.GM_AFK;

public sealed record AFKState(int StageId, DateTime StartTime, DateTime SettledAt,
    IReadOnlyDictionary<int, long> Rewards, long CycleId);

public static class AFKSettlement
{
    public static int Elapsed(AFKState state, DateTime now)
    {
        long seconds = (now - state.StartTime).Ticks / TimeSpan.TicksPerSecond;
        // A backwards clock adjustment cannot undo rewards already settled.
        return (int)Math.Clamp(seconds, SettledSeconds(state), AFKConfiguration.MaxSeconds);
    }

    public static int NextRewardSeconds(AFKConfiguration config, AFKState state, DateTime now)
    {
        int next = SettledSeconds(state) + config.Stages[state.StageId].IntervalSeconds;
        return next > AFKConfiguration.MaxSeconds ? 0 : Math.Max(0, next - Elapsed(state, now));
    }

    public static AFKState Settle(AFKConfiguration config, AFKState state, DateTime now,
        int? newStageId = null, Func<int> rollPercent = null)
    {
        int elapsed = Elapsed(state, now);
        int settled = SettledSeconds(state);
        int stageId = state.StageId;
        Dictionary<int, long> rewards = null;

        Accrue(config.Stages[stageId]);
        if (elapsed == AFKConfiguration.MaxSeconds)
            settled = elapsed; // Freeze any partial period before switching to a faster chapter.
        if (newStageId > stageId && config.Stages.TryGetValue(newStageId.Value, out AFKStage next))
        {
            stageId = newStageId.Value;
            // A shorter new interval may already fit in the old chapter's unused seconds.
            Accrue(next);
        }

        DateTime cursor = state.StartTime.AddSeconds(settled);
        if (stageId == state.StageId && cursor == state.SettledAt) return state;
        return state with { StageId = stageId, SettledAt = cursor, Rewards = rewards ?? state.Rewards };

        void Accrue(AFKStage stage)
        {
            int periods = (elapsed - settled) / stage.IntervalSeconds;
            if (periods == 0) return;
            settled += periods * stage.IntervalSeconds;
            rewards ??= new Dictionary<int, long>(state.Rewards);
            foreach (var pair in stage.Guaranteed)
                rewards[pair.Key] = checked(rewards.GetValueOrDefault(pair.Key) + pair.Value * periods);

            if (stage.RandomDrops.Count == 0) return;
            for (int period = 0; period < periods; period++)
            {
                // Preserve separate rolls even when multiple entries award the same item.
                foreach (var drop in stage.RandomDrops)
                {
                    int roll = rollPercent?.Invoke() ?? RandomNumberGenerator.GetInt32(100);
                    if (roll < drop.Probability)
                        rewards[drop.ItemId] = checked(rewards.GetValueOrDefault(drop.ItemId) + drop.Quantity);
                }
            }
        }
    }

    private static int SettledSeconds(AFKState state)
    {
        long ticks = (state.SettledAt - state.StartTime).Ticks;
        if (ticks < 0 || ticks > AFKConfiguration.MaxSeconds * TimeSpan.TicksPerSecond)
            throw new InvalidOperationException("AFK settlement cursor is outside the current cycle.");
        return (int)(ticks / TimeSpan.TicksPerSecond);
    }
}
