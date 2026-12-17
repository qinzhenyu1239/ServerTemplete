using System;
using System.Text.Json;

namespace Game.Core.GM_PlayerAdmin;

internal sealed record ItemOption(int Id, string Name);

internal sealed class InvalidResourceFilterException : Exception { }

internal sealed record ResourceFilter(int ItemId, string Name, int Type, int Source, DateOnly Start, DateOnly End)
{
    internal static ResourceFilter Parse(string json, bool income)
    {
        ResourceFilter f;
        try { f = JsonSerializer.Deserialize<ResourceFilter>(json); }
        catch (JsonException) { throw new InvalidResourceFilterException(); }
        if (f == null || f.ItemId < 0 || f.Name?.Length > 64 || f.Type is < 0 or > 9 ||
            f.Source is < 0 or > 18 || (income && (f.Start.Year < 1970 || f.End.Year > 9998 || f.End < f.Start)))
            throw new InvalidResourceFilterException();
        return f with { Name = f.Name?.Trim() ?? "" };
    }

    internal bool Matches(int id, string name) => (ItemId == 0 || ItemId == id) &&
        (string.IsNullOrEmpty(Name) || name.Contains(Name, StringComparison.OrdinalIgnoreCase));

    internal static DateTime Utc(DateOnly day) => day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-8);
}
