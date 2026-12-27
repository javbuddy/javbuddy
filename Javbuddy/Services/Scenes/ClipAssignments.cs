using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Tags;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Scenes;

/// <summary>Actor rules scenes, highlights and apexes share: the cast they pick from, the cast check, and
/// loading what they inherit.</summary>
public static class ClipAssignments
{
    /// <summary>The cached thumb/preview rows of the given scenes, highlights or apexes (<paramref name="role"/>),
    /// from one query, ready to answer which media version each card should show.</summary>
    /// <param name="servesVariant">Whether the media endpoint would serve a variant under the current cache mode.</param>
    /// <param name="isCurrent">Whether a row is current for a window (unexpired, still on disk).</param>
    public static async Task<ClipMediaVersions> LoadClipMediaVersionsAsync(AppDbContext db, string role, IReadOnlyCollection<int> clipIds,
        Func<string, bool> servesVariant, Func<CachedImage, SceneMediaWindow, bool> isCurrent, CancellationToken ct)
    {
        var rows = clipIds.Count == 0
            ? []
            : await db.CachedImages.AsNoTracking().Where(c => c.Role == role && clipIds.Contains(c.Index)).ToListAsync(ct);
        return new ClipMediaVersions(rows.ToLookup(c => (c.Index, c.Variant)), servesVariant, isCurrent);
    }

    public static async Task<ApexActorOptions> LoadActorOptionsAsync(AppDbContext db, int movieId, CancellationToken ct) =>
        new(await LoadCastAsync(db, movieId, ct));

    /// <summary>Every scene's, highlight's and apex's effective actors for the movie: loads
    /// just the times, positions and own actors <see cref="ClipActors"/> needs.</summary>
    public static async Task<ClipActorsResult> LoadEffectiveActorsAsync(AppDbContext db, int movieId, CancellationToken ct) =>
        (await LoadEffectiveActorsAsync(db, [movieId], ct))[movieId];

    /// <summary>The same for many movies at once, in a fixed handful of queries however many movies there
    /// are (the wall's page covers dozens). Every requested id is in the result, empty for one with no clips.</summary>
    public static async Task<IReadOnlyDictionary<int, ClipActorsResult>> LoadEffectiveActorsAsync(AppDbContext db, IReadOnlyCollection<int> movieIds, CancellationToken ct) =>
        (await LoadClipsAsync(db, movieIds, ct)).EffectiveActors;

    /// <summary>The movies' clips with their own and effective actors, for the scene, highlight and apex services to build
    /// their items from without reading the same rows again. A fixed handful of queries however many movies there are.</summary>
    public static async Task<LoadedMovieClips> LoadClipsAsync(AppDbContext db, IReadOnlyCollection<int> movieIds, CancellationToken ct)
    {
        var rows = await LoadClipRowsAsync(db, movieIds, ct);
        return new LoadedMovieClips(rows, ToClipItems(rows)
            .ToDictionary(kv => kv.Key, kv => ClipActors.Compute(kv.Value.Cast, kv.Value.Scenes, kv.Value.Highlights, kv.Value.Apexes)));
    }

    /// <summary>Every scene's, highlight's and apex's effective actor tags (<see cref="ClipActorTags"/>) for the movie.</summary>
    public static async Task<ClipActorTagsResult> LoadEffectiveActorTagsAsync(AppDbContext db, int movieId, CancellationToken ct) =>
        (await LoadEffectiveActorsAndTagsAsync(db, movieId, ct)).Tags;

    /// <summary>Both of the above from one load of the movie's clips, for ClipActorSync.</summary>
    public static async Task<(ClipActorsResult Actors, ClipActorTagsResult Tags)> LoadEffectiveActorsAndTagsAsync(AppDbContext db, int movieId, CancellationToken ct) =>
        (await LoadEffectiveActorsAndTagsAsync(db, [movieId], ct))[movieId];

    /// <summary>The same for many movies at once, in a fixed handful of queries however many movies there are.
    /// Every requested id is in the result, empty for one with no clips.</summary>
    public static async Task<IReadOnlyDictionary<int, (ClipActorsResult Actors, ClipActorTagsResult Tags)>> LoadEffectiveActorsAndTagsAsync(
        AppDbContext db, IReadOnlyCollection<int> movieIds, CancellationToken ct)
    {
        var items = ToClipItems(await LoadClipRowsAsync(db, movieIds, ct));
        var rows = (await LoadActorTagRowsAsync(db, items.Keys, ct)).ToLookup(r => r.MovieId, r => r.Row);

        var result = new Dictionary<int, (ClipActorsResult, ClipActorTagsResult)>();
        foreach (var (movieId, (cast, scenes, highlights, apexes)) in items)
        {
            var actors = ClipActors.Compute(cast, scenes, highlights, apexes);
            result[movieId] = (actors, ClipActorTags.Compute(actors, scenes, highlights, apexes, ActorTagSets.From(rows[movieId])));
        }
        return result;
    }

