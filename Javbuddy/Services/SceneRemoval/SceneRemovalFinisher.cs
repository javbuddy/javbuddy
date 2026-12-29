using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Playback;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.VideoRepair;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.SceneRemoval;

/// <summary>A subtitle file and the retimed copy waiting beside it.</summary>
public sealed record PendingSubtitle(string Path, string StagingPath);

/// <summary>What a <see cref="PendingSceneRemoval"/> still has to apply.</summary>
public sealed record SceneRemovalWork(IReadOnlyList<SceneCut> Cuts, double OriginalDurationSeconds, double NewDurationSeconds, IReadOnlyList<PendingSubtitle> Subtitles)
{
    /// <summary>The clips deleted with their footage, once the clips have been moved: their images still have to go.</summary>
    public RemovedClips Removed { get; init; } = new([], [], []);
}

public sealed record RemovedClips(IReadOnlyList<int> SceneIds, IReadOnlyList<int> HighlightIds, IReadOnlyList<int> ApexIds);

/// <summary>Held by a removal from before it saves its <see cref="PendingSceneRemoval"/> until that is finished, and by the
/// startup pass over what an earlier run left. Without it, that pass would take a removal whose file is about to be swapped
/// for one that never got there, and discard it.</summary>
public static class SceneRemovalLock
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<IDisposable> TakeAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        return new Lease();
    }

    private sealed class Lease : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0) Gate.Release();
        }
    }
}

public interface ISceneRemovalFinisher
{
    /// <summary>Finishes the movie's pending removal, if there is one: moves its clips and subtitles when the shortened file
    /// is in place, discards the removal when the original still is. False when it has to wait, because the file can't be
    /// seen right now. Call it with <see cref="SceneRemovalLock"/> held.</summary>
    Task<bool> FinishAsync(int movieId, CancellationToken ct = default);

    /// <summary><see cref="FinishAsync"/> for every pending removal. Returns how many still have to wait.</summary>
    Task<int> FinishAllAsync(CancellationToken ct = default);
}

