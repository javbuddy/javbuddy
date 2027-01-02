using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Actors;

/// <summary>A name that can't become an actor's name or alias because another actor already has it, as one of their own names
/// (<paramref name="IsPrimaryName"/>) or as an alias.</summary>
public sealed record ActorAliasClash(string Name, int ActorId, string ActorName, bool IsPrimaryName);

/// <summary>The check for an actor's new name, and for an alias added by hand, by an import or by enrichment: a name
/// belongs to one actor only, or the movies crediting it are linked to both. The aliases that merging and renaming store
/// aren't checked, since they are names the actors already had.</summary>
public static class ActorAliasClashes
{
    /// <summary>The names among <paramref name="names"/> that an actor other than <paramref name="actorId"/> (null for a
    /// new actor) already has, keyed by the trimmed name. Case and spaces are ignored: movie linking matches an alias
    /// without its spaces (<see cref="ActorMatching.ActorIndex"/>), so "通野 未帆" also reaches the movies of 通野未帆.</summary>
    public static Task<IReadOnlyDictionary<string, ActorAliasClash>> FindAsync(
        AppDbContext db, int? actorId, IEnumerable<string> names, CancellationToken ct) =>
        FindAsync(db, actorId, names, asOwnNames: false, ct);

    /// <summary>The first of <paramref name="names"/>, which are to be the actor's own (<see cref="OwnNames"/>), that
    /// another actor has, or null. Movie linking compares two actors' own names with their spaces, so
    /// "Mina" is free next to an actor "Mi Na"; only aliases and Japanese names are compared without.</summary>
    public static async Task<ActorAliasClash?> FindForOwnNamesAsync(
        AppDbContext db, int? actorId, IReadOnlyList<string> names, CancellationToken ct)
    {
        var clashes = await FindAsync(db, actorId, names, asOwnNames: true, ct);
        return FirstOf(clashes, names);
    }

    /// <summary><see cref="FindForOwnNamesAsync"/> for several new actors in one query, each with its <see cref="OwnNames"/>:
    /// the clash of each, or null, in the same order. It doesn't compare them with each other (<see cref="CompactNames"/>).</summary>
    public static async Task<IReadOnlyList<ActorAliasClash?>> FindForNewActorsAsync(
        AppDbContext db, IReadOnlyCollection<Actor> actors, CancellationToken ct)
    {
        var names = actors.Select(actor => OwnNames(actor.FirstName, actor.LastName)).ToList();
        var clashes = await FindAsync(db, null, names.SelectMany(n => n), asOwnNames: true, ct);
        return [.. names.Select(n => FirstOf(clashes, n))];
    }

    private static ActorAliasClash? FirstOf(IReadOnlyDictionary<string, ActorAliasClash> clashes, IReadOnlyList<string> names) =>
        names.Select(name => clashes.GetValueOrDefault(name.Trim())).FirstOrDefault(clash => clash is not null);

    /// <summary>Every name an actor without aliases can clash by, without its spaces. Another actor whose own names, without
    /// theirs, aren't among them has no clash with this one.</summary>
    public static IEnumerable<string> CompactNames(Actor actor) =>
        OwnNames(actor.FirstName, actor.LastName)
            .Append(actor.JapaneseNameKanji)
            .Append(actor.JapaneseNameKana)
            .Append(actor.R18DevName)
            .OfType<string>()
            .Select(name => name.CompactName());

    /// <summary>The names an actor called this is found by: the display name, then the reversed one.</summary>
    public static IReadOnlyList<string> OwnNames(string firstName, string? lastName) =>
        [ActorDisplayName.Format(firstName, lastName), ActorDisplayName.WesternOrder(firstName, lastName)];

    /// <summary>How a refused alias ends. The MCP tools name their own tool instead (McpErrorWording).</summary>
    public const string UseMergeTool = "If these are the same person, use the Merge tool instead.";

    /// <summary>Why an actor can't be given a name another one has.</summary>
    public static string RefuseOwnName(ActorAliasClash clash) => clash.IsPrimaryName
        ? $"\"{clash.Name}\" is already a name of actor \"{clash.ActorName}\"."
        : $"\"{clash.Name}\" is already an alias of actor \"{clash.ActorName}\". If this is someone else, remove that alias first.";

    private static async Task<IReadOnlyDictionary<string, ActorAliasClash>> FindAsync(
        AppDbContext db, int? actorId, IEnumerable<string> names, bool asOwnNames, CancellationToken ct)
    {
        var clashes = new Dictionary<string, ActorAliasClash>(StringComparer.OrdinalIgnoreCase);
        var wanted = names.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
            .ToLookup(n => n.CompactName(), StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0) return clashes;
        var compactNames = wanted.Select(g => g.Key).ToList();

        // The Replace calls are CompactName in SQL. They drop a column's own case-insensitivity, so each needs NoCase.
        var actors = await db.Actors
            .AsNoTracking()
            .Where(a => a.Id != actorId)
            .Select(a => new
            {
                a.Id,
                a.FirstName,
                a.LastName,
                a.R18DevName,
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

        // spacedName: the name with its spaces, where those tell two actors' own names apart.
        void Add(string? compactName, int id, string actorName, bool isPrimaryName, string? spacedName = null)
        {
            if (compactName is null) return;
            foreach (var name in wanted[compactName])
            {
                if (asOwnNames && spacedName is not null && !string.Equals(name, spacedName, StringComparison.OrdinalIgnoreCase)) continue;
                clashes.TryAdd(name, new ActorAliasClash(name, id, actorName, isPrimaryName));
            }
        }

        foreach (var a in actors)
        {
            var actorName = ActorDisplayName.For(a.FirstName, a.LastName, a.PlaceholderMovieId);
            Add(a.Display, a.Id, actorName, isPrimaryName: true, ActorDisplayName.Format(a.FirstName, a.LastName));
            Add(a.Reversed, a.Id, actorName, isPrimaryName: true, ActorDisplayName.WesternOrder(a.FirstName, a.LastName));
            Add(a.R18Dev, a.Id, actorName, isPrimaryName: true, a.R18DevName);
            Add(a.Kanji, a.Id, actorName, isPrimaryName: true);
            Add(a.Kana, a.Id, actorName, isPrimaryName: true);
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
