using System.Text;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.VideoRepair;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.SceneRemoval;

/// <summary>What the Remove scenes dialog shows. <see cref="ErrorMessage"/> says why scenes can't be removed from this movie;
/// the rest is then empty.</summary>
public sealed record SceneRemovalOverview
{
    public string? ErrorMessage { get; init; }
    public string FileName { get; init; } = "";
    public long FileSizeBytes { get; init; }
    public double DurationSeconds { get; init; }
    public IReadOnlyList<SceneRemovalPart> Parts { get; init; } = [];
    public IReadOnlyList<RemovalRange> Highlights { get; init; } = [];
    public IReadOnlyList<double> Apexes { get; init; } = [];

    /// <summary>The choices that preselect scenes, by what the ones that stay have.</summary>
    public SceneKeepChoices Keep { get; init; } = SceneKeepChoices.None;

    /// <summary>Subtitle files whose times can't be edited, so they no longer fit after a cut.</summary>
    public IReadOnlyList<string> FixedSubtitles { get; init; } = [];

    public static SceneRemovalOverview Unavailable(string reason) => new() { ErrorMessage = reason };
}

public interface ISceneRemovalService
{
    Task<SceneRemovalOverview> GetOverviewAsync(int movieId, CancellationToken ct = default);

    /// <summary>Starts the background job that cuts the parts (from <see cref="GetOverviewAsync"/>) out of the movie's video
    /// file for good. Throws InvalidOperationException when it can't start.</summary>
    Task<VideoRepairJob> StartAsync(int movieId, IReadOnlyList<SceneRemovalPart> parts, CancellationToken ct = default);

    /// <summary>The movie's running removal, if any.</summary>
    VideoRepairJob? GetRunningJob(int movieId);
}

