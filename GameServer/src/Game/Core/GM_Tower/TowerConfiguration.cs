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
        public int MaxFloor => Stages.Count == 0 ? 0 : Stages.Keys.Max();

        public TowerSeasonDefinition GetCurrentSeason(DateTime utcNow) =>
            Seasons.SingleOrDefault(value => utcNow >= value.StartUtc && utcNow < value.EndUtc);

        public TowerSeasonDefinition GetSeason(int seasonId) =>
            Seasons.SingleOrDefault(value => value.SeasonId == seasonId);

        public static TowerConfiguration Build(
            IReadOnlyCollection<TowerSeason> seasons,
            IReadOnlyCollection<ChapterOverall> chapters,
            IReadOnlyCollection<Stagedrop> drops,
            Func<int, bool> hasDrop)
        {
            if (seasons == null || chapters == null || drops == null || hasDrop == null)
                throw new ArgumentNullException();
            TowerSeasonDefinition[] parsedSeasons = seasons.Select(ParseSeason)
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
            return new TowerConfiguration
            {
                Seasons = parsedSeasons,
                Stages = floors.ToDictionary(floor => floor, floor => new TowerStageDefinition
                {
                    Floor = floor,
                    ClearDropIds = rewardRows.Where(row => row.Floor == floor && row.Wave == 20)
                        .Select(row => row.DropId).ToArray()
                })
            };
        }

        private static TowerSeasonDefinition ParseSeason(TowerSeason row)
        {
            int seasonId = ParseInt(row.SeasonID, "TowerSeason.SeasonID");
            int openLevel = ParseInt(row.Activity_OpenLevel, "TowerSeason.Activity_OpenLevel");
            DateTime start = ParseDate(row.Start_Time, false);
            DateTime end = ParseDate(row.End_Time, true);
            if (end <= start) throw new InvalidOperationException($"Tower season {seasonId} has an invalid range.");
            return new TowerSeasonDefinition
            {
                SeasonId = seasonId,
                Name = row.SeasonName?.Trim() ?? string.Empty,
                OpenLevel = Math.Max(1, openLevel),
                StartUtc = start,
                EndUtc = end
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
