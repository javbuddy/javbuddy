using Javbuddy.Data;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.VideoRepair;

public interface IVideoRepairService
{
    Task<IReadOnlyList<VideoRepairCandidate>> GetRepairCandidatesAsync(int movieId, CancellationToken ct = default);

    Task<VideoRepairResult> RepairAsync(
        int movieId,
        int? movieFileId = null,
        IProgress<FfmpegProgress>? progress = null,
        CancellationToken ct = default);

    Task<VideoRepairJob> StartRepairJobAsync(
        int movieId,
        int? movieFileId = null,
        CancellationToken ct = default);

    Task<int> StartBatchRepairAsync(
        IReadOnlyList<int> movieIds,
        CancellationToken ct = default);
}

public sealed class VideoRepairService(
    IDbContextFactory<AppDbContext> dbFactory,
    ILibraryFolderResolver folderResolver,
    IMovieLocalRefreshService localRefresh,
    IFfmpegClient ffmpegClient,
    IVideoRepairJobTracker jobTracker,
    MovieChangeNotifier movieChangeNotifier,
    ILogger<VideoRepairService> logger,
    LibraryStagingJournal stagingJournal) : IVideoRepairService
{
    public async Task<IReadOnlyList<VideoRepairCandidate>> GetRepairCandidatesAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies
            .AsNoTracking()
            .Include(m => m.MovieFiles)
            .FirstOrDefaultAsync(m => m.Id == movieId, ct);

        if (movie is null || string.IsNullOrWhiteSpace(movie.Code))
        {
            return [];
        }

        if (movie.MovieFiles.Count > 0)
        {
            var candidates = movie.MovieFiles
                .MainFirst()
                .Select(f => new VideoRepairCandidate
                {
                    MovieId = movie.Id,
                    MovieCode = movie.Code,
                    MovieFileId = f.Id,
                    FileName = f.FileName,
                    VersionTag = f.VersionTag,
                    FileSizeBytes = f.FileSizeBytes,
                    DurationSeconds = f.DurationSeconds ?? movie.MediaDurationSeconds ?? 0,
                    ResolutionDisplay = f.ResolutionDisplay ?? (movie.MediaWidth is > 0 && movie.MediaHeight is > 0 ? $"{movie.MediaWidth}x{movie.MediaHeight}" : null),
                    IsPrimary = f.IsPrimary,
                    HasBrokenBFrames = movie.HasBrokenBFrames,
                })
                .ToList();
            if (candidates.Count > 1)
            {
                // HasBrokenBFrames is a movie-level flag, so it can only be cleared once every
                // version has been repaired: offer repairing them all in one job.
                candidates.Add(new VideoRepairCandidate
                {
                    MovieId = movie.Id,
                    MovieCode = movie.Code,
                    MovieFileId = null,
                    FileName = $"All versions ({candidates.Count} files)",
                    VersionTag = "All versions",
                    FileSizeBytes = candidates.Sum(c => c.FileSizeBytes),
                    DurationSeconds = candidates.Max(c => c.DurationSeconds),
                    HasBrokenBFrames = movie.HasBrokenBFrames,
                });
            }

            return candidates;
        }

        if (!string.IsNullOrWhiteSpace(movie.MediaVideoFileName))
        {
            return
            [
                new VideoRepairCandidate
                {
                    MovieId = movie.Id,
                    MovieCode = movie.Code,
                    MovieFileId = null,
                    FileName = movie.MediaVideoFileName,
                    VersionTag = "Original",
                    FileSizeBytes = movie.LocalFileSizeBytes ?? 0,
                    DurationSeconds = movie.MediaDurationSeconds ?? 0,
                    ResolutionDisplay = movie.MediaWidth is > 0 && movie.MediaHeight is > 0 ? $"{movie.MediaWidth}x{movie.MediaHeight}" : null,
                    IsPrimary = true,
                    HasBrokenBFrames = movie.HasBrokenBFrames,
                }
            ];
        }

        return [];
    }

    public async Task<VideoRepairResult> RepairAsync(
        int movieId,
        int? movieFileId = null,
        IProgress<FfmpegProgress>? progress = null,
        CancellationToken ct = default)
    {
        string movieCode;
        List<RepairTarget> targets;
        bool clearsBrokenFlag;

        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var movie = await db.Movies
                .AsNoTracking()
                .Include(m => m.MovieFiles)
                .FirstOrDefaultAsync(m => m.Id == movieId, ct);

            if (movie is null || string.IsNullOrWhiteSpace(movie.Code))
            {
                return VideoRepairResult.Failed("Movie not found in database.");
            }

            movieCode = movie.Code;

            if (movieFileId is { } fid)
            {
                var targetFile = movie.MovieFiles.FirstOrDefault(f => f.Id == fid);
                if (targetFile is null)
                {
                    return VideoRepairResult.Failed("The selected video file no longer exists for this movie. Reopen the repair dialog and try again.");
                }

                targets = [new RepairTarget(targetFile.FileName, targetFile.DurationSeconds ?? movie.MediaDurationSeconds ?? 0)];
            }
            else if (movie.MovieFiles.Count > 0)
            {
                targets = movie.MovieFiles
                    .MainFirst()
                    .Select(f => new RepairTarget(f.FileName, f.DurationSeconds ?? movie.MediaDurationSeconds ?? 0))
                    .ToList();
            }
            else
            {
                targets = string.IsNullOrWhiteSpace(movie.MediaVideoFileName)
                    ? []
                    : [new RepairTarget(movie.MediaVideoFileName, movie.MediaDurationSeconds ?? 0)];
            }

            // HasBrokenBFrames is per movie, not per file: repairing one version of a multi-version
            // movie must not hide the versions that were left untouched.
            clearsBrokenFlag = movieFileId is null || movie.MovieFiles.Count <= 1;
        }

        var folder = await folderResolver.ResolveMovieFolderPathAsync(movieCode, ct);
        if (folder is null || !Directory.Exists(folder))
        {
            return VideoRepairResult.Failed($"Local media folder for {movieCode} was not found.");
        }

        if (targets.Count == 0)
        {
            // No file is known, e.g. because the last rescan found the folder empty. Every video, not just the first: the whole
            // movie loses its broken flag afterwards.
            targets = [.. MovieVersionParser.FindVideoFiles(folder).Select(path => new RepairTarget(Path.GetFileName(path), 0))];
            if (targets.Count == 0) return VideoRepairResult.Failed($"No video file found in {folder}.");
        }

        // Before the first file is rewritten: the movie would stay flagged, and the next try would rewrite that file again.
        if (targets.Select(t => VideoFileReplacer.RefuseSymbolicLink(Path.Combine(folder, t.FileName))).FirstOrDefault(r => r is not null) is { } isLink)
        {
            return VideoRepairResult.Failed(isLink);
        }

        var repairedCount = 0;
        string? lastRepairedPath = null;
        try
        {
            for (var i = 0; i < targets.Count; i++)
            {
                var target = targets[i];
                var fileProgress = progress is not null && targets.Count > 1
                    ? new SegmentProgress(progress, i, targets.Count)
                    : progress;
                // The file before this one ended as "finishing", which would stay until ffmpeg reports the first progress.
                if (i > 0) fileProgress?.Report(new FfmpegProgress(0, TimeSpan.Zero));
                var result = await RepairFileAsync(folder, target.FileName, target.DurationSeconds, fileProgress, ct);
                if (!result.Success)
                {
                    return result;
                }

                repairedCount++;
                lastRepairedPath = result.OutputPath;
            }
        }
        finally
        {
            // Files already swapped in place stay repaired even if a later one fails or is
            // cancelled, so the stored size/media info must catch up either way.
            if (repairedCount > 0)
            {
                await RefreshMediaInfoAfterRepairAsync(movieId);
            }
        }

        if (clearsBrokenFlag)
        {
            await MovieConcurrency.RetryAsync(async () =>
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                var movie = await db.Movies.FindAsync([movieId], ct);
                if (movie is not null && movie.HasBrokenBFrames)
                {
                    movie.HasBrokenBFrames = false;
                    await db.SaveChangesAsync(ct);
                }
            });
        }

        movieChangeNotifier.NotifyChanged();
        return VideoRepairResult.Ok(lastRepairedPath!);
    }

    private async Task<VideoRepairResult> RepairFileAsync(
        string folder,
        string targetFileName,
        double durationSeconds,
        IProgress<FfmpegProgress>? progress,
        CancellationToken ct)
    {
        var targetPath = Path.Combine(folder, targetFileName);
        if (durationSeconds <= 0 && File.Exists(targetPath))
        {
            var probe = await ffmpegClient.ProbeAsync(targetPath, ct);
            if (probe is not null && probe.DurationSeconds > 0)
            {
                durationSeconds = probe.DurationSeconds;
            }
        }

        var totalDuration = TimeSpan.FromSeconds(durationSeconds);
        return await VideoFileReplacer.ReplaceAsync(
            targetPath,
            ffmpegClient,
            (stagingPath, originalProbe) => ffmpegClient.RemuxDts2PtsAsync(targetPath, originalProbe, stagingPath, totalDuration, progress, ct),
            verify: _ => null,
            logger,
            stagingJournal,
            ct);
    }

    /// <summary>Refreshes stored size/media info once files were swapped on disk. A failure here
    /// must not turn an already-completed repair into a reported failure (the original is gone, so
    /// a retry would just remux the repaired file again) — it is logged and the next rescan
    /// picks up the new size.</summary>
    private async Task RefreshMediaInfoAfterRepairAsync(int movieId)
    {
        try
        {
            var refresh = await localRefresh.RefreshMediaInfoOnlyAsync(movieId, CancellationToken.None);
            if (refresh is { Success: false })
            {
                logger.LogWarning("Media info refresh after repair of movie #{MovieId} failed: {Error}", movieId, refresh.ErrorMessage);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Media info refresh after repair of movie #{MovieId} threw", movieId);
        }
    }

    public async Task<VideoRepairJob> StartRepairJobAsync(int movieId, int? movieFileId = null, CancellationToken ct = default)
    {
        string movieCode;
        string fileName;

        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var movie = await db.Movies
                .AsNoTracking()
                .Include(m => m.MovieFiles)
                .FirstOrDefaultAsync(m => m.Id == movieId, ct);

            if (movie is null || string.IsNullOrWhiteSpace(movie.Code))
            {
                throw new InvalidOperationException($"Movie #{movieId} not found.");
            }

            movieCode = movie.Code;

            if (movieFileId is { } fid)
            {
                var file = movie.MovieFiles.FirstOrDefault(f => f.Id == fid)
                    ?? throw new InvalidOperationException("The selected video file no longer exists for this movie.");
                fileName = file.FileName;
            }
            else if (movie.MovieFiles.Count > 1)
            {
                fileName = $"{movie.MovieFiles.Count} files";
            }
            else if (movie.MovieFiles.Count == 1)
            {
                fileName = movie.MovieFiles.First().FileName;
            }
            else
            {
                fileName = string.IsNullOrWhiteSpace(movie.MediaVideoFileName) ? "every video in the folder" : movie.MediaVideoFileName;
            }
        }

        var job = jobTracker.GetOrStart(
            movieId,
            movieFileId,
            movieCode,
            fileName,
            (services, prog, token) => ForJob(services).RepairAsync(movieId, movieFileId, prog, token));

        if (job.Kind != VideoFileJobKind.Repair)
        {
            throw new InvalidOperationException($"Another job ({VideoFileJobs.Describe(job.Kind)}) is running on {job.FileName}. Wait for it to finish first.");
        }

        // Repairs are tracked per movie; a job already running for a different file must not be
        // mistaken for the one that was just requested.
        if (job.MovieFileId != movieFileId)
        {
            throw new InvalidOperationException($"A repair of {job.FileName} is already running for {movieCode}. Wait for it to finish first.");
        }

        return job;
    }

    public async Task<int> StartBatchRepairAsync(IReadOnlyList<int> movieIds, CancellationToken ct = default)
    {
        var startedCount = 0;
        foreach (var id in movieIds.Distinct())
        {
            if (jobTracker.IsRunning(id)) continue;
            try
            {
                await StartRepairJobAsync(id, null, ct);
                startedCount++;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Failed to start repair job for movie #{MovieId}", id);
            }
        }
        return startedCount;
    }

    private sealed record RepairTarget(string FileName, double DurationSeconds);

    /// <summary>Maps one file's 0–100% progress onto its slice of a multi-file repair job.</summary>
    private sealed class SegmentProgress(IProgress<FfmpegProgress> inner, int index, int count) : IProgress<FfmpegProgress>
    {
        public void Report(FfmpegProgress value) =>
            inner.Report(value with { PercentComplete = (index * 100.0 + value.PercentComplete) / count });
    }

    /// <summary>This service as resolved from a background job's own DI scope, so the job never
    /// uses the scoped services of the circuit that started it.</summary>
    private static VideoRepairService ForJob(IServiceProvider services) => (VideoRepairService)services.GetRequiredService<IVideoRepairService>();
}
