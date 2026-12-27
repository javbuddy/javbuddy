using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Playback;

/// <summary>Saves with the playbacks of a movie or clip about to be deleted what goes with it: who and what was in it, as it
/// is then. The changes are staged on the context; the caller saves them together with the delete.</summary>
public static class PlaybackDetails
{
    /// <summary>For a movie: its studio, label, series, director and year with each of its playbacks, its cast and tags with
    /// those of the movie itself, and each clip's own with that clip's. What the movie has none of (added again, and
    /// deleted before its metadata came) stays as an earlier deletion saved it.</summary>
    public static async Task KeepMovieAsync(AppDbContext db, Movie movie, CancellationToken ct = default)
    {
        var playbacks = await db.MoviePlaybacks.Where(p => p.MovieId == movie.Id).ToListAsync(ct);
        if (playbacks.Count == 0) return;

        // An unidentified performer is deleted with the movie.
        var unidentified = await db.Actors.Where(a => a.PlaceholderMovieId == movie.Id).Select(a => a.Id).ToListAsync(ct);
        foreach (var kind in new[] { PlaybackKind.Scene, PlaybackKind.Highlight, PlaybackKind.Apex }) await KeepClipsAsync(db, movie.Id, kind, clipIds: null, unidentified, ct);

        foreach (var playback in playbacks)
        {
            playback.MovieStudio = movie.MetaStudio ?? playback.MovieStudio;
            playback.MovieLabel = movie.MetaLabel ?? playback.MovieLabel;
            playback.MovieSeries = movie.MetaSeries ?? playback.MovieSeries;
            playback.MovieDirector = movie.MetaDirector ?? playback.MovieDirector;
            playback.MovieReleaseYear = movie.MetaReleaseDate?.Year ?? playback.MovieReleaseYear;
        }

        var actorIds = await db.MovieActors.Where(a => a.MovieId == movie.Id && !unidentified.Contains(a.ActorId)).Select(a => a.ActorId).ToListAsync(ct);
        var tagIds = await db.MovieTags.Where(t => t.MovieId == movie.Id).Select(t => t.TagId).ToListAsync(ct);
        // A clip deleted before clips' actors were saved counts for the whole cast, as it did until now.
        var whole = playbacks.Where(p => p.Kind == PlaybackKind.Movie || !p.ClipDetailsKept).ToList();
        var wholeIds = whole.Select(p => p.Id).ToList();
        if (actorIds.Count > 0)
        {
            db.MoviePlaybackActors.RemoveRange(await db.MoviePlaybackActors.Where(a => wholeIds.Contains(a.PlaybackId) && !actorIds.Contains(a.ActorId)).ToListAsync(ct));
            await AddActorsAsync(db, [.. from id in wholeIds from actorId in actorIds select (id, actorId)], ct);
            foreach (var clip in whole.Where(p => p.Kind != PlaybackKind.Movie)) clip.ClipDetailsKept = true;
        }
        if (tagIds.Count > 0)
        {
            db.MoviePlaybackTags.RemoveRange(await db.MoviePlaybackTags.Where(t => wholeIds.Contains(t.PlaybackId) && !tagIds.Contains(t.TagId)).ToListAsync(ct));
            await AddTagsAsync(db, [.. from id in wholeIds from tagId in tagIds select (id, tagId)], ct);
        }
    }

    /// <summary>For clips of one kind: the actors and tags of each, own and inherited, with its playbacks. Those of an apex
    /// that played in a group are added to what the playback already has.</summary>
    public static Task KeepClipsAsync(AppDbContext db, int movieId, PlaybackKind kind, IReadOnlyCollection<int> clipIds, CancellationToken ct = default) =>
        KeepClipsAsync(db, movieId, kind, clipIds, [], ct);

