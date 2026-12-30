using Javbuddy.Data;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.VideoRepair;

public interface IVideoRepairService
{
    Task<IReadOnlyList<VideoRepairCandidate>> GetRepairCandidatesAsync(int movieId, CancellationToken ct = default);

    /// <summary>Rewrites the movie's video, or every version when <paramref name="movieFileId"/> is null, but only files whose
    /// frame times are broken (or can't be checked) unless <paramref name="evenIfFine"/>: the check only takes samples.</summary>
    Task<VideoRepairResult> RepairAsync(
        int movieId,
        int? movieFileId = null,
        bool evenIfFine = false,
        IProgress<FfmpegProgress>? progress = null,
        CancellationToken ct = default);

    /// <summary>Runs <see cref="RepairAsync"/> as a background job.</summary>
    Task<VideoRepairJob> StartRepairJobAsync(
        int movieId,
        int? movieFileId = null,
        bool evenIfFine = false,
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
                })
                .ToList();
            if (candidates.Count > 1)
            {
                // Offer repairing them all in one job.
                candidates.Add(new VideoRepairCandidate
                {
                    MovieId = movie.Id,
                    MovieCode = movie.Code,
                    MovieFileId = null,
                    FileName = $"All versions ({candidates.Count} files)",
                    VersionTag = "All versions",
                    FileSizeBytes = candidates.Sum(c => c.FileSizeBytes),
                    DurationSeconds = candidates.Max(c => c.DurationSeconds),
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
                }
            ];
        }

        return [];
    }

    public async Task<VideoRepairResult> RepairAsync(
        int movieId,
        int? movieFileId = null,
        bool evenIfFine = false,
        IProgress<FfmpegProgress>? progress = null,
        CancellationToken ct = default)
    {
        string movieCode;
        List<RepairTarget> targets;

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
        }

        var folder = await folderResolver.ResolveMovieFolderPathAsync(movieCode, ct);
        if (folder is null || !Directory.Exists(folder))
        {
            return VideoRepairResult.Failed($"Local media folder for {movieCode} was not found.");
        }

        if (targets.Count == 0)
        {
            // No file is known, e.g. because the last rescan found the folder empty. Every video, not just the first.
            targets = [.. MovieVersionParser.FindVideoFiles(folder).Select(path => new RepairTarget(Path.GetFileName(path), 0))];
            if (targets.Count == 0) return VideoRepairResult.Failed($"No video file found in {folder}.");
        }

        // Before the first file is rewritten: otherwise the next try would rewrite that file again.
        if (targets.Select(t => VideoFileReplacer.RefuseSymbolicLink(Path.Combine(folder, t.FileName))).FirstOrDefault(r => r is not null) is { } isLink)
        {
            return VideoRepairResult.Failed(isLink);
        }

        var leftAlone = 0;
        if (!evenIfFine)
        {
            progress?.Report(new FfmpegProgress(0, TimeSpan.Zero, Checking: true));
            List<RepairTarget> broken = [];
            foreach (var target in targets)
            {
                var path = Path.Combine(folder, target.FileName);
                // One that can't be checked goes on: the repair says what is wrong with it.
                var info = await ffmpegClient.ProbeAsync(path, ct);
                if (info is null || await FrameTimesCheck.IsBrokenAsync(ffmpegClient, path, info, ct) is not false) broken.Add(target);
            }
            if (broken.Count == 0) return VideoRepairResult.Unneeded();
            leftAlone = targets.Count - broken.Count;
            targets = broken;
            progress?.Report(new FfmpegProgress(0, TimeSpan.Zero));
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

        movieChangeNotifier.NotifyChanged();
        return VideoRepairResult.Ok(lastRepairedPath!) with { SomeRepaired = leftAlone > 0 ? (repairedCount, leftAlone) : null };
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

    public async Task<VideoRepairJob> StartRepairJobAsync(int movieId, int? movieFileId = null, bool evenIfFine = false, CancellationToken ct = default)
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
            (services, prog, token) => ForJob(services).RepairAsync(movieId, movieFileId, evenIfFine, prog, token));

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