    /// <summary>Every actor tag stored for the movies and their clips, in one query per level.</summary>
    public static async Task<List<(int MovieId, ActorTagRow Row)>> LoadActorTagRowsAsync(AppDbContext db, IReadOnlyCollection<int> movieIds, CancellationToken ct)
    {
        var ids = movieIds.ToList();
        var rows = new List<(int, ActorTagRow)>();
        rows.AddRange((await db.MovieActorTags.AsNoTracking().Where(t => ids.Contains(t.MovieId)).Select(t => new { t.MovieId, t.ActorId, t.TagId }).ToListAsync(ct))
            .Select(t => (t.MovieId, new ActorTagRow(ActorTagLevel.Movie, t.MovieId, t.ActorId, t.TagId))));
        rows.AddRange((await db.SceneActorTags.AsNoTracking().Where(t => ids.Contains(t.MovieId)).Select(t => new { t.MovieId, Owner = t.SceneId, t.ActorId, t.TagId }).ToListAsync(ct))
            .Select(t => (t.MovieId, new ActorTagRow(ActorTagLevel.Scene, t.Owner, t.ActorId, t.TagId))));
        rows.AddRange((await db.HighlightActorTags.AsNoTracking().Where(t => ids.Contains(t.MovieId)).Select(t => new { t.MovieId, Owner = t.HighlightId, t.ActorId, t.TagId }).ToListAsync(ct))
            .Select(t => (t.MovieId, new ActorTagRow(ActorTagLevel.Highlight, t.Owner, t.ActorId, t.TagId))));
        rows.AddRange((await db.ApexActorTags.AsNoTracking().Where(t => ids.Contains(t.MovieId)).Select(t => new { t.MovieId, Owner = t.ApexId, t.ActorId, t.TagId }).ToListAsync(ct))
            .Select(t => (t.MovieId, new ActorTagRow(ActorTagLevel.Apex, t.Owner, t.ActorId, t.TagId))));
        return rows;
    }

    /// <summary>The movie's explicit tags it passes down to its clips (MovieTag.PropagatesDown), ordered by name.</summary>
    public static async Task<IReadOnlyList<SceneTagItem>> LoadPropagatingMovieTagsAsync(AppDbContext db, int movieId, CancellationToken ct) =>
        (await db.MovieTags.AsNoTracking()
            .Where(mt => mt.MovieId == movieId && mt.IsExplicit && mt.PropagatesDown && !mt.Tag.IsActorTag)
            .Select(mt => new { mt.TagId, mt.Tag.Name, Parent = mt.Tag.ParentTag != null ? mt.Tag.ParentTag.Name : null })
            .ToListAsync(ct))
        .Select(t => new SceneTagItem(t.TagId, t.Name, t.Parent) { PropagatesDown = true })
        .OrderBy(t => t.ParentName ?? t.Name, StringComparer.OrdinalIgnoreCase)
        .ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>The movie's clips' inherited tags (<see cref="ClipTagInheritance"/>), for ClipActorSync: loads just
    /// the times, the tag links that pass down and the exclusions. Tag names are left empty.</summary>
    public static async Task<ClipTagInheritanceResult> LoadInheritedTagsAsync(AppDbContext db, int movieId, CancellationToken ct) =>
        (await LoadInheritedTagsAsync(db, [movieId], ct))[movieId];