    /// <param name="clipIds">Null for all of the movie's.</param>
    private static async Task KeepClipsAsync(AppDbContext db, int movieId, PlaybackKind kind, IReadOnlyCollection<int>? clipIds, IReadOnlyCollection<int> withoutActorIds, CancellationToken ct)
    {
        var played = (await Played(db, movieId, kind).ToListAsync(ct)).Where(p => clipIds is null || clipIds.Contains(p.ClipId)).ToList();
        if (played.Count == 0) return;

        var playedClips = played.Select(p => p.ClipId).Distinct().ToList();
        // Computed, not read from the stored ones, which trail an edit by a moment.
        var actors = await ClipAssignments.LoadEffectiveActorsAsync(db, movieId, ct);
        var tags = (await TagsOf(db, kind).Where(t => playedClips.Contains(t.OwnerId)).Distinct().ToListAsync(ct)).ToLookup(t => t.OwnerId, t => t.TagId);

        await AddActorsAsync(db, [.. from p in played from actorId in ActorsOf(p.ClipId).Except(withoutActorIds) select (p.PlaybackId, actorId)], ct);
        await AddTagsAsync(db, [.. from p in played from tagId in tags[p.ClipId] select (p.PlaybackId, tagId)], ct);
        var ids = played.Select(p => p.PlaybackId).Distinct().ToList();
        foreach (var playback in await db.MoviePlaybacks.Where(p => ids.Contains(p.Id)).ToListAsync(ct)) playback.ClipDetailsKept = true;

        IEnumerable<int> ActorsOf(int clipId)
        {
            var clips = kind switch
            {
                PlaybackKind.Scene => actors.Scenes,
                PlaybackKind.Highlight => actors.Highlights,
                _ => actors.Apexes,
            };
            return clips.GetValueOrDefault(clipId, EffectiveActors.None).Actors.Select(a => a.ActorId);
        }
    }

    private static IQueryable<PlayedClip> Played(AppDbContext db, int movieId, PlaybackKind kind)
    {
        var playbacks = db.MoviePlaybacks.Where(p => p.MovieId == movieId);
        return kind switch
        {
            PlaybackKind.Scene => playbacks.Where(p => p.SceneId != null).Select(p => new PlayedClip(p.Id, p.SceneId!.Value)),
            PlaybackKind.Highlight => playbacks.Where(p => p.HighlightId != null).Select(p => new PlayedClip(p.Id, p.HighlightId!.Value)),
            _ => playbacks.SelectMany(p => p.Apexes, (p, link) => new PlayedClip(p.Id, link.ApexId)),
        };
    }

    private static IQueryable<OwnerTag> TagsOf(AppDbContext db, PlaybackKind kind) => kind switch
    {
        PlaybackKind.Scene => ClipRollupQueries.SceneTags(db),
        PlaybackKind.Highlight => ClipRollupQueries.HighlightTags(db),
        _ => ClipRollupQueries.ApexTags(db),
    };

    private static async Task AddActorsAsync(AppDbContext db, IReadOnlyCollection<(int PlaybackId, int ActorId)> links, CancellationToken ct)
    {
        var ids = links.Select(l => l.PlaybackId).Distinct().ToList();
        var known = (await db.MoviePlaybackActors.AsNoTracking().Where(a => ids.Contains(a.PlaybackId)).ToListAsync(ct)).Select(a => (a.PlaybackId, a.ActorId));
        db.MoviePlaybackActors.AddRange(links.Except(known).Select(l => new MoviePlaybackActor { PlaybackId = l.PlaybackId, ActorId = l.ActorId }));
    }

    private static async Task AddTagsAsync(AppDbContext db, IReadOnlyCollection<(int PlaybackId, int TagId)> links, CancellationToken ct)
    {
        var ids = links.Select(l => l.PlaybackId).Distinct().ToList();
        var known = (await db.MoviePlaybackTags.AsNoTracking().Where(t => ids.Contains(t.PlaybackId)).ToListAsync(ct)).Select(t => (t.PlaybackId, t.TagId));
        db.MoviePlaybackTags.AddRange(links.Except(known).Select(l => new MoviePlaybackTag { PlaybackId = l.PlaybackId, TagId = l.TagId }));
    }

    private sealed record PlayedClip(int PlaybackId, int ClipId);
}
