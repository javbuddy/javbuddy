using Javbuddy.Data;
using Javbuddy.Services.Common;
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
    /// new actor) already has, keyed by the trimmed name. Case and spaces are ignored: movie linking matches an alias
    /// without its spaces (<see cref="ActorMatching.ActorIndex"/>), so "通野 未帆" also reaches the movies of 通野未帆.</summary>
    public static async Task<IReadOnlyDictionary<string, ActorAliasClash>> FindAsync(
        AppDbContext db, int? actorId, IEnumerable<string> names, CancellationToken ct)
    {
        var clashes = new Dictionary<string, ActorAliasClash>(StringComparer.OrdinalIgnoreCase);
        var wanted = names.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToLookup(n => n.CompactName(), StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0) return clashes;
        var compactNames = wanted.Select(g => g.Key).ToList();

        // The Replace calls are CompactName in SQL. They drop a column's own case-insensitivity, so each needs NoCase.
        var actors = await db.Actors
            .AsNoTracking()
            .Where(a => a.Id != actorId && a.FirstName != null)
            .Select(a => new
            {
                a.Id,
                a.FirstName,
                a.LastName,
                a.PlaceholderMovieId,
                Display = DbText.NoCase(((a.LastName ?? "") + a.FirstName).Replace(" ", "").Replace("\u3000", "")),
                Reversed = DbText.NoCase((a.FirstName + (a.LastName ?? "")).Replace(" ", "").Replace("\u3000", "")),
                Kanji = DbText.NoCase(a.JapaneseNameKanji!.Replace(" ", "").Replace("\u3000", "")),
                Kana = DbText.NoCase(a.JapaneseNameKana!.Replace(" ", "").Replace("\u3000", "")),
                R18Dev = DbText.NoCase(a.R18DevName!.Replace(" ", "").Replace("\u3000", ""))
            })
            .Where(a => compactNames.Contains(a.Display)
                || compactNames.Contains(a.Reversed)
                || compactNames.Contains(a.Kanji)
                || compactNames.Contains(a.Kana)
                || compactNames.Contains(a.R18Dev))
            .OrderBy(a => a.Id)
            .ToListAsync(ct);
        var aliases = await db.ActorAliases
            .AsNoTracking()
            .Where(al => al.ActorId != actorId
                && compactNames.Contains(DbText.NoCase(al.Name.Replace(" ", "").Replace("\u3000", ""))))
            .OrderBy(al => al.Id)
            .Select(al => new { al.Name, al.ActorId, al.Actor.FirstName, al.Actor.LastName, al.Actor.PlaceholderMovieId })
            .ToListAsync(ct);

        void Add(string? compactName, int id, string actorName, bool isPrimaryName)
        {
            if (compactName is null) return;
            foreach (var name in wanted[compactName])
            {
                clashes.TryAdd(name, new ActorAliasClash(name, id, actorName, isPrimaryName));
            }
        }

        foreach (var a in actors)
        {
            var actorName = ActorDisplayName.For(a.FirstName, a.LastName, a.PlaceholderMovieId);
            foreach (var name in new[] { a.Display, a.Reversed, a.Kanji, a.Kana, a.R18Dev })
            {
                Add(name, a.Id, actorName, isPrimaryName: true);
            }
        }
        foreach (var al in aliases)
        {
            Add(al.Name.CompactName(), al.ActorId, ActorDisplayName.For(al.FirstName, al.LastName, al.PlaceholderMovieId), isPrimaryName: false);
        }

        return clashes;
    }

    /// <summary>The clashing names with their owners, for a message: <c>"Yuachan" (Mikami Yua), "Miho" (Tohno Miho)</c>.</summary>
    public static string Describe(IEnumerable<ActorAliasClash> clashes) =>
        string.Join(", ", clashes.Select(c => $"\"{c.Name}\" ({c.ActorName})"));
}