    /// <summary>The same for many movies at once, in a fixed handful of queries however many movies there are.
    /// Every requested id is in the result, empty for one with no clips.</summary>
    public static async Task<IReadOnlyDictionary<int, ClipTagInheritanceResult>> LoadInheritedTagsAsync(AppDbContext db, IReadOnlyCollection<int> movieIds, CancellationToken ct)
    {
        var ids = movieIds.Distinct().ToList();
        var durations = (await db.Movies.Where(m => ids.Contains(m.Id)).Select(m => new { m.Id, m.MediaDurationSeconds }).ToListAsync(ct))
            .ToDictionary(m => m.Id, m => m.MediaDurationSeconds);
        var movieTags = (await db.MovieTags.AsNoTracking()
                .Where(mt => ids.Contains(mt.MovieId) && mt.IsExplicit && mt.PropagatesDown && !mt.Tag.IsActorTag)
                .Select(mt => new { mt.MovieId, mt.TagId })
                .ToListAsync(ct))
            .ToLookup(mt => mt.MovieId, mt => mt.TagId);
        var scenes = (await db.Scenes.AsNoTracking().Where(s => ids.Contains(s.MovieId)).ToListAsync(ct)).ToLookup(s => s.MovieId);
        var sceneTags = (await db.SceneTags.AsNoTracking().Where(t => ids.Contains(t.Scene.MovieId) && t.PropagatesDown).Select(t => new { t.SceneId, t.TagId }).ToListAsync(ct))
            .ToLookup(t => t.SceneId, t => Passed(t.TagId));
        var highlights = (await db.MovieHighlights.AsNoTracking().Where(h => ids.Contains(h.MovieId)).ToListAsync(ct)).ToLookup(h => h.MovieId);
        var highlightTags = (await db.HighlightTags.AsNoTracking().Where(t => ids.Contains(t.Highlight.MovieId) && t.PropagatesDown).Select(t => new { t.HighlightId, t.TagId }).ToListAsync(ct))
            .ToLookup(t => t.HighlightId, t => Passed(t.TagId));
        var apexes = (await db.MovieApexes.AsNoTracking().Where(a => ids.Contains(a.MovieId)).OrderBy(a => a.Seconds).ThenBy(a => a.Id).ToListAsync(ct))
            .ToLookup(a => a.MovieId);
        var sceneExclusions = (await db.SceneTagExclusions.AsNoTracking().Where(e => ids.Contains(e.MovieId)).ToListAsync(ct)).ToLookup(e => e.SceneId, e => e.TagId);
        var highlightExclusions = (await db.HighlightTagExclusions.AsNoTracking().Where(e => ids.Contains(e.MovieId)).ToListAsync(ct)).ToLookup(e => e.HighlightId, e => e.TagId);
        var apexExclusions = (await db.ApexTagExclusions.AsNoTracking().Where(e => ids.Contains(e.MovieId)).ToListAsync(ct)).ToLookup(e => e.ApexId, e => e.TagId);

        var result = new Dictionary<int, ClipTagInheritanceResult>();
        foreach (var movieId in ids)
        {
            var sceneItems = SceneRanges.ResolveEffectiveRanges(scenes[movieId].ToList(), durations.GetValueOrDefault(movieId))
                .Select(r => new SceneItem(r.Scene.Id, r.Position, "", r.Scene.Title, r.Scene.StartSeconds, r.Scene.EndSeconds, r.EffectiveEndSeconds)
                {
                    Tags = sceneTags[r.Scene.Id].ToList(),
                    ExcludedTagIds = sceneExclusions[r.Scene.Id].ToHashSet(),
                })
                .ToList();
            var highlightItems = HighlightRanges.Order(highlights[movieId].ToList())
                .Select((h, i) => new HighlightItem(h.Id, i + 1, "", h.Title, h.StartSeconds, h.EndSeconds, h.IsFavorite, 0)
                {
                    Tags = highlightTags[h.Id].ToList(),
                    ExcludedTagIds = highlightExclusions[h.Id].ToHashSet(),
                })
                .ToList();
            var apexItems = apexes[movieId]
                .Select((a, i) => new ApexItem(a.Id, i + 1, a.Seconds, []) { ExcludedTagIds = apexExclusions[a.Id].ToHashSet() })
                .ToList();
            result[movieId] = ClipTagInheritance.Compute(movieTags[movieId].Select(Passed).ToList(), sceneItems, highlightItems, apexItems);
        }
        return result;

        static SceneTagItem Passed(int tagId) => new(tagId, "", null) { PropagatesDown = true };
    }

