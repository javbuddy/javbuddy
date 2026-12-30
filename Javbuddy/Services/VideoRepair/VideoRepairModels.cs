using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.VideoRepair;

public sealed record VideoRepairResult
{
    public bool Success { get; init; }
    public string? OutputPath { get; init; }
    public string? ErrorMessage { get; init; }

    /// <summary>A repair that found no broken frame times, so it left every file as it was.</summary>
    public bool NothingToRepair { get; init; }

    /// <summary>For a repair of all versions that rewrote only some: how many, and how many it left because their frame times
    /// aren't broken. Null when it rewrote every file it was asked to.</summary>
    public (int Repaired, int LeftAlone)? SomeRepaired { get; init; }

    public static VideoRepairResult Ok(string path) => new() { Success = true, OutputPath = path };
    public static VideoRepairResult Unneeded() => new() { Success = true, NothingToRepair = true };
    public static VideoRepairResult Failed(string message) => new() { Success = false, ErrorMessage = message };
}

/// <summary>For a rewrite that changes the video on purpose (cutting scenes out), what VideoFileReplacer should expect.</summary>
/// <param name="ExpectedSeconds">How long the new file's video and audio must be, instead of the original's length.</param>
/// <param name="BeforeSwap">Runs once the new file is verified, just before it takes the original's place, with its path and
/// size; an error message keeps the original.</param>
/// <param name="Original">The file the change was worked out for. Anything else at the path when the rewrite starts or ends is
/// left alone.</param>
public sealed record IntendedChange(double ExpectedSeconds, Func<string, long, Task<string?>> BeforeSwap, FileStamp Original);

public sealed record VideoRepairCandidate
{
    public int MovieId { get; init; }
    public string MovieCode { get; init; } = string.Empty;
    public int? MovieFileId { get; init; }
    public string FileName { get; init; } = string.Empty;
    public string VersionTag { get; init; } = "Original";
    public long FileSizeBytes { get; init; }
    public double DurationSeconds { get; init; }
    public string? ResolutionDisplay { get; init; }
    public bool IsPrimary { get; init; }
}

/// <summary>What a tracked job does to the movie's video file. Both kinds share one remux slot.</summary>
public enum VideoFileJobKind
{
    /// <summary>Lossless B-frame repair.</summary>
    Repair,

    /// <summary>Writing scenes into the file as chapters.</summary>
    Chapters,

    /// <summary>Scanning the file for scene boundaries — reads, never writes, but is a
    /// full decode, so it takes the same one-at-a-time slot.</summary>
    Detection,

    /// <summary>Cutting scenes out of the file.</summary>
    SceneRemoval,
}

public sealed class VideoRepairJob
{
    public VideoFileJobKind Kind { get; init; } = VideoFileJobKind.Repair;
    public int MovieId { get; init; }
    public int? MovieFileId { get; init; }
    public string MovieCode { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public Task<VideoRepairResult>? Task { get; set; }
    public CancellationTokenSource Cts { get; } = new();
    public FfmpegProgress? LatestProgress { get; set; }
    public required DateTime StartedAt { get; init; }
}

public static class VideoFileJobs
{
    public static string Describe(VideoFileJobKind kind) => kind switch
    {
        VideoFileJobKind.Chapters => "chapter writing",
        VideoFileJobKind.Detection => "scene detection",
        VideoFileJobKind.SceneRemoval => "scene removal",
        _ => "video repair",
    };

    /// <summary>Why the movie's files can't be deleted now: a job is writing a new video into their folder. Null when they can;
    /// scene detection only reads.</summary>
    public static string? BlocksDelete(IVideoRepairJobTracker jobs, int movieId) =>
        jobs.IsRunning(movieId) && jobs.Get(movieId) is { Kind: not VideoFileJobKind.Detection } job
            ? $"The {Describe(job.Kind)} of {job.FileName} is still running. Wait for it to finish, or cancel it, before you delete the movie."
            : null;
}
