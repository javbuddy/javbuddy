using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Movies;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.SceneRemoval;

/// <summary>A subtitle file and the retimed copy waiting beside it.</summary>
public sealed record PendingSubtitle(string Path, string StagingPath);

/// <summary>What a <see cref="PendingSceneRemoval"/> still has to apply.</summary>
public sealed record SceneRemovalWork(IReadOnlyList<SceneCut> Cuts, double NewDurationSeconds, IReadOnlyList<PendingSubtitle> Subtitles);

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

    /// <summary><see cref="FinishAsync"/> for every pending removal; what an earlier run of the app left behind.</summary>
    Task FinishAllAsync(CancellationToken ct = default);
}

/// <summary>The one path that applies a cut to the database and the subtitle files, used right after the file was swapped and
/// again at startup, so a crash in between changes nothing about the outcome.</summary>
public sealed class SceneRemovalFinisher(
    IDbContextFactory<AppDbContext> dbFactory,
    IApexPlaybackSettingsService playbackSettings,
    ISceneMediaService sceneMedia,
    IHighlightMediaService highlightMedia,
    IApexMediaService apexMedia,
    IClipTagSyncService clipTags,
    ClipActorRefreshSignal clipActors,
    IMovieLocalRefreshService localRefresh,
    MovieChangeNotifier movieChangeNotifier,
    ILogger<SceneRemovalFinisher> logger) : ISceneRemovalFinisher
{
    public async Task FinishAllAsync(CancellationToken ct = default)
    {
        using var held = await SceneRemovalLock.TakeAsync(ct);
        List<int> movieIds;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            movieIds = await db.PendingSceneRemovals.OrderBy(p => p.Id).Select(p => p.MovieId).ToListAsync(ct);
        }
        foreach (var movieId in movieIds)
        {
            try
            {
                await FinishAsync(movieId, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Finishing the scene removal of movie #{MovieId} failed; it is tried again on the next start", movieId);
            }
        }
    }

    public async Task<bool> FinishAsync(int movieId, CancellationToken ct = default)
    {
        PendingSceneRemoval? pending;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            pending = await db.PendingSceneRemovals.AsNoTracking().FirstOrDefaultAsync(p => p.MovieId == movieId, ct);
        }
        if (pending is null) return true;

        var file = new FileInfo(pending.FilePath);
        if (!file.Exists)
        {
            // An unmounted share looks the same as a deleted file, and only one of them comes back.
            logger.LogWarning("The scene removal of {Path} can't be finished yet: the file isn't there", pending.FilePath);
            return false;
        }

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
        if (!pending.ClipsMoved) await MoveClipsAsync(pending, work);
        foreach (var subtitle in work.Subtitles.Where(s => File.Exists(s.StagingPath)))
        {
            File.Move(subtitle.StagingPath, subtitle.Path, overwrite: true);
        }
        await RefreshFileAsync(movieId);
        await DeletePendingAsync(pending.Id, CancellationToken.None);
        movieChangeNotifier.NotifyChanged();
        return true;
    }

    private async Task MoveClipsAsync(PendingSceneRemoval pending, SceneRemovalWork work)
    {
        var movieId = pending.MovieId;
        var cuts = work.Cuts;
        List<int> removedScenes = [], removedHighlights = [], removedApexes = [];
        using (await ApexGroupMaintenance.LockAsync(CancellationToken.None))
        {
            var defaultWindow = await playbackSettings.GetEffectiveAsync(CancellationToken.None);
            await using var db = await dbFactory.CreateDbContextAsync();
            await using var transaction = await db.Database.BeginTransactionAsync();
            // First, so this takes the movie's row before the clips', as ClipActorSync does.
            await ClipActorStale.MarkAsync(db, movieId, CancellationToken.None);

            var scenes = SceneRanges.ResolveEffectiveRanges(
                await db.Scenes.Where(s => s.MovieId == movieId).ToListAsync(),
                await db.Movies.Where(m => m.Id == movieId).Select(m => m.MediaDurationSeconds).FirstOrDefaultAsync());
            foreach (var (scene, _, effectiveEnd) in scenes)
            {
                var end = effectiveEnd ?? double.MaxValue;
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
            await db.SaveChangesAsync();
            await ApexGroupMaintenance.RecomputeMovieAsync(db, movieId, work.NewDurationSeconds, defaultWindow, CancellationToken.None);
            await db.PendingSceneRemovals.Where(p => p.Id == pending.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.ClipsMoved, true));
            await transaction.CommitAsync();
        }

        logger.LogInformation(
            "Moved the clips of movie #{MovieId} after cutting its file; removed {Scenes} scene(s), {Highlights} highlight(s) and {Apexes} apex(es)",
            movieId, removedScenes.Count, removedHighlights.Count, removedApexes.Count);
        clipActors.Signal();
        foreach (var id in removedScenes) await sceneMedia.DeleteForSceneAsync(id);
        foreach (var id in removedHighlights) await highlightMedia.DeleteForHighlightAsync(id);
        foreach (var id in removedApexes) await apexMedia.DeleteForApexAsync(id);
        await clipTags.RefreshAsync(movieId);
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

    private async Task DeletePendingAsync(int id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.PendingSceneRemovals.Where(p => p.Id == id).ExecuteDeleteAsync(ct);
    }
}