    /// <summary>The tags of each of the movie's clips: its own, those it inherits and those that roll up to it, as
    /// <see cref="ClipRollupQueries"/> has them, but without waiting for the stored ones.</summary>
    public static async Task<(ILookup<int, int> Scenes, ILookup<int, int> Highlights, ILookup<int, int> Apexes)> LoadClipTagIdsAsync(
        AppDbContext db, MovieClipRows rows, int movieId, CancellationToken ct)
    {
        var sceneTags = (await db.SceneTags.Where(t => t.Scene.MovieId == movieId).Select(t => new { t.SceneId, t.TagId }).ToListAsync(ct)).ToLookup(t => t.SceneId, t => Named(t.TagId));
        var highlightTags = (await db.HighlightTags.Where(t => t.Highlight.MovieId == movieId).Select(t => new { t.HighlightId, t.TagId }).ToListAsync(ct)).ToLookup(t => t.HighlightId, t => Named(t.TagId));
        var apexTags = (await db.ApexTags.Where(t => t.Apex.MovieId == movieId).Select(t => new { t.ApexId, t.TagId }).ToListAsync(ct)).ToLookup(t => t.ApexId, t => Named(t.TagId));
        var (_, scenes, highlights, apexes) = ToClipItems(rows)[movieId];
        scenes = [.. scenes.Select(s => s with { Tags = [.. sceneTags[s.Id]] })];
        highlights = [.. highlights.Select(h => h with { Tags = [.. highlightTags[h.Id]] })];
        apexes = [.. apexes.Select(a => a with { Tags = [.. apexTags[a.Id]] })];
        var rollup = ClipRollup.Compute(scenes, highlights, apexes);
        var inherited = await LoadInheritedTagsAsync(db, movieId, ct);

        return (
            Merge(scenes.Select(s => (s.Id, s.Tags)), rollup.Scenes, inherited.Scenes),
            Merge(highlights.Select(h => (h.Id, h.Tags)), rollup.Highlights, inherited.Highlights),
            Merge(apexes.Select(a => (a.Id, a.Tags)), new Dictionary<int, IReadOnlyList<ImplicitTag>>(), inherited.Apexes));

        static SceneTagItem Named(int tagId) => new(tagId, "", null);

        static ILookup<int, int> Merge(
            IEnumerable<(int Id, IReadOnlyList<SceneTagItem> Tags)> own, IReadOnlyDictionary<int, IReadOnlyList<ImplicitTag>> rolledUp, IReadOnlyDictionary<int, IReadOnlyList<InheritedTag>> inherited) =>
            own.SelectMany(clip => clip.Tags.Select(t => (clip.Id, t.TagId)))
                .Concat(rolledUp.SelectMany(clip => clip.Value.Select(t => (clip.Key, t.Tag.TagId))))
                .Concat(inherited.SelectMany(clip => clip.Value.Where(t => !t.IsExcluded).Select(t => (clip.Key, t.Tag.TagId))))
                .Distinct()
                .ToLookup(t => t.Item1, t => t.Item2);
    }

    private static async Task<MovieClipRows> LoadClipRowsAsync(AppDbContext db, IReadOnlyCollection<int> movieIds, CancellationToken ct)
    {
        var ids = movieIds.Distinct().ToList();
        var casts = await LoadCastsAsync(db, ids, ct);
        var durations = (await db.Movies.Where(m => ids.Contains(m.Id)).Select(m => new { m.Id, m.MediaDurationSeconds }).ToListAsync(ct))
            .ToDictionary(m => m.Id, m => m.MediaDurationSeconds);
        var scenes = (await db.Scenes.AsNoTracking()
                .Include(s => s.SceneActors).ThenInclude(sa => sa.MovieActor).ThenInclude(ma => ma.Actor)
                .Where(s => ids.Contains(s.MovieId))
                .AsSingleQueryOnPostgres(db)
                .ToListAsync(ct))
            .ToLookup(s => s.MovieId);
        var highlights = (await db.MovieHighlights.AsNoTracking()
                .Include(h => h.HighlightActors).ThenInclude(ha => ha.MovieActor).ThenInclude(ma => ma.Actor)
                .Where(h => ids.Contains(h.MovieId))
                .AsSingleQueryOnPostgres(db)
                .ToListAsync(ct))
            .ToLookup(h => h.MovieId);
        var apexes = (await db.MovieApexes.AsNoTracking()
                .Include(a => a.ApexActors).ThenInclude(aa => aa.MovieActor).ThenInclude(ma => ma.Actor)
                .Where(a => ids.Contains(a.MovieId))
                .OrderBy(a => a.Seconds).ThenBy(a => a.Id)
                .AsSingleQueryOnPostgres(db)
                .ToListAsync(ct))
            .ToLookup(a => a.MovieId);
        return new MovieClipRows(casts, durations, scenes, highlights, apexes);
    }

