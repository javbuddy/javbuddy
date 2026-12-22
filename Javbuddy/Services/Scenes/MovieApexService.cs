using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.SceneMedia;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Scenes;

/// <summary>A movie's apex marker as shown in the apex list, on the timeline and on Movie Detail
///. Tags are library tags, ordered by name.</summary>
public sealed record ApexItem(int Id, int Position, double Seconds, IReadOnlyList<SceneTagItem> Tags)
{
    /// <summary>Marked as a favorite.</summary>
    public bool IsFavorite { get; init; }

    /// <summary>Tags it opted out of inheriting (<see cref="ClipTagInheritance"/>).</summary>
    public IReadOnlySet<int> ExcludedTagIds { get; init; } = new HashSet<int>();

    /// <summary>The apex's own actors, ordered by name; empty when it inherits.</summary>
    public IReadOnlyList<SceneActorItem> Actors { get; init; } = [];

    /// <summary>Its own actors, else inherited from its parent highlight, its scene or the cast
    /// (<see cref="ClipActors"/>). What the wall, labels and filters go by.</summary>
    public EffectiveActors EffectiveActors { get; init; } = EffectiveActors.None;

    /// <summary>The effective actor names, then the tag names ("Mei — Creampie, Squirt"), or "Apex" when it
    /// has neither, for tooltips and the timeline preview. In a solo movie it leaves the actor out.</summary>
    public string DisplayLabel => ActorTagLabel.Format(ActorTagLabel.ActorsToName(LabelActors.Select(a => a.Name), CastCount), Tags.Select(t => t.Name)) ?? "Apex";

    /// <summary>How many actors the movie's cast has; unknown (int.MaxValue) names them all.</summary>
    public int CastCount { get; init; } = int.MaxValue;

    // Items built without inheritance (e.g. clip-relative copies in tests) fall back to their own actors.
    private IReadOnlyList<SceneActorItem> LabelActors => EffectiveActors.Actors.Count > 0 ? EffectiveActors.Actors : Actors;

    /// <summary>Version of the apex's current screenshot (<c>/apex-image/{Id}/thumb</c>), or null while there's none.</summary>
    public long? ThumbVersion { get; init; }

    /// <summary>Like ThumbVersion, for the animated hover preview (<c>/apex-image/{Id}/preview</c>).</summary>
    public long? PreviewVersion { get; init; }

    /// <summary>The apex's own lead-in and tail, null where it uses the default.</summary>
    public double? OwnLeadInSeconds { get; init; }

    public double? OwnTailSeconds { get; init; }

    /// <summary>How long it plays before and after it: its own lead-in/tail, else the default.</summary>
    public ApexWindow Window { get; init; } = ApexWindow.Default;

    /// <summary>Opt-in to group this apex with the preceding apex in the same movie; it takes effect while
    /// their windows overlap (<see cref="GroupLeaderId"/>).</summary>
    public bool GroupWithPrevious { get; init; }

    /// <summary>The earliest apex's Id in this apex's active overlap group; null for singletons and leaders.
    /// <see cref="ApexRanges.Group"/> goes by it.</summary>
    public int? GroupLeaderId { get; init; }
}

/// <summary>An apex's own lead-in and tail in seconds; a null side uses the default.</summary>
public sealed record ApexWindowOverride(double? LeadInSeconds, double? TailSeconds)
{
    public static ApexWindowOverride None { get; } = new(null, null);
}

/// <summary>What the apex and highlight forms offer as actors: the movie's cast, ordered by name. What a
/// clip inherits is computed from the loaded scenes and highlights (<see cref="ClipActors"/>).</summary>
public sealed record ApexActorOptions(IReadOnlyList<SceneActorItem> Cast);

public sealed record ApexOperationResult(bool Success, string? ErrorMessage = null, int? ApexId = null)
{
    /// <summary>The change altered the movie's tags through its clips, so a host showing
    /// them should re-read them.</summary>
    public bool MovieTagsChanged { get; init; }

