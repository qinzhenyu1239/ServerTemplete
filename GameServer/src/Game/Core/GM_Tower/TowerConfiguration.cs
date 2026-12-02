using Game.Datas.Excels;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Game.Core.GM_Tower
{
    public sealed class TowerConfiguration
    {
        private static readonly TimeSpan ChinaOffset = TimeSpan.FromHours(8);
        public IReadOnlyList<TowerSeasonDefinition> Seasons { get; init; }
        public IReadOnlyDictionary<int, TowerStageDefinition> Stages { get; init; }
        public IReadOnlyDictionary<int, IReadOnlyList<TowerRankRewardDefinition>> RankRewards { get; init; } =
            new Dictionary<int, IReadOnlyList<TowerRankRewardDefinition>>();
        public int MaxFloor => Stages.Count == 0 ? 0 : Stages.Keys.Max();

        public TowerSeasonDefinition GetCurrentSeason(DateTime utcNow) =>
            Seasons.SingleOrDefault(value => utcNow >= value.StartUtc && utcNow < value.EndUtc);

        public TowerSeasonDefinition GetSeason(int seasonId) =>
            Seasons.SingleOrDefault(value => value.SeasonId == seasonId);

        public TowerRankRewardDefinition GetRankReward(int seasonId, long rank) =>
            RankRewards.TryGetValue(seasonId, out IReadOnlyList<TowerRankRewardDefinition> rewards)
                ? rewards.SingleOrDefault(value => value.Contains(rank))
                : null;

        public TowerSeasonDefinition GetPreviousSeason(TowerSeasonDefinition season)
        {
            if (season == null) return null;
            int index = Seasons.Select((value, position) => new { value, position })
                .Where(entry => entry.value.SeasonId == season.SeasonId)
                .Select(entry => entry.position)
                .DefaultIfEmpty(-1)
                .Single();
            return index > 0 ? Seasons[index - 1] : null;
        }

        public static TowerConfiguration Build(
            IReadOnlyCollection<TowerSeason> seasons,
            IReadOnlyCollection<ChapterOverall> chapters,
            IReadOnlyCollection<Stagedrop> drops,
            Func<int, bool> hasDrop,
            Func<int, IReadOnlyCollection<int>> getDropItemIds = null,
            IReadOnlyCollection<RankReward> rankRewards = null,
            Func<int, bool> hasItem = null,
            IReadOnlyCollection<Item> itemRows = null)
        {
            if (seasons == null || chapters == null || drops == null || hasDrop == null)
                throw new ArgumentNullException();
            getDropItemIds ??= _ => Array.Empty<int>();
            hasItem ??= _ => true;
            itemRows ??= Array.Empty<Item>();
            var itemDict = itemRows
                .Where(row => row.id > 0)
                .ToDictionary(row => row.id);
            TowerSeasonDefinition[] parsedSeasons = seasons
                .Select(row => ParseSeason(row, itemDict, hasItem))
                .OrderBy(value => value.StartUtc).ToArray();
            if (parsedSeasons.Select(value => value.SeasonId).Distinct().Count() != parsedSeasons.Length)
                throw new InvalidOperationException("TowerSeason contains duplicate SeasonID values.");
            for (int index = 1; index < parsedSeasons.Length; index++)
                if (parsedSeasons[index].StartUtc < parsedSeasons[index - 1].EndUtc)
                    throw new InvalidOperationException("TowerSeason time ranges overlap.");

            int[] floors = chapters.Where(row => ParseInt(row.Type, "ChapterOverall.Type") == 2)
                .Select(row => ParseInt(row.StageID, "ChapterOverall.StageID"))
                .OrderBy(value => value).ToArray();
            if (floors.Length == 0 || !floors.SequenceEqual(Enumerable.Range(1, floors.Length)))
                throw new InvalidOperationException("Tower floors must be continuous and start at 1.");

            var rewardRows = drops.Where(row => ParseInt(row.Type, "Stagedrop.Type") == 2)
                .Select(row => new
                {
                    Floor = ParseInt(row.Stage_ID, "Stagedrop.Stage_ID"),
                    Wave = ParseInt(row.WaveID, "Stagedrop.WaveID"),
                    DropId = ParseInt(row.Drop_ID, "Stagedrop.Drop_ID")
                }).ToArray();
            if (rewardRows.Any(row => !floors.Contains(row.Floor) || !hasDrop(row.DropId)))
                throw new InvalidOperationException("Tower Stagedrop references an unknown floor or drop group.");
            Dictionary<int, TowerStageDefinition> stages = floors.ToDictionary(floor => floor,
                floor => new TowerStageDefinition
                {
                    Floor = floor,
                    ClearDropIds = rewardRows.Where(row => row.Floor == floor && row.Wave == 20)
                        .Select(row => row.DropId).ToArray()
                });
            int[] missingRewards = stages.Values.Where(stage => stage.ClearDropIds.Count == 0)
                .Select(stage => stage.Floor).ToArray();
            if (missingRewards.Length > 0)
                throw new InvalidOperationException(
                    $"Tower floors must define Type=2, WaveID=20 rewards: {string.Join(',', missingRewards)}.");
            int possibleRewardTypes = stages.Values.SelectMany(stage => stage.ClearDropIds)
                .SelectMany(getDropItemIds).Distinct().Count();
            if (possibleRewardTypes > 256)
                throw new InvalidOperationException(
                    $"Tower inheritance rewards contain {possibleRewardTypes} possible item types; maximum is 256.");
            IReadOnlyDictionary<int, IReadOnlyList<TowerRankRewardDefinition>> parsedRankRewards =
                BuildRankRewards(parsedSeasons, rankRewards, hasItem);
            return new TowerConfiguration
            {
                Seasons = parsedSeasons,
                Stages = stages,
                RankRewards = parsedRankRewards
            };
        }

        private static IReadOnlyDictionary<int, IReadOnlyList<TowerRankRewardDefinition>> BuildRankRewards(
            IReadOnlyCollection<TowerSeasonDefinition> seasons,
            IReadOnlyCollection<RankReward> rows,
            Func<int, bool> hasItem)
        {
            if (rows == null) return new Dictionary<int, IReadOnlyList<TowerRankRewardDefinition>>();
            if (hasItem == null) throw new ArgumentNullException(nameof(hasItem));
            var seasonIds = seasons.Select(value => value.SeasonId).ToHashSet();
            var definitions = new List<TowerRankRewardDefinition>();
            foreach (RankReward row in rows)
            {
                int seasonId = ParsePositiveInt(row.Season, $"RankReward[{row.ID}].Season");
                if (!seasonIds.Contains(seasonId))
                    throw new InvalidOperationException(
                        $"RankReward {row.ID} references unknown tower season {seasonId}.");
                (int minRank, int? maxRankExclusive) = ParseRankRange(row.Rank, row.ID);
                Dictionary<int, long> rewards = ParseRewards(row.Reward, row.ID, hasItem);
                definitions.Add(new TowerRankRewardDefinition
                {
                    SeasonId = seasonId,
                    MinRank = minRank,
                    MaxRankExclusive = maxRankExclusive,
                    Rewards = rewards
                });
            }

            var result = new Dictionary<int, IReadOnlyList<TowerRankRewardDefinition>>();
            foreach (TowerSeasonDefinition season in seasons)
            {
                TowerRankRewardDefinition[] values = definitions
                    .Where(value => value.SeasonId == season.SeasonId)
                    .OrderBy(value => value.MinRank).ToArray();
                if (values.Length == 0)
                    throw new InvalidOperationException(
                        $"Tower season {season.SeasonId} has no RankReward configuration.");
                int expectedMin = 1;
                for (int index = 0; index < values.Length; index++)
                {
                    TowerRankRewardDefinition value = values[index];
                    if (value.MinRank != expectedMin)
                        throw new InvalidOperationException(
                            $"Tower season {season.SeasonId} RankReward ranges overlap or have a gap at rank {expectedMin}.");
                    if (!value.MaxRankExclusive.HasValue)
                    {
                        if (index != values.Length - 1)
                            throw new InvalidOperationException(
                                $"Tower season {season.SeasonId} has a non-final open-ended RankReward range.");
                        expectedMin = int.MaxValue;
                    }
                    else expectedMin = value.MaxRankExclusive.Value;
                }
                if (values[^1].MaxRankExclusive.HasValue)
                    throw new InvalidOperationException(
                        $"Tower season {season.SeasonId} RankReward must end with an open-ended range.");
                result.Add(season.SeasonId, values);
            }
            return result;
        }

        private static (int MinRank, int? MaxRankExclusive) ParseRankRange(string value, string id)
        {
            string rank = value?.Trim();
            if (string.IsNullOrWhiteSpace(rank))
                throw new InvalidOperationException($"RankReward {id} has an empty rank range.");
            if (rank.EndsWith('+'))
                return (ParsePositiveInt(rank[..^1], $"RankReward[{id}].Rank"), null);
            string[] range = rank.Split(',', StringSplitOptions.TrimEntries);
            int min = ParsePositiveInt(range[0], $"RankReward[{id}].Rank");
            if (range.Length == 1) return (min, checked(min + 1));
            if (range.Length != 2)
                throw new InvalidOperationException($"Invalid RankReward range: {rank}");
            int maxExclusive = ParsePositiveInt(range[1], $"RankReward[{id}].Rank");
            if (maxExclusive <= min)
                throw new InvalidOperationException($"Invalid RankReward range: {rank}");
            return (min, maxExclusive);
        }

        private static Dictionary<int, long> ParseRewards(
            string value, string id, Func<int, bool> hasItem)
        {
            var result = new Dictionary<int, long>();
            foreach (string entry in (value ?? string.Empty).Split('|',
                         StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string[] pair = entry.Split(',', StringSplitOptions.TrimEntries);
                if (pair.Length != 2 || !int.TryParse(pair[0], out int itemId) || itemId <= 0 ||
                    !long.TryParse(pair[1], out long quantity) || quantity <= 0 || !hasItem(itemId))
                    throw new InvalidOperationException(
                        $"RankReward {id} contains invalid reward entry: {entry}");
                result.TryGetValue(itemId, out long existing);
                result[itemId] = checked(existing + quantity);
            }
            if (result.Count == 0 || result.Count > 256)
                throw new InvalidOperationException(
                    $"RankReward {id} must contain 1-256 reward item types.");
            return result;
        }

        private static int ParsePositiveInt(string value, string field)
        {
            if (int.TryParse(value?.Trim(), out int parsed) && parsed > 0) return parsed;
            throw new InvalidOperationException($"Invalid {field}: {value}");
        }

        private static TowerSeasonDefinition ParseSeason(TowerSeason row,
            IReadOnlyDictionary<int, Item> items, Func<int, bool> hasItem)
        {
            int seasonId = ParseInt(row.SeasonID, "TowerSeason.SeasonID");
            int openLevel = ParseInt(row.Activity_OpenLevel, "TowerSeason.Activity_OpenLevel");
            int pointItemId = ParsePositiveInt(row.ItemID, $"TowerSeason[{row.ID}].ItemID");
            if (!hasItem(pointItemId))
                throw new InvalidOperationException(
                    $"TowerSeason {seasonId} references unknown talent point item {pointItemId}.");
            long pointItemMaximum = items.TryGetValue(pointItemId, out Item item) && item != null
                ? (long)item.ItemMAX
                : 0L;
            DateTime start = ParseDate(row.Start_Time, false);
            DateTime end = ParseDate(row.End_Time, true);
            if (end <= start) throw new InvalidOperationException($"Tower season {seasonId} has an invalid range.");
            return new TowerSeasonDefinition
            {
                SeasonId = seasonId,
                Name = row.SeasonName?.Trim() ?? string.Empty,
                OpenLevel = Math.Max(1, openLevel),
                StartUtc = start,
                EndUtc = end,
                PointItemId = pointItemId,
                PointItemMaximum = pointItemMaximum
            };
        }

        private static DateTime ParseDate(string value, bool inclusiveEnd)
        {
            if (!DateTime.TryParseExact(value?.Trim(), "yyyy.M.d", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateTime date))
                throw new InvalidOperationException($"Invalid TowerSeason date: {value}");
            DateTimeOffset local = new(date.Year, date.Month, date.Day, 5, 0, 0, ChinaOffset);
            if (inclusiveEnd) local = local.AddDays(1);
            return local.UtcDateTime;
        }

        private static int ParseInt(string value, string field)
        {
            if (int.TryParse(value?.Trim(), out int parsed) && parsed >= 0) return parsed;
            throw new InvalidOperationException($"Invalid {field}: {value}");
        }
    }
}
