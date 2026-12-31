using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.DeoVr;

/// <summary>A DeoVR group as the Settings page and the /deovr list see it: its stored filter
/// already deserialized.</summary>
public sealed record DeoVrGroupDefinition(int Id, string Name, MovieGridFilter Filter, MovieGridSort Sort);

/// <summary>A group's MovieGridFilter stored as JSON: a <c>"v"</c> format version followed by the filter's
/// properties under their C# names, enums by name so reordering an enum can't silently change a saved group.
/// Version 1 is the record's shape as it was when the version was introduced, which is also what groups saved
/// before it hold (without the <c>"v"</c>), so both read the same way. Version 2 holds several libraries
/// (<c>"Libraries"</c>) where version 1 held one (<c>"Library"</c>). Renaming a property or an enum member of
/// <see cref="MovieGridFilter"/> changes this stored format: bump <see cref="CurrentVersion"/> and convert the
/// older shape in <see cref="Deserialize"/> (DeoVrGroupFilterTests pins the names). Unreadable JSON reads as no filter.</summary>
public static class DeoVrGroupFilter
{
    public const int CurrentVersion = 2;
    private const string VersionProperty = "v";

    private static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() } };

    public static string Serialize(MovieGridFilter filter)
    {
        var json = new JsonObject { [VersionProperty] = CurrentVersion };
        foreach (var (name, value) in JsonSerializer.SerializeToNode(filter, Options)!.AsObject().ToList())
        {
            json[name] = value?.DeepClone();
        }
        return json.ToJsonString();
    }

    public static MovieGridFilter Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new MovieGridFilter();
        try
        {
            if (JsonNode.Parse(json) is not JsonObject stored) return new MovieGridFilter();
            // No "v" is a group saved before the format was versioned: the same shape as version 1.
            stored.Remove(VersionProperty);
            MigrateSingleLibrary(stored);
            return MigrateLegacyFeatures(stored.Deserialize<MovieGridFilter>(Options) ?? new MovieGridFilter());
        }
        catch (JsonException)
        {
            return new MovieGridFilter();
        }
    }

    private static void MigrateSingleLibrary(JsonObject stored)
    {
        if (stored["Library"] is JsonValue library && library.TryGetValue<string>(out var name) && name.Length > 0)
        {
            stored[nameof(MovieGridFilter.Libraries)] = new JsonArray(name);
        }
        stored.Remove("Library");
    }

    // A group saved with "Has scenes" (replaced by the Scenes count range) or "Broken B-frames" (gone) is converted here, so
    // both the /deovr list and the Settings editor apply it without the group having to be re-saved.
    private static MovieGridFilter MigrateLegacyFeatures(MovieGridFilter filter)
    {
        if (filter.Features is not { } saved) return filter;
        var features = new HashSet<MovieFeatureFilterOption>(saved);
        MovieGridFilterMigrations.DropRetired(features);
        var counts = features.Contains(MovieFeatureFilterOption.HasScenes)
            ? MovieGridFilterMigrations.MigrateLegacyHasScenes(features, filter.Counts ?? MovieCountSelection.Empty)
            : filter.Counts;
        return features.Count == saved.Count ? filter : filter with { Features = [.. features], Counts = counts };
    }
}

public interface IDeoVrGroupService
{
    /// <summary>Every group, in DeoVR order.</summary>
    Task<IReadOnlyList<DeoVrGroupDefinition>> ListAsync(CancellationToken ct = default);

    /// <summary>Adds a group at the end (id 0) or updates an existing one; returns its id.</summary>
    Task<int> SaveAsync(int id, string name, MovieGridFilter filter, string sortField, bool sortDescending, CancellationToken ct = default);

    Task DeleteAsync(int id, CancellationToken ct = default);

    /// <summary>Moves a group one place up (-1) or down (+1); does nothing at either end.</summary>
    Task MoveAsync(int id, int direction, CancellationToken ct = default);
}

public sealed class DeoVrGroupService(IDbContextFactory<AppDbContext> dbFactory) : IDeoVrGroupService
{
    public async Task<IReadOnlyList<DeoVrGroupDefinition>> ListAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var groups = await db.DeoVrGroups.AsNoTracking().OrderBy(g => g.Position).ThenBy(g => g.Id).ToListAsync(ct);
        return groups
            .Select(g =>
            {
                var (field, descending) = MovieGridSortFields.Normalize(g.SortField, g.SortDescending);
                return new DeoVrGroupDefinition(g.Id, g.Name, DeoVrGroupFilter.Deserialize(g.FilterJson), new MovieGridSort(field, descending, 0));
            })
            .ToList();
    }

    public async Task<int> SaveAsync(int id, string name, MovieGridFilter filter, string sortField, bool sortDescending, CancellationToken ct = default)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0) throw new ArgumentException("A group needs a name.", nameof(name));
        if (trimmed.Length > 100) throw new ArgumentException("A group name can be at most 100 characters.", nameof(name));

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var group = id == 0 ? null : await db.DeoVrGroups.FirstOrDefaultAsync(g => g.Id == id, ct);
        if (group is null)
        {
            var last = await db.DeoVrGroups.MaxAsync(g => (int?)g.Position, ct);
            group = new DeoVrGroup { Position = (last ?? -1) + 1 };
            db.DeoVrGroups.Add(group);
        }

        group.Name = trimmed;
        group.FilterJson = DeoVrGroupFilter.Serialize(filter);
        (group.SortField, group.SortDescending) = MovieGridSortFields.Normalize(sortField, sortDescending);
        await db.SaveChangesAsync(ct);
        return group.Id;
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.DeoVrGroups.Where(g => g.Id == id).ExecuteDeleteAsync(ct);
    }

    public async Task MoveAsync(int id, int direction, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var groups = await db.DeoVrGroups.OrderBy(g => g.Position).ThenBy(g => g.Id).ToListAsync(ct);
        var index = groups.FindIndex(g => g.Id == id);
        var target = index + Math.Sign(direction);
        if (index < 0 || target < 0 || target >= groups.Count) return;

        (groups[index], groups[target]) = (groups[target], groups[index]);
        for (var i = 0; i < groups.Count; i++) groups[i].Position = i;
        await db.SaveChangesAsync(ct);
    }
}
