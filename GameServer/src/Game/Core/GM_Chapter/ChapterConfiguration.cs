using Game.Core.GM_Item;
using Game.Datas.Excels;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Game.Core.GM_Chapter
{
    public sealed class ChapterConfiguration
    {
        private static readonly int[] RewardCheckpointWaves = { 1, 6, 13, 19, 20 };

        public IReadOnlyDictionary<int, ChapterStageDefinition> Stages { get; init; }
        public IReadOnlyDictionary<int, int> NightmareByNormal { get; init; }
        public IReadOnlyList<int> NormalStageIds { get; init; }
        public IReadOnlyDictionary<int, int> SweepDropByStage { get; init; }

        public static ChapterConfiguration Build(
            IReadOnlyCollection<ChapterOverall> chapters,
            IReadOnlyCollection<Stagedrop> drops,
            Func<int, bool> hasDrop) =>
            Build(chapters, drops, Array.Empty<Sweepdrop>(), hasDrop);

        public static ChapterConfiguration Build(
            IReadOnlyCollection<ChapterOverall> chapters,
            IReadOnlyCollection<Stagedrop> drops,
            IReadOnlyCollection<Sweepdrop> sweepDrops,
            Func<int, bool> hasDrop)
        {
            if (chapters == null || drops == null || sweepDrops == null || hasDrop == null)
                throw new ArgumentNullException();

            Dictionary<int, int> sweepDropByStage = sweepDrops
                .Where(row => Parse(row.Type, "Type", row.ID) == 1)
                .ToDictionary(
                    row => Parse(row.Stage_ID, "Stage_ID", row.ID),
                    row => Parse(row.Drop_ID, "Drop_ID", row.ID));
            if (sweepDropByStage.Values.Any(dropId => !hasDrop(dropId)))
                throw new InvalidOperationException("Sweepdrop references an unknown drop group.");

            var chapterRows = chapters.Where(row => Parse(row.Type, "Type", row.ID) == 1)
                .ToDictionary(row => Parse(row.StageID, "StageID", row.ID));
            var rewardRows = drops.Where(row => Parse(row.Type, "Type", row.ID) == 1)
                .Select(row => new
                {
                    StageId = Parse(row.Stage_ID, "Stage_ID", row.ID),
                    Wave = Parse(row.WaveID, "WaveID", row.ID),
                    DropId = Parse(row.Drop_ID, "Drop_ID", row.ID)
                }).ToArray();
            var stages = new Dictionary<int, ChapterStageDefinition>();
            var nightmareByNormal = new Dictionary<int, int>();
            foreach (ChapterOverall row in chapterRows.Values)
            {
                int normalId = Parse(row.StageID, "StageID", row.ID);
                int nightmareId = Parse(row.NightmareStageID, "NightmareStageID", row.ID);
                nightmareByNormal.Add(normalId, nightmareId);
                AddStage(normalId, normalId, false, row.Physical_Output);
                AddStage(nightmareId, normalId, true, row.Vit_Output);
            }

            if (rewardRows.Any(row => !stages.ContainsKey(row.StageId)))
                throw new InvalidOperationException("Stagedrop references a stage outside ChapterOverall.");

            // Future ChapterOverall rows stay closed until all five reward checkpoints exist.
            int[] configuredIds = rewardRows.GroupBy(row => row.StageId)
                .Where(group => group.Select(row => row.Wave).Distinct().OrderBy(wave => wave)
                    .SequenceEqual(RewardCheckpointWaves))
                .Select(group => group.Key).ToArray();
            stages = stages.Where(pair => configuredIds.Contains(pair.Key))
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            nightmareByNormal = nightmareByNormal
                .Where(pair => stages.ContainsKey(pair.Key) && stages.ContainsKey(pair.Value))
                .ToDictionary(pair => pair.Key, pair => pair.Value);

            return new ChapterConfiguration
            {
                Stages = stages,
                NightmareByNormal = nightmareByNormal,
                NormalStageIds = stages.Values.Where(stage => !stage.IsNightmare)
                    .Select(stage => stage.StageId).OrderBy(id => id).ToArray(),
                SweepDropByStage = sweepDropByStage
            };

            void AddStage(int stageId, int normalId, bool nightmare, string payment)
            {
                var stageRewards = rewardRows.Where(reward => reward.StageId == stageId)
                    .OrderBy(reward => reward.Wave).ToArray();
                if (stageRewards.Length == 0)
                {
                    stages.Add(stageId, new ChapterStageDefinition
                    {
                        StageId = stageId, NormalStageId = normalId, IsNightmare = nightmare,
                        DropsByWave = new Dictionary<int, IReadOnlyList<int>>()
                    });
                    return;
                }
                int[] distinctWaves = stageRewards.Select(reward => reward.Wave)
                    .Distinct().OrderBy(wave => wave).ToArray();
                if (!distinctWaves.SequenceEqual(RewardCheckpointWaves))
                {
                    stages.Add(stageId, new ChapterStageDefinition
                    {
                        StageId = stageId, NormalStageId = normalId, IsNightmare = nightmare,
                        DropsByWave = new Dictionary<int, IReadOnlyList<int>>()
                    });
                    return;
                }
                if (stageRewards.Any(reward => !hasDrop(reward.DropId)))
                    throw new InvalidOperationException($"Stage {stageId} references an unknown drop group.");
                (int cost, int itemId) = ParsePayment(payment, stageId);
                stages.Add(stageId, new ChapterStageDefinition
                {
                    StageId = stageId,
                    NormalStageId = normalId,
                    IsNightmare = nightmare,
                    StaminaItemId = itemId,
                    StaminaCost = cost,
                    MaxWave = RewardCheckpointWaves[^1],
                    DropsByWave = stageRewards.GroupBy(reward => reward.Wave)
                        .ToDictionary(group => group.Key,
                            group => (IReadOnlyList<int>)group.Select(reward => reward.DropId).ToArray())
                });
            }
        }

        internal bool IsUnlocked(ChapterStageDefinition stage, int mainStage, Func<int, bool> isCleared)
        {
            int frontier = Math.Max(1, mainStage);
            if (stage.IsNightmare)
                return NightmareByNormal.TryGetValue(stage.NormalStageId, out int paired) &&
                    paired == stage.StageId && (stage.NormalStageId < frontier || isCleared(stage.NormalStageId));

            if (stage.StageId <= frontier) return true;
            int index = NormalStageIds.IndexOf(stage.StageId);
            return index == 0 || (index > 0 && isCleared(NormalStageIds[index - 1]));
        }

        public IReadOnlyList<int> GetUnlocked(
            IEnumerable<ChapterProgressSnapshot> progress, int mainStage = 1)
        {
            var unlocked = new HashSet<int>();
            if (NormalStageIds.Count > 0) unlocked.Add(NormalStageIds[0]);
            foreach (int normalId in NormalStageIds.Where(id => id <= Math.Max(1, mainStage)))
                unlocked.Add(normalId);
            foreach (int clearedNormalId in NormalStageIds.Where(id => id < Math.Max(1, mainStage)))
                if (NightmareByNormal.TryGetValue(clearedNormalId, out int legacyNightmareId))
                    unlocked.Add(legacyNightmareId);
            foreach (ChapterProgressSnapshot entry in progress.Where(item => item.ClearedAt != null))
            {
                if (!Stages.TryGetValue(entry.StageId, out ChapterStageDefinition stage) || stage.IsNightmare)
                    continue;
                int index = NormalStageIds.IndexOf(stage.StageId);
                if (index >= 0 && index + 1 < NormalStageIds.Count) unlocked.Add(NormalStageIds[index + 1]);
                if (NightmareByNormal.TryGetValue(stage.StageId, out int nightmareId)) unlocked.Add(nightmareId);
            }
            return unlocked.OrderBy(id => id).ToArray();
        }

        public int GetNextNormal(int stageId)
        {
            int index = NormalStageIds.IndexOf(stageId);
            return index >= 0 && index + 1 < NormalStageIds.Count ? NormalStageIds[index + 1] : stageId;
        }

        private static (int Cost, int ItemId) ParsePayment(string value, int stageId)
        {
            string[] parts = value?.Split(',');
            if (parts?.Length != 2 || !int.TryParse(parts[0], out int cost) || cost < 0 ||
                !int.TryParse(parts[1], out int itemId) || itemId <= 0)
                throw new InvalidOperationException($"Stage {stageId} has invalid stamina configuration.");
            return (cost, itemId);
        }

        private static int Parse(string value, string field, string row)
        {
            if (int.TryParse(value?.Trim(), out int parsed) && parsed >= 0) return parsed;
            throw new InvalidOperationException($"Invalid {field} in row {row}.");
        }
    }

    internal static class ChapterListExtensions
    {
        public static int IndexOf(this IReadOnlyList<int> source, int value)
        {
            for (int index = 0; index < source.Count; index++)
                if (source[index] == value) return index;
            return -1;
        }
    }
}
