using System;
using System.Text.Json;

namespace Game.Core.GM_PlayerAdmin;

internal sealed record ItemOption(int Id, string Name);

internal sealed class InvalidResourceFilterException : Exception { }

internal sealed record ResourceFilter(int ItemId, string Name, int Type, int Source, DateOnly Start, DateOnly End,
    int Direction = 0)
{
    // Older admin builds index a fixed 18-entry list and can only render income.
    private bool LegacyIncome { get; init; }

    internal static ResourceFilter Parse(string json, bool income)
    {
        ResourceFilter f;
        try
        {
            using var document = JsonDocument.Parse(json);
            f = document.RootElement.Deserialize<ResourceFilter>();
            if (f != null && income && !document.RootElement.TryGetProperty(nameof(Direction), out _))
                f = f with { LegacyIncome = true };
        }
        catch (JsonException) { throw new InvalidResourceFilterException(); }
        if (f == null || f.ItemId < 0 || f.Name?.Length > 64 || f.Type is < 0 or > 9 ||
            f.Direction is < 0 or > 3 || f.Source < 0 || f.Source > (f.LegacyIncome ? 18 : 38) ||
            (income && (f.Start.Year < 1970 || f.End.Year > 9998 || f.End < f.Start)))
            throw new InvalidResourceFilterException();
        return f with { Name = f.Name?.Trim() ?? "" };
    }

    internal bool Includes(int source) => (Source == 0 || Source == source) &&
        (!LegacyIncome || source <= 18) && (Direction == 0 || Direction == DirectionOf(source));

    // 1 = gain, 2 = spend, 3 = expired activity points.
    internal static int DirectionOf(int source) => source <= 20 ? 1 : source <= 35 ? 2 : 3;

    internal bool Matches(int id, string name) => (ItemId == 0 || ItemId == id) &&
        (string.IsNullOrEmpty(Name) || name.Contains(Name, StringComparison.OrdinalIgnoreCase));

    internal static DateTime Utc(DateOnly day) => day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-8);
}
