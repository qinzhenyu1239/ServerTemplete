using Game.Core.GM_Tower;
using Game.Datas.Excels;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Game.Core.GM_Talent
{
    public sealed class TalentConfiguration
    {
        private readonly IReadOnlyDictionary<int, IReadOnlyDictionary<int, TalentNodeDefinition>> seasons;
        private readonly IReadOnlyDictionary<int, TowerSeasonDefinition> towerSeasons;

        private TalentConfiguration(
            IReadOnlyDictionary<int, IReadOnlyDictionary<int, TalentNodeDefinition>> seasons,
            IReadOnlyDictionary<int, TowerSeasonDefinition> towerSeasons)
        {
            this.seasons = seasons;
            this.towerSeasons = towerSeasons;
        }

        public IReadOnlyDictionary<int, TalentNodeDefinition> GetSeason(int seasonId) =>
            seasons.TryGetValue(seasonId, out IReadOnlyDictionary<int, TalentNodeDefinition> result)
                ? result
                : null;

        public int GetPointItemId(int seasonId) =>
            towerSeasons.TryGetValue(seasonId, out TowerSeasonDefinition season) ? season.PointItemId : 0;

        public long GetPointItemMaximum(int seasonId) =>
            towerSeasons.TryGetValue(seasonId, out TowerSeasonDefinition season) ? season.PointItemMaximum : 0L;

        public bool Configured(int seasonId) => GetSeason(seasonId) != null && GetPointItemId(seasonId) > 0;

        public static TalentConfiguration Build(
            IReadOnlyCollection<Game.Datas.Excels.TalentTree> rows,
            IReadOnlyCollection<TowerSeasonDefinition> towerSeasons)
        {
            if (rows == null || towerSeasons == null) throw new ArgumentNullException();
            var parsed = rows.Select(Parse).ToArray();
            if (parsed.Length == 0)
                throw new InvalidOperationException("TalentTree configuration is empty.");
            if (parsed.GroupBy(node => (node.SeasonId, node.TalentId)).Any(group => group.Count() != 1))
                throw new InvalidOperationException("TalentTree contains duplicate Season/TalentID values.");
            if (parsed.Any(node => node.TreeType <= 0 || node.TreeId <= 0 ||
                node.TalentType is < 1 or > 2 || node.MaxLevel <= 0 || node.PointCost < 0))
                throw new InvalidOperationException("TalentTree contains invalid node values.");

            var definitions = new List<TalentNodeDefinition>();
            foreach (IGrouping<int, TalentNodeDefinition> season in parsed.GroupBy(node => node.SeasonId))
            {
                Dictionary<int, TalentNodeDefinition> byId = season.ToDictionary(node => node.TalentId);
                var parents = byId.Keys.ToDictionary(id => id, _ => new List<int>());
                foreach (TalentNodeDefinition node in byId.Values)
                {
                    foreach (int childId in node.Children)
                    {
                        if (!byId.TryGetValue(childId, out TalentNodeDefinition child) ||
                            child.TreeType != node.TreeType || child.TreeId != node.TreeId)
                            throw new InvalidOperationException(
                                $"TalentTree node {node.TalentId} references invalid child {childId}.");
                        parents[childId].Add(node.TalentId);
                    }
                }
                definitions.AddRange(byId.Values.Select(node => new TalentNodeDefinition
                {
                    SeasonId = node.SeasonId,
                    Name = node.Name,
                    TreeType = node.TreeType,
                    TreeId = node.TreeId,
                    TalentType = node.TalentType,
                    Floor = node.Floor,
                    TalentId = node.TalentId,
                    PointCost = node.PointCost,
                    MaxLevel = node.MaxLevel,
                    Children = node.Children,
                    Parents = parents[node.TalentId].Distinct().OrderBy(id => id).ToArray()
                }));
            }

            var towerSeasonDict = towerSeasons.ToDictionary(s => s.SeasonId);
            int[] talentSeasonIds = definitions.Select(d => d.SeasonId).Distinct().ToArray();
            int[] missing = talentSeasonIds.Where(id => !towerSeasonDict.ContainsKey(id)).ToArray();
            if (missing.Length > 0)
                throw new InvalidOperationException(
                    $"TalentTree references tower seasons not defined in TowerSeason: {string.Join(',', missing)}.");
            int[] noPointItem = talentSeasonIds
                .Where(id => towerSeasonDict.TryGetValue(id, out TowerSeasonDefinition s) && s.PointItemId <= 0)
                .ToArray();
            if (noPointItem.Length > 0)
                throw new InvalidOperationException(
                    $"TowerSeason does not define a PointItemId for talent seasons: {string.Join(',', noPointItem)}.");

            return new TalentConfiguration(
                definitions.GroupBy(node => node.SeasonId).ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyDictionary<int, TalentNodeDefinition>)group.ToDictionary(node => node.TalentId)),
                towerSeasonDict);
        }

        private static TalentNodeDefinition Parse(Game.Datas.Excels.TalentTree row)
        {
            int talentType = ParseInt(row.TalentType, "TalentTree.TalentType");
            return new TalentNodeDefinition
            {
                Name = row.Name,
                SeasonId = ParseInt(row.Season, "TalentTree.Season"),
                TreeType = ParseInt(row.TreeType, "TalentTree.TreeType"),
                TreeId = ParseInt(row.TreeID, "TalentTree.TreeID"),
                TalentType = talentType,
                Floor = ParseOptional(row.Floor, 0, "TalentTree.Floor"),
                TalentId = ParseInt(row.TalentID, "TalentTree.TalentID"),
                PointCost = ParseOptional(row.PointCost, 0, "TalentTree.PointCost"),
                MaxLevel = ParseOptional(row.TalentLv, talentType == 2 ? 1 : 0, "TalentTree.TalentLv"),
                Children = ParseIds(row.Unlock)
            };
        }

        private static int ParseInt(string value, string field)
        {
            if (!int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int result))
                throw new InvalidOperationException($"Invalid {field}: '{value}'.");
            return result;
        }

        private static int ParseOptional(string value, int fallback, string field) =>
            string.IsNullOrWhiteSpace(value) ? fallback : ParseInt(value, field);

        private static int[] ParseIds(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return Array.Empty<int>();
            return value.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(part => ParseInt(part, "TalentTree.Unlock"))
                .Distinct().OrderBy(id => id).ToArray();
        }
    }
}