/// <summary>The one path that applies a cut to the database and the subtitle files, used right after the file was swapped and
/// again at startup and every few minutes for what is left, so a crash in between changes nothing about the outcome.</summary>
public sealed class SceneRemovalFinisher(
    IDbContextFactory<AppDbContext> dbFactory,
    ILibraryFolderResolver folderResolver,
    IApexPlaybackSettingsService playbackSettings,
    ISceneMediaService sceneMedia,
    IHighlightMediaService highlightMedia,
    IApexMediaService apexMedia,
    IClipTagSyncService clipTags,
    ClipActorRefreshSignal clipActors,
    SceneEditLock editLock,
    IMovieLocalRefreshService localRefresh,
    INfoSyncService nfoSync,
    MovieChangeNotifier movieChangeNotifier,
    TimeProvider timeProvider,
    ILogger<SceneRemovalFinisher> logger) : ISceneRemovalFinisher
{
    public async Task<int> FinishAllAsync(CancellationToken ct = default)
    {
        using var held = await SceneRemovalLock.TakeAsync(ct);
        List<int> movieIds;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            movieIds = await db.PendingSceneRemovals.OrderBy(p => p.Id).Select(p => p.MovieId).ToListAsync(ct);
        }
        var waiting = 0;
        foreach (var movieId in movieIds)
        {
            try
            {
                if (!await FinishAsync(movieId, ct)) waiting++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Finishing the scene removal of movie #{MovieId} failed; it is tried again later", movieId);
                waiting++;
            }
        }
        return waiting;
    }

    public async Task<bool> FinishAsync(int movieId, CancellationToken ct = default)
    {
        PendingSceneRemoval? pending;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            pending = await db.PendingSceneRemovals.AsNoTracking().FirstOrDefaultAsync(p => p.MovieId == movieId, ct);
        }
        if (pending is null) return true;

        // An unmounted share looks the same as a deleted file, and only one of them comes back.
        if (await FindFileAsync(pending, ct) is not { } file) return false;

        var work = JsonSerializer.Deserialize<SceneRemovalWork>(pending.WorkJson)
            ?? throw new InvalidOperationException($"The pending scene removal of movie #{movieId} can't be read.");
        if (file.Length != pending.NewLength && !pending.ClipsMoved)
        {
            if (file.Length != pending.OriginalLength)
            {
                logger.LogWarning("Discarding the scene removal of {Path}: another file has taken its place, so its scenes were left as they are", pending.FilePath);
            }
            foreach (var subtitle in work.Subtitles) BestEffortFile.TryDeleteFile(subtitle.StagingPath);
            await DeletePendingAsync(pending.Id, ct);
            return true;
        }

        // From here on it is finished even if the user cancels: the original is gone.
        if (!pending.ClipsMoved) work = await MoveClipsAsync(pending, work);
        MoveSubtitles(work.Subtitles, file.DirectoryName!);
        // Not only after moving the clips just now: an earlier attempt may have got no further than that.
        clipActors.Signal();
        foreach (var id in work.Removed.SceneIds) await sceneMedia.DeleteForSceneAsync(id, CancellationToken.None);
        foreach (var id in work.Removed.HighlightIds) await highlightMedia.DeleteForHighlightAsync(id, CancellationToken.None);
        foreach (var id in work.Removed.ApexIds) await apexMedia.DeleteForApexAsync(id, CancellationToken.None);
        await clipTags.RefreshAsync(movieId, CancellationToken.None);
        await RefreshFileAsync(movieId);
        await UpdateRuntimeAsync(movieId, work.NewDurationSeconds);
        await DeletePendingAsync(pending.Id, CancellationToken.None);
        movieChangeNotifier.NotifyChanged();
        return true;
    }

    /// <summary>The removal's video file, also when it was renamed since. Null while there is none to be seen.</summary>
    private async Task<FileInfo?> FindFileAsync(PendingSceneRemoval pending, CancellationToken ct)
    {
        var file = new FileInfo(pending.FilePath);
        if (file.Exists) return file;

        if (await MovieVideoFiles.FindMainAsync(dbFactory, folderResolver, pending.MovieId, ct) is not { } main) return null;
        // A parked original means the swap itself was interrupted; that is cleaned up first (LibraryStagingJournal).
        var folder = Path.GetDirectoryName(main.Path)!;
        return Directory.EnumerateFiles(folder, $"*{VideoFileReplacer.BackupInfix}*{VideoFileReplacer.BackupSuffix}").Any()
            ? null
            : new FileInfo(main.Path);
    }

    /// <summary>One that can't be replaced is only logged: holding up the rest for it would leave the clips' tags and the file's
    /// data out of date, and block every later removal.</summary>
    private void MoveSubtitles(IReadOnlyList<PendingSubtitle> subtitles, string folder)
    {
        foreach (var subtitle in subtitles)
        {
            // The movie's folder may have been renamed since.
            var staging = Path.Combine(folder, Path.GetFileName(subtitle.StagingPath));
            if (!File.Exists(staging)) continue;
            try
            {
                var target = Path.Combine(folder, Path.GetFileName(subtitle.Path));
                LibraryFile.TryCopyUnixMode(target, staging);
                File.Move(staging, target, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "The subtitle {Path} couldn't be replaced with the one that fits the shortened video, which stays beside it as {Staging}", subtitle.Path, staging);
            }
        }
    }

    private async Task<SceneRemovalWork> MoveClipsAsync(PendingSceneRemoval pending, SceneRemovalWork work)
    {
        var movieId = pending.MovieId;
        var cuts = work.Cuts;
        List<int> removedScenes = [], removedHighlights = [], removedApexes = [];
        using (await ApexGroupMaintenance.LockAsync(CancellationToken.None))
        using (await editLock.TakeAsync(CancellationToken.None))
        {
            var defaultWindow = await playbackSettings.GetEffectiveAsync(CancellationToken.None);
            await using var db = await dbFactory.CreateDbContextAsync();
            await using var transaction = await db.Database.BeginTransactionAsync();
            // First, so this takes the movie's row before the clips', as ClipActorSync does.
            await ClipActorStale.MarkAsync(db, movieId, CancellationToken.None);

            var scenes = SceneRanges.ResolveEffectiveRanges(
                await db.Scenes.Where(s => s.MovieId == movieId).ToListAsync(),
                work.OriginalDurationSeconds);
            // Before the scenes move.
            var removedSceneSeconds = SceneRemovalPlan.SceneSeconds(cuts, SceneRemovalPlan.Parts(scenes, work.OriginalDurationSeconds));
            foreach (var (scene, _, effectiveEnd) in scenes)
            {
                var end = effectiveEnd ?? work.OriginalDurationSeconds;
                if (SceneRemovalPlan.Trim(cuts, scene.StartSeconds, end) is not { } left)
                {
                    removedScenes.Add(scene.Id);
                    db.Scenes.Remove(scene);
                    continue;
                }
                scene.StartSeconds = SceneRemovalPlan.Shift(cuts, left.StartSeconds);
                // A scene that ran up to a removed one gets an end of its own, or it would take in the seconds left at the cut.
                var cutShort = left.EndSeconds < end || cuts.Any(c => Math.Abs(c.Requested.StartSeconds - end) < 0.01);
                if (scene.EndSeconds is not null || cutShort) scene.EndSeconds = SceneRemovalPlan.Shift(cuts, left.EndSeconds);
            }

            foreach (var highlight in await db.MovieHighlights.Where(h => h.MovieId == movieId).ToListAsync())
            {
                if (SceneRemovalPlan.Trim(cuts, highlight.StartSeconds, highlight.EndSeconds) is not { } left)
                {
                    removedHighlights.Add(highlight.Id);
                    db.MovieHighlights.Remove(highlight);
                    continue;
                }
                highlight.StartSeconds = SceneRemovalPlan.Shift(cuts, left.StartSeconds);
                highlight.EndSeconds = SceneRemovalPlan.Shift(cuts, left.EndSeconds);
            }

            foreach (var apex in await db.MovieApexes.Where(a => a.MovieId == movieId).ToListAsync())
            {
                if (SceneRemovalPlan.IsRemoved(cuts, apex.Seconds))
                {
                    removedApexes.Add(apex.Id);
                    db.MovieApexes.Remove(apex);
                    continue;
                }
                apex.Seconds = SceneRemovalPlan.Shift(cuts, apex.Seconds);
            }
            // Nothing is saved yet, so this still finds the clips as they were.
            await PlaybackDetails.KeepClipsAsync(
                db,
                movieId,
                [
                    .. removedScenes.Select(id => (PlaybackKind.Scene, id)),
                    .. removedHighlights.Select(id => (PlaybackKind.Highlight, id)),
                    .. removedApexes.Select(id => (PlaybackKind.Apex, id)),
                ]);
            db.CompletedSceneRemovals.Add(new CompletedSceneRemoval
            {
                MovieId = movieId,
                OriginalBytes = pending.OriginalLength,
                NewBytes = pending.NewLength,
                OriginalDurationSeconds = work.OriginalDurationSeconds,
                NewDurationSeconds = work.NewDurationSeconds,
                RemovedSceneSeconds = removedSceneSeconds,
                RemovedScenes = removedScenes.Count,
                RemovedHighlights = removedHighlights.Count,
                RemovedApexes = removedApexes.Count,
                RemovedAt = timeProvider.GetUtcNow().UtcDateTime,
            });
            await db.SaveChangesAsync();
            await ApexGroupMaintenance.RecomputeMovieAsync(db, movieId, work.NewDurationSeconds, defaultWindow, CancellationToken.None);
            work = work with { Removed = new RemovedClips(removedScenes, removedHighlights, removedApexes) };
            var workJson = JsonSerializer.Serialize(work);
            await db.PendingSceneRemovals.Where(p => p.Id == pending.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.ClipsMoved, true).SetProperty(p => p.WorkJson, workJson));
            await transaction.CommitAsync();
        }

        logger.LogInformation(
            "Moved the clips of movie #{MovieId} after cutting its file; removed {Scenes} scene(s), {Highlights} highlight(s) and {Apexes} apex(es)",
            movieId, removedScenes.Count, removedHighlights.Count, removedApexes.Count);
        return work;
    }

    /// <summary>Best effort: the next library rescan sees the changed file too. The new length also makes every cached preview
    /// and timeline of the old file stale, and queues new ones.</summary>
    private async Task RefreshFileAsync(int movieId)
    {
        try
        {
            var refresh = await localRefresh.RefreshMediaInfoOnlyAsync(movieId, CancellationToken.None);
            if (refresh is { Success: false })
            {
                logger.LogWarning("Media info refresh after removing scenes of movie #{MovieId} failed: {Error}", movieId, refresh.ErrorMessage);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Refreshing movie #{MovieId} after removing scenes threw", movieId);
        }
    }

    /// <summary>Gives the movie and its .nfo the runtime of the shortened video, each only when it had one.</summary>
    private async Task UpdateRuntimeAsync(int movieId, double newDurationSeconds)
    {
        var minutes = LocalLibraryMetadataMapper.RuntimeMinutes(newDurationSeconds);
        await MovieConcurrency.RetryAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync();
            if (await db.Movies.FindAsync(movieId) is not { MetaRuntimeMinutes: not null } movie) return;
            movie.MetaRuntimeMinutes = minutes;
            await db.SaveChangesAsync();
        });

        try
        {
            if (await nfoSync.SyncRuntimeToNfoAsync(movieId, minutes, CancellationToken.None)) return;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Writing the new runtime of movie #{MovieId} to its .nfo failed", movieId);
        }

        // Not written, maybe because the file is read-only: record the difference now, so the user sees it.
        try
        {
            await nfoSync.CheckMovieNfoConflictAsync(movieId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Checking the .nfo of movie #{MovieId} after removing scenes failed; the next library rescan checks it again", movieId);
        }
    }

    private async Task DeletePendingAsync(int id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.PendingSceneRemovals.Where(p => p.Id == id).ExecuteDeleteAsync(ct);
    }
}
