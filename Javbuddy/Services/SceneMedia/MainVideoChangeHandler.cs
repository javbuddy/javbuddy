using Javbuddy.Data;
using Javbuddy.Services.Trickplay;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.SceneMedia;

/// <summary>Told about a change to a movie's video files or primary version, so media sampled from the
/// previous main file is replaced. <c>previous</c> is the main file from before the change.</summary>
public interface IMainVideoChangeHandler
{
    /// <summary>Call before saving the change, with <paramref name="next"/> as the main file it
    /// leaves: re-records the cache rows whose file the movie alone can no longer tell. Doing this
    /// first means no request sees the new files while those rows still look current.</summary>
    Task RecordPreviousFileAsync(int movieId, ClipMediaSource previous, ClipMediaSource next, CancellationToken ct = default);

    /// <summary>Call once the change is saved. When the main file is another one now, the movie's
    /// clip media, highlight trickplay and timeline are queued; the timeline of a version the user
    /// picked is queued even with "Generate trickplay for new movie files" off. True when the
    /// timeline was asked for, so the caller needn't ask again.</summary>
    Task<bool> OnMovieFilesChangedAsync(int movieId, ClipMediaSource previous, bool pickedByUser, CancellationToken ct = default);
}

/// <summary>The media services are resolved only when a change needs them, so a refresh that finds nothing new doesn't
/// create them.</summary>
public sealed class MainVideoChangeHandler(
    IDbContextFactory<AppDbContext> dbFactory,
    ITrickplayTrigger trickplayTrigger,
    TrickplayGenerationTracker generationTracker,
    IServiceScopeFactory scopeFactory) : IMainVideoChangeHandler
{
    public async Task RecordPreviousFileAsync(int movieId, ClipMediaSource previous, ClipMediaSource next, CancellationToken ct = default)
    {
        var change = Compare(previous, next);
        var countChanged = previous.FileName is not null && previous.MultipleVersions != next.MultipleVersions;
        if (!(change.Replaced || change.Appeared || change.Probed || countChanged)) return;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (change.Appeared)
        {
            await RestampAsync(db, movieId, null, ClipMediaSource.UnknownKey, ct);
        }
        else if (change.Replaced || countChanged)
        {
            // Rows without a recorded file are judged by the movie's number of versions, which is
            // changing or no longer tells where they came from: record what's known now. With one
            // version they were that file's; with several it can't be told. Nor do they show the right eye when it isn't
            // the one the frame's shape says.
            await RestampAsync(db, movieId, null, previous.MultipleVersions || previous.OtherEye ? ClipMediaSource.UnknownKey : previous.Key, ct);
        }
        if (change.Probed && previous.ShowsSameEyeAs(next))
        {
            // Rows sampled while only the name was known get the content they can now be told by.
            await RestampAsync(db, movieId, previous.Key, next.Key, ct);
        }
    }

    public async Task<bool> OnMovieFilesChangedAsync(int movieId, ClipMediaSource previous, bool pickedByUser, CancellationToken ct = default)
    {
        ClipMediaSource current;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            current = await ClipMediaSource.LoadAsync(db, movieId, ct);
        }
        var change = Compare(previous, current);
        // A run still working on the old file is no progress towards the new one's timeline.
        if (change.Replaced || change.Appeared) generationTracker.SetMainFile(movieId, current.Identity);
        // A first probe is queued too: rows from before a replacement that couldn't be probed are stale now.
        if (!(change.Replaced || change.Appeared || change.Probed) || current.FileName is null) return false;

        if (pickedByUser)
        {
            await trickplayTrigger.OnRescanAsync(movieId, ct);
        }
        else
        {
            await trickplayTrigger.OnVideoFilesChangedAsync(movieId, ct);
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ISceneMediaService>().EnsureQueuedAsync(movieId, ct);
        // Covers the highlights' own trickplay too.
        await scope.ServiceProvider.GetRequiredService<IHighlightMediaService>().EnsureQueuedAsync(movieId, ct);
        await scope.ServiceProvider.GetRequiredService<IApexMediaService>().EnsureQueuedAsync(movieId, ct);
        return true;
    }

    /// <summary>Appeared: no file row before (a new movie, one whose folder had been emptied, or an
    /// old record). Probed: the same file, probed for the first time.</summary>
    private static (bool Replaced, bool Appeared, bool Probed) Compare(ClipMediaSource previous, ClipMediaSource current)
    {
        var replaced = previous.IsReplacedBy(current);
        return (replaced,
            previous.FileName is null && current.FileName is not null,
            !replaced && previous.FileName is not null && previous.Identity is null && current.Identity is not null);
    }

    /// <summary>Changes the recorded file of the movie's clip media rows stamped <paramref name="from"/>.
    /// Filtered by the movie's code first, which the cache's index starts with.</summary>
    private static async Task RestampAsync(AppDbContext db, int movieId, string? from, string? to, CancellationToken ct)
    {
        var code = await db.Movies.Where(m => m.Id == movieId).Select(m => m.Code).FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(code)) return;

        var rows = db.CachedImages.Where(c => c.Code == code);
        rows = from is null ? rows.Where(c => c.SourceIdentity == null) : rows.Where(c => c.SourceIdentity == from);
        await rows
            .Where(c => (c.Role == SceneMediaService.Role && db.Scenes.Any(s => s.Id == c.Index && s.MovieId == movieId))
                || (c.Role == HighlightMediaService.Role && db.MovieHighlights.Any(h => h.Id == c.Index && h.MovieId == movieId))
                || (c.Role == ApexMediaService.Role && db.MovieApexes.Any(a => a.Id == c.Index && a.MovieId == movieId)))
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.SourceIdentity, to), ct);
    }
}