    public static ApexOperationResult Ok(int apexId) => new(true, null, apexId);
    public static ApexOperationResult Fail(string error) => new(false, error);
}

public interface IMovieApexService
{
    /// <summary>The movie's apexes ordered by time.</summary>
    Task<IReadOnlyList<ApexItem>> GetApexesAsync(int movieId, CancellationToken ct = default);

    /// <summary>Each of the movies' apexes as <see cref="GetApexesAsync"/> returns them, loaded in a fixed
    /// number of queries however many movies there are. Every id is in the result.</summary>
    Task<IReadOnlyDictionary<int, IReadOnlyList<ApexItem>>> GetApexesForMoviesAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct = default);

    /// <summary>As above, from effective actors the caller already loaded for the same movies.</summary>
    Task<IReadOnlyDictionary<int, IReadOnlyList<ApexItem>>> GetApexesForMoviesAsync(IReadOnlyCollection<int> movieIds, IReadOnlyDictionary<int, ClipActorsResult> effective, CancellationToken ct = default);

    /// <summary>The cast the apex form picks actors from.</summary>
    Task<ApexActorOptions> GetActorOptionsAsync(int movieId, CancellationToken ct = default);

    /// <summary>The lead-in and tail an apex without its own plays with.</summary>
    Task<ApexWindow> GetDefaultWindowAsync(CancellationToken ct = default);

    /// <summary>Adds an apex with actorIds as its own actors; none (null or empty) means it inherits them
    ///. Actors must be in the movie's cast. Its tags roll up to the movie through ClipTagSync.
    /// window sets its own lead-in/tail; null uses the defaults. groupWithPrevious opts into grouping
    /// with the preceding apex; it takes effect while their windows overlap.</summary>
    Task<ApexOperationResult> AddApexAsync(int movieId, double seconds, IReadOnlyCollection<int> tagIds, IReadOnlyCollection<int>? actorIds = null, ApexWindowOverride? window = null, bool groupWithPrevious = false, CancellationToken ct = default);

    /// <summary>Moves the apex and replaces its tags with tagIds and, unless null, its own actors with
    /// actorIds (empty: it goes back to inheriting), its own lead-in/tail with window, and its grouping
    /// opt-in with groupWithPrevious.</summary>
    Task<ApexOperationResult> UpdateApexAsync(int apexId, double seconds, IReadOnlyCollection<int> tagIds, IReadOnlyCollection<int>? actorIds = null, ApexWindowOverride? window = null, bool? groupWithPrevious = null, CancellationToken ct = default);

    /// <summary>Sets whether this apex is grouped with the preceding overlapping apex and recomputes
    /// the movie's active overlap groups. Turning it on fails, changing nothing, when the apex's window
    /// doesn't overlap the apex or group before it.</summary>
    Task<ApexOperationResult> SetGroupWithPreviousAsync(int apexId, bool groupWithPrevious, CancellationToken ct = default);

    Task<ApexOperationResult> DeleteApexAsync(int apexId, CancellationToken ct = default);

    /// <summary>Flips the apex's favorite flag and returns the new state; false when it doesn't exist.</summary>
    Task<bool> ToggleFavoriteAsync(int apexId, CancellationToken ct = default);
}

