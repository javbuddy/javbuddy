using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Playback;

/// <summary>Saves with the playbacks of a movie or clip about to be deleted what goes with it: who and what was in it, as it
/// is then. The changes are staged on the context; the caller saves them together with the delete.</summary>
public static class PlaybackDetails
{
    /// <summary>For a movie: its studio, label, series, director, year and whether it is VR with each of its playbacks, its
    /// cast and tags with those of the movie itself, and each clip's own with that clip's. What the movie has none of
    /// (added again, and deleted before its metadata came) stays as an earlier deletion saved it.</summary>
    public static async Task KeepMovieAsync(AppDbContext db, Movie movie, CancellationToken ct = default)
    {
        var playbacks = await db.MoviePlaybacks.Where(p => p.MovieId == movie.Id).ToListAsync(ct);
        if (playbacks.Count == 0) return;

        // An unidentified performer is deleted with the movie.
        var unidentified = await db.Actors.Where(a => a.PlaceholderMovieId == movie.Id).Select(a => a.Id).ToListAsync(ct);
        await KeepAsync(db, movie.Id, await PlayedClipsAsync(db, movie.Id, ct), unidentified, ct);

        foreach (var playback in playbacks)
        {
            playback.MovieStudio = movie.MetaStudio ?? playback.MovieStudio;
            playback.MovieLabel = movie.MetaLabel ?? playback.MovieLabel;
            playback.MovieSeries = movie.MetaSeries ?? playback.MovieSeries;
            playback.MovieDirector = movie.MetaDirector ?? playback.MovieDirector;
            playback.MovieReleaseYear = movie.MetaReleaseDate?.Year ?? playback.MovieReleaseYear;
            // Without a file nobody can tell: the format goes with it.
            playback.MovieIsVr = movie.IsVr ? true : movie.LocalFileSizeBytes is not null ? false : playback.MovieIsVr;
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

    /// <summary>For some of a movie's clips: the actors and tags of each with its playbacks, as the Scenes page has them. Those
    /// of an apex that played in a group are added to what the playback already has.</summary>
    public static async Task KeepClipsAsync(AppDbContext db, int movieId, IReadOnlyCollection<(PlaybackKind Kind, int Id)> clips, CancellationToken ct = default)
    {
        if (clips.Count == 0) return;
        await KeepAsync(db, movieId, [.. (await PlayedClipsAsync(db, movieId, ct)).Where(p => clips.Contains((p.Kind, p.ClipId)))], withoutActorIds: [], ct);
    }

    private static async Task KeepAsync(AppDbContext db, int movieId, IReadOnlyCollection<PlayedClip> played, IReadOnlyCollection<int> withoutActorIds, CancellationToken ct)
    {
        if (played.Count == 0) return;

        // Computed, not read from the stored ones, which trail an edit by a moment.
        var clips = await ClipAssignments.LoadClipsAsync(db, [movieId], ct);
        var actors = clips.EffectiveActors[movieId];
        var tags = await ClipAssignments.LoadClipTagIdsAsync(db, clips.Rows, movieId, ct);

        await AddActorsAsync(db, [.. from p in played from actor in ActorsOf(p).Actors where !withoutActorIds.Contains(actor.ActorId) select (p.PlaybackId, actor.ActorId)], ct);
        await AddTagsAsync(db, [.. from p in played from tagId in TagsOf(p) select (p.PlaybackId, tagId)], ct);
        var ids = played.Select(p => p.PlaybackId).Distinct().ToList();
        foreach (var playback in await db.MoviePlaybacks.Where(p => ids.Contains(p.Id)).ToListAsync(ct)) playback.ClipDetailsKept = true;

        EffectiveActors ActorsOf(PlayedClip clip) => Of(clip.Kind, actors.Scenes, actors.Highlights, actors.Apexes).GetValueOrDefault(clip.ClipId, EffectiveActors.None);

        IEnumerable<int> TagsOf(PlayedClip clip) => Of(clip.Kind, tags.Scenes, tags.Highlights, tags.Apexes)[clip.ClipId];
    }

    private static T Of<T>(PlaybackKind kind, T scenes, T highlights, T apexes) => kind switch
    {
        PlaybackKind.Scene => scenes,
        PlaybackKind.Highlight => highlights,
        _ => apexes,
    };

    private static async Task<List<PlayedClip>> PlayedClipsAsync(AppDbContext db, int movieId, CancellationToken ct)
    {
        var playbacks = db.MoviePlaybacks.Where(p => p.MovieId == movieId);
        return
        [
            .. await playbacks.Where(p => p.SceneId != null).Select(p => new PlayedClip(p.Id, PlaybackKind.Scene, p.SceneId!.Value)).ToListAsync(ct),
            .. await playbacks.Where(p => p.HighlightId != null).Select(p => new PlayedClip(p.Id, PlaybackKind.Highlight, p.HighlightId!.Value)).ToListAsync(ct),
            .. await playbacks.SelectMany(p => p.Apexes, (p, link) => new PlayedClip(p.Id, PlaybackKind.Apex, link.ApexId)).ToListAsync(ct),
        ];
    }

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

    private sealed record PlayedClip(int PlaybackId, PlaybackKind Kind, int ClipId);
}