/// <summary>Cuts whole scenes out of a movie's video file to save space: a lossless stream copy that can't be undone. Runs
/// through Video Repair's job tracker and its safe file replacement (VideoFileReplacer), with the frames around every cut
/// decoded before the original goes; then SceneRemovalFinisher moves what depends on the file's times.</summary>
public sealed class SceneRemovalService(
    IDbContextFactory<AppDbContext> dbFactory,
    ILibraryFolderResolver folderResolver,
    IFfmpegClient ffmpegClient,
    IVideoRepairJobTracker jobTracker,
    ISceneRemovalFinisher finisher,
    LibraryStagingJournal stagingJournal,
    ILogger<SceneRemovalService> logger) : ISceneRemovalService
{
    // Containers with a timestamp on every packet, which the cut goes by.
    private static readonly string[] CuttableExtensions = [".mp4", ".m4v", ".mov", ".mkv", ".webm"];

    // How far after a requested start the video is searched for a moment it can stop at.
    private const double StopSearchSeconds = 4;

    // The requested end of a removal that runs to the end of the file: past any clip, whatever length the clips were made for.
    private const double PastTheEndSeconds = 1_000_000;

    // ffmpeg can't parse the filter for about 100 kept stretches.
    private const int MaxKeptStretches = 50;

    // How much later than in the original the first frame may come when the start of the file stays.
    private const double FirstFrameToleranceSeconds = 0.05;

    // The longest a player may show no new frame at a cut. The seconds left behind at each one hide a gap of this size.
    private const double MaxFrameGapSeconds = SceneRemovalPlan.ResumeMarginSeconds;

    public VideoRepairJob? GetRunningJob(int movieId) =>
        jobTracker.Get(movieId) is { Kind: VideoFileJobKind.SceneRemoval, Task.IsCompleted: false } job ? job : null;

    public async Task<SceneRemovalOverview> GetOverviewAsync(int movieId, CancellationToken ct = default) =>
        (await LoadAsync(movieId, ct, withKeepChoices: true)).Overview;

    public async Task<VideoRepairJob> StartAsync(int movieId, IReadOnlyList<SceneRemovalPart> parts, CancellationToken ct = default)
    {
        var (overview, file, _, _) = await LoadAsync(movieId, ct);
        if (file is null || overview.ErrorMessage is not null)
        {
            throw new InvalidOperationException(overview.ErrorMessage ?? "Scenes can't be removed from this movie.");
        }
        if (CheckSelection(parts, overview) is { } error) throw new InvalidOperationException(error);

        var job = jobTracker.GetOrStart(
            movieId,
            movieFileId: null,
            file.Code,
            overview.FileName,
            (services, progress, token) => ForJob(services).RemoveAsync(movieId, parts, progress, token),
            VideoFileJobKind.SceneRemoval);
        if (job.Kind != VideoFileJobKind.SceneRemoval)
        {
            throw new InvalidOperationException($"Another job ({VideoFileJobs.Describe(job.Kind)}) is running on {job.FileName}. Wait for it to finish first.");
        }
        return job;
    }

    private static string? CheckSelection(IReadOnlyList<SceneRemovalPart> parts, SceneRemovalOverview overview)
    {
        if (parts.Count == 0) return "Select at least one part to remove.";
        if (!SceneRemovalPlan.StillThere(parts, overview.Parts)) return "The movie's scenes have changed since they were selected. Open the dialog again.";
        return parts.Count >= overview.Parts.Count ? "At least one part has to stay. To remove everything, delete the movie." : null;
    }

    private async Task<VideoRepairResult> RemoveAsync(int movieId, IReadOnlyList<SceneRemovalPart> parts, IProgress<FfmpegProgress> progress, CancellationToken ct)
    {
        using var held = await SceneRemovalLock.TakeAsync(ct);
        // One an earlier run couldn't finish goes first: its clips still have the times of the file before it.
        if (!await finisher.FinishAsync(movieId, ct))
        {
            return VideoRepairResult.Failed("An earlier scene removal of this movie couldn't be finished yet, because its video file can't be found.");
        }

        // Loaded again: the scenes may have changed while the job waited for its turn.
        var (overview, file, info, original) = await LoadAsync(movieId, ct);
        if (file is null || info is null || overview.ErrorMessage is not null)
        {
            return VideoRepairResult.Failed(overview.ErrorMessage ?? "Scenes can't be removed from this movie.");
        }
        if (CheckSelection(parts, overview) is { } changed) return VideoRepairResult.Failed(changed);

        var duration = overview.DurationSeconds;
        // Here and not in the overview: it takes seconds on a large file, which the dialog would open late by.
        progress.Report(new FfmpegProgress(0, TimeSpan.Zero, Checking: true));
        switch (await FrameTimesCheck.IsBrokenAsync(ffmpegClient, file.Path, info, ct))
        {
            case true:
                return VideoRepairResult.Failed("Nothing was removed: this video's frame times are broken, and a cut goes by them. Use Tools > Repair Video first; after a cut, the video might not be repairable anymore.");
            case null:
                return VideoRepairResult.Failed("Nothing was removed: the video's frames couldn't be read to check their times, and a cut goes by them.");
        }
        progress.Report(new FfmpegProgress(0, TimeSpan.Zero));

        var (cuts, error) = await LocateCutsAsync(file.Path, info, SceneRemovalPlan.Ranges(overview.Parts, parts, duration), duration, ct);
        if (error is not null) return VideoRepairResult.Failed(error);

        var kept = SceneRemovalPlan.Kept(cuts, duration);
        if (kept.Count > MaxKeptStretches)
        {
            return VideoRepairResult.Failed("Too many separate parts are selected to cut them out in one go. Remove some of them first, then the rest.");
        }
        var newDuration = kept.Sum(k => k.EndSeconds - k.StartSeconds);
        var chapters = SceneRemovalPlan.Chapters(info.Chapters, cuts);
        var metadata = chapters.Count == 0 ? null : SceneChapterPlan.ToFfMetadata(chapters, blankTitleForGaps: SceneChapterPlan.IsMp4Family(file.Path));

        List<PendingSubtitle> subtitles = [];
        VideoRepairResult result;
        try
        {
            result = await VideoFileReplacer.ReplaceAsync(
                file.Path,
                ffmpegClient,
                (stagingPath, original) => ffmpegClient.CutAsync(
                    // The last stretch is left open, so a file that runs a little longer than it says keeps its last frames.
                    new FfmpegCutRequest(file.Path, original, OpenEnded(kept, duration), metadata, stagingPath), progress, ct),
                verify: probe => probe.ChapterCount == chapters.Count ? null : $"The new video file has {probe.ChapterCount} chapters instead of {chapters.Count}; the original was kept.",
                logger,
                stagingJournal,
                ct,
                new IntendedChange(newDuration, async (stagingPath, length) =>
                {
                    if (length == original.Length) return "The new video file isn't smaller than the original, so the original was kept.";
                    if (await CheckCutsAsync(file.Path, stagingPath, kept, newDuration, ct) is { } damaged) return damaged;
                    subtitles = [.. SubtitleRetimer.FindBeside(file.Path).Text.Select(p => new PendingSubtitle(p, $"{p}{VideoFileReplacer.BackupInfix}{Guid.NewGuid():N}.tmp"))];
                    await SavePendingAsync(movieId, file.Path, original.Length, length, new SceneRemovalWork(cuts, duration, newDuration, subtitles), ct);
                    // Written beside the subtitles now, so only a rename is left once the video is swapped; after the names were
                    // saved, so a crash leaves none behind.
                    foreach (var subtitle in subtitles)
                    {
                        await WriteToDiskAsync(subtitle.StagingPath, SubtitleRetimer.Retime(subtitle.Path, cuts), ct);
                    }
                    return null;
                }, original));
        }
        catch (OperationCanceledException)
        {
            await DiscardAsync(movieId, subtitles);
            throw;
        }
        if (!result.Success)
        {
            await DiscardAsync(movieId, subtitles);
            return result;
        }

        try
        {
            if (await finisher.FinishAsync(movieId, CancellationToken.None)) return result;
            logger.LogWarning("The scenes were cut out of {Path}, but the file can't be seen right now, so the movie's clips weren't moved yet", file.Path);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The scenes were cut out of {Path}, but moving the movie's clips failed", file.Path);
        }
        return VideoRepairResult.Failed("The scenes were cut out of the file, but the times of the remaining ones couldn't be updated yet. Javbuddy tries again within a few minutes; don't edit this movie's scenes until then.");
    }

    // Flushed: after a power cut, the file must not turn out empty once it has replaced the subtitle.
    private static async Task WriteToDiskAsync(string path, string text, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        await stream.WriteAsync(new UTF8Encoding(false).GetBytes(text), ct);
        stream.Flush(flushToDisk: true);
    }

    private static List<(double Start, double End)> OpenEnded(IReadOnlyList<RemovalRange> kept, double duration) =>
        [.. kept.Select(k => (k.StartSeconds, k.EndSeconds >= duration ? PastTheEndSeconds : k.EndSeconds))];

    // Whichever of the two files is in place now, the finisher knows what that means.
    private async Task DiscardAsync(int movieId, List<PendingSubtitle> subtitles)
    {
        try
        {
            await finisher.FinishAsync(movieId, CancellationToken.None);
            await using var db = await dbFactory.CreateDbContextAsync();
            if (await db.PendingSceneRemovals.AnyAsync(p => p.MovieId == movieId)) return;
            foreach (var subtitle in subtitles) BestEffortFile.TryDeleteFile(subtitle.StagingPath);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cleaning up after the failed scene removal of movie #{MovieId} failed; it is tried again on the next start", movieId);
        }
    }

    /// <summary>Finds, for every requested stretch, the frames a lossless cut can stop and resume at.</summary>
    private async Task<(IReadOnlyList<SceneCut> Cuts, string? Error)> LocateCutsAsync(string path, FfprobeMediaInfo info, IReadOnlyList<RemovalRange> ranges, double duration, CancellationToken ct)
    {
        const string unreadable = "The video file's frames couldn't be read, so it was left unchanged.";
        var cuts = new List<SceneCut>();
        foreach (var range in ranges)
        {
            var stop = 0.0;
            if (range.StartSeconds > 0)
            {
                var around = await PacketsAroundAsync(path, info, range.StartSeconds, range.StartSeconds + StopSearchSeconds, ct);
                if (around is null || SceneRemovalPlan.StopAt(around, range.StartSeconds) is not { } found) return ([], unreadable);
                stop = found;
            }

            var toTheEnd = range.EndSeconds >= duration;
            var resume = duration;
            if (!toTheEnd)
            {
                var latest = range.EndSeconds - SceneRemovalPlan.ResumeMarginSeconds;
                var before = await PacketsAroundAsync(path, info, Math.Max(latest, 0), range.EndSeconds, ct);
                if (before is null) return ([], unreadable);
                resume = SceneRemovalPlan.ResumeAt(before, latest) ?? 0;
            }
            if (resume - stop < SceneRemovalPlan.MinCutSeconds)
            {
                return ([], $"The part at {SceneTimeFormat.Format(range.StartSeconds)} is too short to cut out: this file can only be cut at certain frames, and there is none inside it. Deselect it and try again.");
            }
            cuts.Add(new SceneCut(toTheEnd ? range with { EndSeconds = PastTheEndSeconds } : range, stop, resume));
        }
        return (cuts, null);
    }

    /// <summary>The packets from a keyframe shown at or before <paramref name="fromSeconds"/> up to
    /// <paramref name="toSeconds"/>. Seeking alone doesn't give that: ffmpeg seeks by the time a frame is decoded, which
    /// can put it on a keyframe that is shown just after the moment asked for, so this steps back until it isn't.</summary>
    private async Task<IReadOnlyList<VideoPacket>?> PacketsAroundAsync(string path, FfprobeMediaInfo info, double fromSeconds, double toSeconds, CancellationToken ct)
    {
        IReadOnlyList<VideoPacket>? packets = null;
        foreach (var back in (double[])[0, 1, 5, 30])
        {
            var seek = Math.Max(fromSeconds - back, 0);
            packets = await ffmpegClient.ProbeVideoPacketsAsync(path, info, seek, toSeconds, ct);
            if (packets is null || SceneRemovalPlan.ResumeAt(packets, fromSeconds) is not null || seek <= 0) break;
        }
        return packets;
    }

    /// <summary>Decodes the start of the new file and the video around every cut: the packets being there doesn't mean that
    /// frames come out of them.</summary>
    private async Task<string?> CheckCutsAsync(string originalPath, string path, IReadOnlyList<RemovalRange> kept, double newDuration, CancellationToken ct)
    {
        if (kept[0].StartSeconds <= 0 && !await StartsLikeAsync(originalPath, path, Math.Min(kept[0].EndSeconds, 3), ct))
        {
            return "The new video file doesn't start with the same frame as the original, so the original was kept.";
        }

        // The start counts as a cut when the original's was removed.
        var joins = SceneRemovalPlan.Joins(kept).Concat(kept[0].StartSeconds > 0 ? [0.0] : []);
        foreach (var join in joins)
        {
            var (from, to) = (Math.Max(join - 1.5, 0), Math.Min(join + 3, newDuration));
            var times = await ffmpegClient.DecodeFrameTimesAsync(path, from, to, ct);
            if (times is null || LongestGap(times, from, to) > MaxFrameGapSeconds)
            {
                return $"The new video file doesn't play cleanly at {SceneTimeFormat.Format(join)}, where a part was cut out, so the original was kept.";
            }
        }
        return null;
    }

    private async Task<bool> StartsLikeAsync(string originalPath, string path, double seconds, CancellationToken ct)
    {
        var original = await ffmpegClient.DecodeFrameTimesAsync(originalPath, 0, seconds, ct);
        var shortened = await ffmpegClient.DecodeFrameTimesAsync(path, 0, seconds, ct);
        if (original is null || shortened is null) return false;
        return original.Count == 0 || (shortened.Count > 0 && shortened.Min() <= original.Min() + FirstFrameToleranceSeconds);
    }

    private static double LongestGap(IReadOnlyList<double> times, double from, double to)
    {
        var (longest, previous) = (0.0, from);
        foreach (var time in times.Append(to))
        {
            longest = Math.Max(longest, time - previous);
            previous = Math.Max(previous, time);
        }
        return longest;
    }

    private async Task SavePendingAsync(int movieId, string path, long originalLength, long newLength, SceneRemovalWork work, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        db.PendingSceneRemovals.Add(new PendingSceneRemoval
        {
            MovieId = movieId,
            FilePath = path,
            OriginalLength = originalLength,
            NewLength = newLength,
            WorkJson = JsonSerializer.Serialize(work),
        });
        // The original goes right after this, so the row has to survive a power cut.
        await SqlitePragmaInterceptor.SaveDurablyAsync(db, ct);
    }

    private async Task<(SceneRemovalOverview Overview, MovieVideoFile? File, FfprobeMediaInfo? Info, FileStamp Original)> LoadAsync(int movieId, CancellationToken ct, bool withKeepChoices = false)
    {
        static (SceneRemovalOverview, MovieVideoFile?, FfprobeMediaInfo?, FileStamp) No(string reason) => (SceneRemovalOverview.Unavailable(reason), null, null, default);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies.AsNoTracking()
            .Where(m => m.Id == movieId)
            .Select(m => new { Versions = m.MovieFiles.Count })
            .FirstOrDefaultAsync(ct);
        if (movie is null) return No("Movie not found.");

        var file = await MovieVideoFiles.FindMainAsync(dbFactory, folderResolver, movieId, ct);
        // Taken before the file is read: the cuts are placed by what it holds now.
        if (file is null || FileStamp.Of(file.Path) is not { } original) return No("The movie's video file couldn't be found locally.");
        // The folder counts too: a version added since the last rescan isn't in the database yet.
        if (movie.Versions > 1 || MovieVersionParser.FindVideoFiles(Path.GetDirectoryName(file.Path)!).Count > 1)
        {
            return No("This movie has several versions. Its scenes are shared by all of them, so cutting one would put the others out of step. Delete the versions you don't need first.");
        }
        if (!CuttableExtensions.Contains(Path.GetExtension(file.Path), StringComparer.OrdinalIgnoreCase))
        {
            return No($"Scenes can only be removed from MP4, MOV, MKV and WebM files, not from {Path.GetFileName(file.Path)}.");
        }
        if (VideoFileReplacer.RefuseSymbolicLink(file.Path) is { } isLink) return No(isLink);

        var info = await ffmpegClient.ProbeAsync(file.Path, ct);
        if (info is null || info.DurationSeconds <= 0) return No("The movie's video file couldn't be read. Removing scenes needs ffmpeg and ffprobe.");
        // VideoFileReplacer would refuse it too, but only after the user has made a selection.
        if (info.CoverStreamPositions.Count > 0 && Path.GetExtension(file.Path).ToLowerInvariant() is not (".mp4" or ".m4v"))
        {
            return No("This file has embedded cover art, which can only be kept when cutting an MP4 file.");
        }
        // The cuts are placed and checked by the main video only.
        if (info.VideoStreamCount - info.CoverStreamPositions.Count > 1) return No("This file has more than one video track, which can't be cut together.");
        var duration = info.MediaSeconds ?? info.DurationSeconds;

        var scenes = SceneRanges.ResolveEffectiveRanges(await db.Scenes.AsNoTracking().Where(s => s.MovieId == movieId).ToListAsync(ct), duration);
        if (scenes.Count == 0) return No("This movie has no scenes yet. Mark them with Edit scenes first; what you leave out can be removed too.");

        return (new SceneRemovalOverview
        {
            FileName = Path.GetFileName(file.Path),
            FileSizeBytes = original.Length,
            DurationSeconds = duration,
            Parts = SceneRemovalPlan.Parts(scenes, duration),
            Highlights = await db.MovieHighlights.Where(h => h.MovieId == movieId).OrderBy(h => h.StartSeconds).Select(h => new RemovalRange(h.StartSeconds, h.EndSeconds)).ToListAsync(ct),
            Apexes = await db.MovieApexes.Where(a => a.MovieId == movieId).OrderBy(a => a.Seconds).Select(a => a.Seconds).ToListAsync(ct),
            Keep = withKeepChoices ? await SceneKeepChoices.LoadAsync(db, movieId, scenes, duration, ct) : SceneKeepChoices.None,
            FixedSubtitles = [.. SubtitleRetimer.FindBeside(file.Path).Other.Select(p => Path.GetFileName(p)!)],
        }, file, info, original);
    }

    /// <summary>This service as resolved from a background job's own DI scope, so the job never uses the scoped services of
    /// the circuit that started it.</summary>
    private static SceneRemovalService ForJob(IServiceProvider services) => (SceneRemovalService)services.GetRequiredService<ISceneRemovalService>();
}