/// <summary>CRUD for per-movie apex markers; time validation lives in ApexRanges.
/// apexMedia, when present, reports each apex's hover preview and deletes it with the apex.
/// clipTags, when present, refreshes the movie's clip tags after each change. playbackSettings,
/// when present, gives the default apex window, else ApexWindow.Default. clipActors, when present,
/// wakes the stored-actor refresh after a delete the tracker can't see.</summary>
public class MovieApexService(
    IDbContextFactory<AppDbContext> dbFactory,
    IApexMediaService? apexMedia = null,
    IClipTagSyncService? clipTags = null,
    IApexPlaybackSettingsService? playbackSettings = null,
    ClipActorRefreshSignal? clipActors = null) : IMovieApexService
{
    public async Task<IReadOnlyList<ApexItem>> GetApexesAsync(int movieId, CancellationToken ct = default) =>
        (await GetApexesForMoviesAsync([movieId], ct))[movieId];

    public async Task<IReadOnlyDictionary<int, IReadOnlyList<ApexItem>>> GetApexesForMoviesAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct = default)
    {
        var movies = movieIds.Distinct().ToList();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await GetApexesForMoviesAsync(db, movies, await ClipAssignments.LoadEffectiveActorsAsync(db, movies, ct), ct);
    }

    public async Task<IReadOnlyDictionary<int, IReadOnlyList<ApexItem>>> GetApexesForMoviesAsync(IReadOnlyCollection<int> movieIds, IReadOnlyDictionary<int, ClipActorsResult> effective, CancellationToken ct = default)
    {
        var movies = movieIds.Distinct().ToList();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await GetApexesForMoviesAsync(db, movies, effective, ct);
    }

    private async Task<IReadOnlyDictionary<int, IReadOnlyList<ApexItem>>> GetApexesForMoviesAsync(AppDbContext db, List<int> movies, IReadOnlyDictionary<int, ClipActorsResult> effective, CancellationToken ct)
    {
        var apexes = await db.ReadSnapshotAsync(() => db.MovieApexes.AsNoTracking()
            .Include(a => a.ApexTags).ThenInclude(at => at.Tag).ThenInclude(t => t.ParentTag)
            .Include(a => a.ApexActors).ThenInclude(aa => aa.MovieActor).ThenInclude(ma => ma.Actor)
            .Where(a => movies.Contains(a.MovieId))
            .OrderBy(a => a.Seconds).ThenBy(a => a.Id)
            .ToListAsync(ct), ct);
        var ids = apexes.Select(a => a.Id).ToList();
        var exclusions = (await db.ApexTagExclusions.AsNoTracking().Where(e => movies.Contains(e.MovieId)).Select(e => new { e.ApexId, e.TagId }).ToListAsync(ct))
            .ToLookup(e => e.ApexId, e => e.TagId);
        // Only media /apex-image would serve counts (as for highlights): a variant the current cache mode
        // keeps, sampled for the apex's current time. Nothing is loaded when nothing is served.
        var anyServed = apexMedia is not null && (apexMedia.ServesPreview || apexMedia.ServesVariant(SceneMediaService.VariantThumb));
        var media = await ClipAssignments.LoadClipMediaVersionsAsync(db, ApexMediaService.Role, anyServed ? ids : [],
            variant => variant == SceneMediaService.VariantPreview ? apexMedia?.ServesPreview == true : apexMedia?.ServesVariant(variant) == true,
            (row, window) => apexMedia!.IsCurrent(row, window), ct);
        var sources = await ClipMediaSource.LoadAsync(db, media.IsEmpty ? [] : movies, ct);
        long? MediaVersion(MovieApex apex, string variant) => media.Of(apex.Id, variant, ApexMediaService.Window(apex.Seconds, sources.GetValueOrDefault(apex.MovieId)));

        var castCounts = (await db.MovieActors.Where(ma => movies.Contains(ma.MovieId)).GroupBy(ma => ma.MovieId).Select(g => new { MovieId = g.Key, Count = g.Count() }).ToListAsync(ct))
            .ToDictionary(g => g.MovieId, g => g.Count);
        var defaultWindow = await GetDefaultWindowAsync(ct);
        var apexesByMovie = apexes.ToLookup(a => a.MovieId);
        return movies.ToDictionary(movieId => movieId, movieId =>
        {
            var castCount = castCounts.GetValueOrDefault(movieId);
            return (IReadOnlyList<ApexItem>)apexesByMovie[movieId]
                .Select((a, i) => new ApexItem(a.Id, i + 1, a.Seconds, a.ApexTags
                    .Select(at => new SceneTagItem(at.TagId, at.Tag.Name, at.Tag.ParentTag?.Name))
                    .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList())
                {
                    IsFavorite = a.IsFavorite,
                    ExcludedTagIds = exclusions[a.Id].ToHashSet(),
                    Actors = a.ApexActors
                        .Select(aa => new SceneActorItem(aa.ActorId, aa.MovieActor.Actor.DisplayName))
                        .OrderBy(actor => actor.Name, StringComparer.OrdinalIgnoreCase)
                        .ToList(),
                    EffectiveActors = effective[movieId].Apexes.GetValueOrDefault(a.Id, EffectiveActors.None),
                    CastCount = castCount,
                    ThumbVersion = MediaVersion(a, SceneMediaService.VariantThumb),
                    PreviewVersion = MediaVersion(a, SceneMediaService.VariantPreview),
                    OwnLeadInSeconds = a.LeadInSeconds,
                    OwnTailSeconds = a.TailSeconds,
                    Window = ApexRanges.Resolve(a.LeadInSeconds, a.TailSeconds, defaultWindow),
                    GroupWithPrevious = a.GroupWithPrevious,
                    GroupLeaderId = a.GroupLeaderId,
                })
                .ToList();
        });
    }

    public async Task<ApexWindow> GetDefaultWindowAsync(CancellationToken ct = default) =>
        playbackSettings is null ? ApexWindow.Default : await playbackSettings.GetEffectiveAsync(ct);

    public async Task<ApexActorOptions> GetActorOptionsAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await ClipAssignments.LoadActorOptionsAsync(db, movieId, ct);
    }

    public async Task<ApexOperationResult> AddApexAsync(int movieId, double seconds, IReadOnlyCollection<int> tagIds, IReadOnlyCollection<int>? actorIds = null, ApexWindowOverride? window = null, bool groupWithPrevious = false, CancellationToken ct = default)
    {
        using var edits = await ApexGroupMaintenance.LockAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies.Where(m => m.Id == movieId).Select(m => new { m.MediaDurationSeconds }).FirstOrDefaultAsync(ct);
        if (movie is null)
        {
            return ApexOperationResult.Fail("Movie not found.");
        }
        if (ApexRanges.ValidateTime(seconds, movie.MediaDurationSeconds) is { } error)
        {
            return ApexOperationResult.Fail(error);
        }
        window ??= ApexWindowOverride.None;
        if (ApexRanges.ValidateWindow(window.LeadInSeconds, window.TailSeconds) is { } windowError)
        {
            return ApexOperationResult.Fail(windowError);
        }
        var distinctTagIds = tagIds.Distinct().ToList();
        if (await db.Tags.CountAsync(t => distinctTagIds.Contains(t.Id) && !t.IsActorTag, ct) != distinctTagIds.Count)
        {
            return ApexOperationResult.Fail("Tag not found.");
        }
        // None given means none of its own: it inherits.
        var distinctActorIds = actorIds?.Distinct().ToList() ?? [];
        if (await ClipAssignments.ValidateActorsAsync(db, movieId, distinctActorIds, ct) is { } actorError)
        {
            return ApexOperationResult.Fail(actorError);
        }

        var apex = new MovieApex
        {
            MovieId = movieId,
            Seconds = seconds,
            LeadInSeconds = window.LeadInSeconds,
            TailSeconds = window.TailSeconds,
            GroupWithPrevious = groupWithPrevious,
            CreatedAt = DateTime.UtcNow
        };
        foreach (var tagId in distinctTagIds)
        {
            apex.ApexTags.Add(new ApexTag { TagId = tagId });
        }
        foreach (var actorId in distinctActorIds)
        {
            apex.ApexActors.Add(new ApexActor { MovieId = movieId, ActorId = actorId });
        }
        var defaultWindow = await GetDefaultWindowAsync(ct);
        // The apex and its movie's regrouping (which needs its Id) land together.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            db.MovieApexes.Add(apex);
            await db.SaveChangesAsync(ct);
            await ApexGroupMaintenance.RecomputeMovieAsync(db, movieId, movie.MediaDurationSeconds, defaultWindow, ct);
            await transaction.CommitAsync(ct);
        }
        edits.Dispose();
        var tagsChanged = clipTags is not null && await clipTags.RefreshAsync(movieId, ct);
        // Made now rather than on the next visit, so hovering it soon shows its clip.
        if (apexMedia is not null) await apexMedia.EnsureQueuedAsync(movieId, ct);
        return ApexOperationResult.Ok(apex.Id) with { MovieTagsChanged = tagsChanged };
    }

    public async Task<ApexOperationResult> UpdateApexAsync(int apexId, double seconds, IReadOnlyCollection<int> tagIds, IReadOnlyCollection<int>? actorIds = null, ApexWindowOverride? window = null, bool? groupWithPrevious = null, CancellationToken ct = default)
    {
        using var edits = await ApexGroupMaintenance.LockAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var apex = await db.MovieApexes.Include(a => a.Movie).Include(a => a.ApexTags).Include(a => a.ApexActors).FirstOrDefaultAsync(a => a.Id == apexId, ct);
        if (apex is null)
        {
            return ApexOperationResult.Fail("Apex not found.");
        }
        if (ApexRanges.ValidateTime(seconds, apex.Movie.MediaDurationSeconds) is { } error)
        {
            return ApexOperationResult.Fail(error);
        }
        if (window is not null && ApexRanges.ValidateWindow(window.LeadInSeconds, window.TailSeconds) is { } windowError)
        {
            return ApexOperationResult.Fail(windowError);
        }
        var distinctTagIds = tagIds.Distinct().ToList();
        if (await db.Tags.CountAsync(t => distinctTagIds.Contains(t.Id) && !t.IsActorTag, ct) != distinctTagIds.Count)
        {
            return ApexOperationResult.Fail("Tag not found.");
        }
        var distinctActorIds = actorIds?.Distinct().ToList();
        if (distinctActorIds is not null && await ClipAssignments.ValidateActorsAsync(db, apex.MovieId, distinctActorIds, ct) is { } actorError)
        {
            return ApexOperationResult.Fail(actorError);
        }

        var moved = apex.Seconds != seconds;
        apex.Seconds = seconds;
        if (window is not null)
        {
            apex.LeadInSeconds = window.LeadInSeconds;
            apex.TailSeconds = window.TailSeconds;
        }
        if (groupWithPrevious is { } grouped)
        {
            apex.GroupWithPrevious = grouped;
        }
        foreach (var removed in apex.ApexTags.Where(at => !distinctTagIds.Contains(at.TagId)).ToList())
        {
            apex.ApexTags.Remove(removed);
        }
        foreach (var tagId in distinctTagIds.Where(id => apex.ApexTags.All(at => at.TagId != id)).ToList())
        {
            apex.ApexTags.Add(new ApexTag { TagId = tagId });
        }
        if (distinctActorIds is not null)
        {
            // An actor who leaves the apex's own actors takes their own tags on it along.
            var removedActorIds = apex.ApexActors.Where(aa => !distinctActorIds.Contains(aa.ActorId)).Select(aa => aa.ActorId).ToList();
            db.ApexActorTags.RemoveRange(await db.ApexActorTags.Where(t => t.ApexId == apex.Id && removedActorIds.Contains(t.ActorId)).ToListAsync(ct));
            foreach (var removed in apex.ApexActors.Where(aa => !distinctActorIds.Contains(aa.ActorId)).ToList())
            {
                apex.ApexActors.Remove(removed);
            }
            foreach (var actorId in distinctActorIds.Where(id => apex.ApexActors.All(aa => aa.ActorId != id)))
            {
                apex.ApexActors.Add(new ApexActor { MovieId = apex.MovieId, ActorId = actorId });
            }
        }
        var defaultWindow = await GetDefaultWindowAsync(ct);
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.SaveChangesAsync(ct);
            await ApexGroupMaintenance.RecomputeMovieAsync(db, apex.MovieId, apex.Movie.MediaDurationSeconds, defaultWindow, ct);
            await transaction.CommitAsync(ct);
        }
        edits.Dispose();
        var tagsChanged = clipTags is not null && await clipTags.RefreshAsync(apex.MovieId, ct);
        if (moved && apexMedia is not null) await apexMedia.EnsureQueuedAsync(apex.MovieId, ct);
        return ApexOperationResult.Ok(apex.Id) with { MovieTagsChanged = tagsChanged };
    }

    public async Task<ApexOperationResult> SetGroupWithPreviousAsync(int apexId, bool groupWithPrevious, CancellationToken ct = default)
    {
        using var edits = await ApexGroupMaintenance.LockAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var apex = await db.MovieApexes.FirstOrDefaultAsync(a => a.Id == apexId, ct);
        if (apex is null)
        {
            return ApexOperationResult.Fail("Apex not found.");
        }

        var defaultWindow = await GetDefaultWindowAsync(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        apex.GroupWithPrevious = groupWithPrevious;
        await db.SaveChangesAsync(ct);
        await ApexGroupMaintenance.RecomputeMovieAsync(db, apex.MovieId, defaultWindow, ct);
        // Regrouping leaves an apex that doesn't overlap the one before it on its own; say so rather than
        // keep an opt-in that the user asked for but that does nothing.
        if (groupWithPrevious && apex.GroupLeaderId is null)
        {
            await transaction.RollbackAsync(ct);
            return ApexOperationResult.Fail("This apex's clip doesn't overlap the previous apex's, so it can't be grouped with it.");
        }
        await transaction.CommitAsync(ct);
        return ApexOperationResult.Ok(apex.Id);
    }

    public async Task<bool> ToggleFavoriteAsync(int apexId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var apex = await db.MovieApexes.FirstOrDefaultAsync(a => a.Id == apexId, ct);
        if (apex is null) return false;

        apex.IsFavorite = !apex.IsFavorite;
        apex.FavoritedAt = apex.IsFavorite ? DateTime.UtcNow : null;
        await db.SaveChangesAsync(ct);
        return apex.IsFavorite;
    }

    public async Task<ApexOperationResult> DeleteApexAsync(int apexId, CancellationToken ct = default)
    {
        using var edits = await ApexGroupMaintenance.LockAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movieId = await db.MovieApexes.Where(a => a.Id == apexId).Select(a => (int?)a.MovieId).FirstOrDefaultAsync(ct);
        if (movieId is null)
        {
            return ApexOperationResult.Fail("Apex not found.");
        }
        var defaultWindow = await GetDefaultWindowAsync(ct);
        // The delete and the regrouping it causes (a follower of the deleted leader takes over) land together.
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            // ExecuteDelete bypasses ClipActorStaleInterceptor. Before the delete, because this locks the movie's row on
            // Postgres, which ClipActorSync also takes first: the other way round, each could hold what the other needs.
            await ClipActorStale.MarkAsync(db, movieId.Value, ct);
            var deleted = await db.MovieApexes.Where(a => a.Id == apexId).ExecuteDeleteAsync(ct);
            if (deleted == 0)
            {
                return ApexOperationResult.Fail("Apex not found.");
            }
            await ApexGroupMaintenance.RecomputeMovieAsync(db, movieId.Value, defaultWindow, ct);
            await transaction.CommitAsync(ct);
        }
        edits.Dispose();
        clipActors?.Signal();
        if (apexMedia is not null)
        {
            await apexMedia.DeleteForApexAsync(apexId, ct);
        }
        var tagsChanged = clipTags is not null && await clipTags.RefreshAsync(movieId.Value, ct);
        return ApexOperationResult.Ok(apexId) with { MovieTagsChanged = tagsChanged };
    }
}