    /// <summary>The rows as the items <see cref="ClipActors"/> and <see cref="ClipActorTags"/> compute from, by movie.</summary>
    private static Dictionary<int, (IReadOnlyList<SceneActorItem> Cast, List<SceneItem> Scenes, List<HighlightItem> Highlights, List<ApexItem> Apexes)> ToClipItems(MovieClipRows rows)
    {
        var result = new Dictionary<int, (IReadOnlyList<SceneActorItem>, List<SceneItem>, List<HighlightItem>, List<ApexItem>)>();
        foreach (var (movieId, cast) in rows.Casts)
        {
            var sceneItems = SceneRanges.ResolveEffectiveRanges(rows.Scenes[movieId].ToList(), rows.Durations.GetValueOrDefault(movieId))
                .Select(r => new SceneItem(r.Scene.Id, r.Position, "", r.Scene.Title, r.Scene.StartSeconds, r.Scene.EndSeconds, r.EffectiveEndSeconds)
                {
                    Actors = r.Scene.SceneActors.Select(sa => new SceneActorItem(sa.ActorId, sa.MovieActor.Actor.DisplayName)).ToList(),
                })
                .ToList();
            var highlightItems = HighlightRanges.Order(rows.Highlights[movieId].ToList())
                .Select((h, i) => new HighlightItem(h.Id, i + 1, "", h.Title, h.StartSeconds, h.EndSeconds, h.IsFavorite, 0)
                {
                    Actors = h.HighlightActors.Select(ha => new SceneActorItem(ha.ActorId, ha.MovieActor.Actor.DisplayName)).ToList(),
                })
                .ToList();
            var apexItems = rows.Apexes[movieId]
                .Select((a, i) => new ApexItem(a.Id, i + 1, a.Seconds, [])
                {
                    Actors = a.ApexActors.Select(aa => new SceneActorItem(aa.ActorId, aa.MovieActor.Actor.DisplayName)).ToList(),
                })
                .ToList();
            result[movieId] = (cast, sceneItems, highlightItems, apexItems);
        }
        return result;
    }

    /// <summary>Returns an error message when an actor isn't in the movie's cast, else null.</summary>
    public static async Task<string?> ValidateActorsAsync(AppDbContext db, int movieId, List<int> actorIds, CancellationToken ct) =>
        await db.MovieActors.CountAsync(ma => ma.MovieId == movieId && actorIds.Contains(ma.ActorId), ct) == actorIds.Count
            ? null
            : "Actor is not in the movie's cast.";

    private static async Task<IReadOnlyList<SceneActorItem>> LoadCastAsync(AppDbContext db, int movieId, CancellationToken ct) =>
        (await LoadCastsAsync(db, [movieId], ct))[movieId];

    /// <summary>Each movie's cast ordered by name; every requested id has an entry.</summary>
    private static async Task<Dictionary<int, IReadOnlyList<SceneActorItem>>> LoadCastsAsync(AppDbContext db, IReadOnlyCollection<int> movieIds, CancellationToken ct)
    {
        var rows = await db.MovieActors.AsNoTracking()
            .Where(ma => movieIds.Contains(ma.MovieId))
            .Select(ma => new { ma.MovieId, ma.Actor })
            .ToListAsync(ct);
        var byMovie = rows.ToLookup(r => r.MovieId, r => new SceneActorItem(r.Actor.Id, r.Actor.DisplayName));
        return movieIds.Distinct().ToDictionary(
            id => id,
            id => (IReadOnlyList<SceneActorItem>)byMovie[id].OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList());
    }
}

/// <summary>Movies' clips as stored, each with its own actors, and what they are resolved with. <see cref="Casts"/> has an
/// entry, ordered by name, for every movie asked for.</summary>
public sealed record MovieClipRows(
    IReadOnlyDictionary<int, IReadOnlyList<SceneActorItem>> Casts,
    IReadOnlyDictionary<int, double?> Durations,
    ILookup<int, Scene> Scenes,
    ILookup<int, MovieHighlight> Highlights,
    ILookup<int, MovieApex> Apexes);

/// <summary>What <see cref="ClipAssignments.LoadClipsAsync"/> loaded; <see cref="EffectiveActors"/> has an entry for every
/// movie asked for.</summary>
public sealed record LoadedMovieClips(MovieClipRows Rows, IReadOnlyDictionary<int, ClipActorsResult> EffectiveActors);

/// <summary>What <see cref="ClipAssignments.LoadClipMediaVersionsAsync"/> loaded.</summary>
public sealed class ClipMediaVersions(
    ILookup<(int Index, string Variant), CachedImage> rows,
    Func<string, bool> servesVariant,
    Func<CachedImage, SceneMediaWindow, bool> isCurrent)
{
    /// <summary>Nothing is cached for any of the clips, so no window needs to know its file.</summary>
    public bool IsEmpty => rows.Count == 0;

    /// <summary>The cache row's version (ticks) when the media endpoint would serve that variant for the clip's current
    /// window, else null: anything else would show as a broken image.</summary>
    public long? Of(int clipId, string variant, SceneMediaWindow window)
    {
        if (!servesVariant(variant)) return null;
        var row = rows[(clipId, variant)].FirstOrDefault();
        return row is not null && isCurrent(row, window) ? row.UpdatedAt.Ticks : null;
    }
}
