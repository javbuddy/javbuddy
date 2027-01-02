using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

/// <summary>A value one of the movie filters takes, and how many movies that filter alone then finds.</summary>
public sealed record MovieFilterValue(string Value, int MovieCount);

/// <summary>The studios, genres and codecs that movies have now, each counted as its predicate in
/// <see cref="MovieFilterPredicates"/> matches it: change the two together. Counted in the database, so only a row per value
/// is read, never the movies. Those rows are sorted here, most used first and then by name, because the databases order text
/// differently (docs/database-workflow.md) and the pages of a list would depend on which one is used.</summary>
internal static class MovieFilterValues
{
    public static Task<List<MovieFilterValue>> LoadStudiosAsync(AppDbContext db, string? text, CancellationToken ct) =>
        LoadAsync(db.Movies.Select(m => m.MetaStudio), text, ct);

    /// <summary>By the movies' primary versions, as the codec filter goes.</summary>
    public static Task<List<MovieFilterValue>> LoadCodecsAsync(AppDbContext db, string? text, CancellationToken ct) =>
        LoadAsync(db.Movies.Select(m => m.MediaVideoCodec), text, ct);

    /// <summary>The tags on movies as genre filter values ("Parent##Name" for a subtag), without actor tags, like
    /// <see cref="MovieLibraryOptions.Genres"/>. <paramref name="text"/> is looked for in that whole value.</summary>
    public static async Task<List<MovieFilterValue>> LoadGenresAsync(AppDbContext db, string? text, CancellationToken ct)
    {
        // A top-level tag matches its subtags too, so a link counts for its tag and for such a parent; a movie with both counts
        // once. A subtag's value finds only the subtag itself, also when an import has put a tag under it.
        var links = db.MovieTags.Select(mt => new { mt.TagId, mt.MovieId })
            .Concat(db.MovieTags.Where(mt => mt.Tag.ParentTag != null && mt.Tag.ParentTag.ParentTagId == null).Select(mt => new { TagId = mt.Tag.ParentTagId!.Value, mt.MovieId }));
        var counts = links.GroupBy(l => l.TagId).Select(g => new { TagId = g.Key, MovieCount = g.Select(l => l.MovieId).Distinct().Count() });

        var tags = db.Tags.Where(t => !t.IsActorTag);
        if (!string.IsNullOrEmpty(text))
        {
            var pattern = SqlLike.Contains(text);
            tags = tags.Where(t => (t.ParentTag == null && DbText.Like(t.Name, pattern, SqlLike.EscapeChar))
                || (t.ParentTag != null && DbText.Like(t.ParentTag.Name + Tag.HierarchyDelimiter + t.Name, pattern, SqlLike.EscapeChar)));
        }
        var rows = await tags
            .Join(counts, t => t.Id, c => c.TagId, (t, c) => new { t.Name, ParentName = t.ParentTag != null ? t.ParentTag.Name : null, c.MovieCount })
            .ToListAsync(ct);

        // The filter splits a value at its first "##". Where that doesn't give back the parent and the name ("C###Foo", the
        // subtag Foo of "C#"), or a tag is named like the whole value, it finds other movies than the tag's, or none. Those few
        // are counted with the filter itself, once for a value that two tags share.
        var withDelimiter = (await db.Tags.Where(t => t.Name.Contains(Tag.HierarchyDelimiter)).Select(t => t.Name).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var values = new List<MovieFilterValue>(rows.Count);
        var others = new List<string>();
        foreach (var row in rows)
        {
            string[] parts = row.ParentName is null ? [row.Name] : [row.ParentName, row.Name];
            var value = string.Join(Tag.HierarchyDelimiter, parts);
            if (!withDelimiter.Contains(value) && value.Split(Tag.HierarchyDelimiter, 2).SequenceEqual(parts))
            {
                values.Add(new MovieFilterValue(value, row.MovieCount));
            }
            else
            {
                others.Add(value);
            }
        }
        var listed = values.Select(v => v.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var value in others.Where(listed.Add))
        {
            if (await MovieFilterPredicates.WhereGenres(db.Movies, [value]).CountAsync(ct) is > 0 and var found)
            {
                values.Add(new MovieFilterValue(value, found));
            }
        }
        return Sort(values);
    }

    private static async Task<List<MovieFilterValue>> LoadAsync(IQueryable<string?> names, string? text, CancellationToken ct)
    {
        names = names.Where(n => n != null && n != "");
        if (!string.IsNullOrEmpty(text))
        {
            var pattern = SqlLike.Contains(text);
            names = names.Where(n => DbText.Like(n, pattern, SqlLike.EscapeChar));
        }
        var rows = await names.GroupBy(n => n).Select(g => new { Value = g.Key!, MovieCount = g.Count() }).ToListAsync(ct);
        return Sort(rows.Select(r => new MovieFilterValue(r.Value, r.MovieCount)));
    }

    // Two values can differ only in case, so the last comparison tells them apart: no two are equal, and pages don't overlap.
    private static List<MovieFilterValue> Sort(IEnumerable<MovieFilterValue> values) =>
    [
        .. values
            .OrderByDescending(v => v.MovieCount)
            .ThenBy(v => v.Value, StringComparer.OrdinalIgnoreCase)
            .ThenBy(v => v.Value, StringComparer.Ordinal),
    ];
}
