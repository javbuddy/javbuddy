using Javbuddy.Data;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Actors;

/// <summary>A name that can't become an actor's alias because another actor already has it, as one of their own names
/// (<paramref name="IsPrimaryName"/>) or as an alias.</summary>
public sealed record ActorAliasClash(string Name, int ActorId, string ActorName, bool IsPrimaryName);

/// <summary>The check for an alias added by hand, by an import or by enrichment: a name belongs to one actor only, or the
/// movies crediting it are linked to both. Merging and renaming don't use it, since the aliases they store are names the
/// actors already had.</summary>
public static class ActorAliasClashes
{
    /// <summary>The names among <paramref name="names"/> that an actor other than <paramref name="actorId"/> (null for a
    /// new actor) already has, keyed by the trimmed name, ignoring case.</summary>
    public static async Task<IReadOnlyDictionary<string, ActorAliasClash>> FindAsync(
        AppDbContext db, int? actorId, IEnumerable<string> names, CancellationToken ct)
    {
        var clashes = new Dictionary<string, ActorAliasClash>(StringComparer.OrdinalIgnoreCase);
        var wanted = names.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (wanted.Count == 0) return clashes;

        // NOCASE rather than ToUpper(), for the reason in ActorService.GetByRouteNameAsync; the first and last name
        // columns are NOCASE already, the concatenations and the rest need it.
        var actors = await db.Actors
            .AsNoTracking()
            .Where(a => a.Id != actorId && a.FirstName != null)
            .Where(a =>
                (a.LastName == null && wanted.Contains(a.FirstName!))
                || (a.LastName != null && wanted.Contains(DbText.NoCase(a.LastName + " " + a.FirstName)))
                || (a.LastName != null && wanted.Contains(DbText.NoCase(a.FirstName + " " + a.LastName)))
                || (a.JapaneseNameKanji != null && wanted.Contains(DbText.NoCase(a.JapaneseNameKanji)))
                || (a.JapaneseNameKana != null && wanted.Contains(DbText.NoCase(a.JapaneseNameKana)))
                || (a.R18DevName != null && wanted.Contains(DbText.NoCase(a.R18DevName))))
            .OrderBy(a => a.Id)
            .Select(a => new { a.Id, a.FirstName, a.LastName, a.PlaceholderMovieId, a.JapaneseNameKanji, a.JapaneseNameKana, a.R18DevName })
            .ToListAsync(ct);
        var aliases = await db.ActorAliases
            .AsNoTracking()
            .Where(al => al.ActorId != actorId && wanted.Contains(al.Name))
            .OrderBy(al => al.Id)
            .Select(al => new { al.Name, al.ActorId, al.Actor.FirstName, al.Actor.LastName, al.Actor.PlaceholderMovieId })
            .ToListAsync(ct);

        var wantedNames = wanted.ToHashSet(StringComparer.OrdinalIgnoreCase);
        void Add(string? name, int id, string actorName, bool isPrimaryName)
        {
            if (name is not null && wantedNames.TryGetValue(name, out var asWanted))
            {
                clashes.TryAdd(asWanted, new ActorAliasClash(asWanted, id, actorName, isPrimaryName));
            }
        }

        foreach (var a in actors)
        {
            var actorName = ActorDisplayName.For(a.FirstName, a.LastName, a.PlaceholderMovieId);
            string?[] ownNames = a.LastName is null
                ? [a.FirstName, a.JapaneseNameKanji, a.JapaneseNameKana, a.R18DevName]
                : [$"{a.LastName} {a.FirstName}", $"{a.FirstName} {a.LastName}", a.JapaneseNameKanji, a.JapaneseNameKana, a.R18DevName];
            foreach (var name in ownNames) Add(name, a.Id, actorName, isPrimaryName: true);
        }
        foreach (var al in aliases)
        {
            Add(al.Name, al.ActorId, ActorDisplayName.For(al.FirstName, al.LastName, al.PlaceholderMovieId), isPrimaryName: false);
        }

        return clashes;
    }

    /// <summary>The clashing names with their owners, for a message: <c>"Yuachan" (Mikami Yua), "Miho" (Tohno Miho)</c>.</summary>
    public static string Describe(IEnumerable<ActorAliasClash> clashes) =>
        string.Join(", ", clashes.Select(c => $"\"{c.Name}\" ({c.ActorName})"));
}
