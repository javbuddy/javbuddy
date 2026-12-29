using System.Globalization;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.VideoRepair;

/// <summary>Replaces a video file with an ffmpeg-produced copy of itself, safely: free-space check,
/// write to a staging file next to the original (named with MovieVersionParser.RepairStagingMarker so
/// library scans ignore it), probe-verify the result against a probe of the original taken
/// beforehand (CompareWithOriginal), then rotate original → a backup name of its own
/// ("&lt;file&gt;.javbuddy-&lt;guid&gt;.bak", see BackupPath), staging → original, delete the backup —
/// restoring the original if anything fails or is cancelled. A symbolic link is refused, and so is a file that something
/// else replaced or changed in the meantime. A file the app didn't create (say a
/// user's own "&lt;file&gt;.bak") is never touched. Shared by the lossless B-frame repair
/// and writing scene chapters.</summary>
public static class VideoFileReplacer
{
    /// <summary>Smallest duration difference tolerated between the original and the new file;
    /// a stream copy can shift the end by a few frames.</summary>
    public const double DurationToleranceSeconds = 1.0;

    /// <summary>Relative duration tolerance, used instead when larger than DurationToleranceSeconds.</summary>
    public const double DurationToleranceFraction = 0.005;

    /// <summary>Infix of the backup name the original is rotated to while it's replaced
    /// ("MIDE-400.mp4.javbuddy-&lt;guid&gt;.bak"); unique per replace, so it can never collide with
    /// (and delete) a file the app didn't create.</summary>
    public const string BackupInfix = ".javbuddy-";

    public const string BackupSuffix = ".bak";

    /// <summary>Why a video that is a symbolic link can't be rewritten; null when <paramref name="path"/> isn't one.</summary>
    public static string? RefuseSymbolicLink(string path) => LibraryFile.IsSymbolicLink(path)
        ? $"\"{Path.GetFileName(path)}\" is a symbolic link to a video stored elsewhere. Rewriting it would replace the link with a second full-size copy and leave the linked video as it is, so nothing was changed. Put the video itself in the movie's folder first."
        : null;

    /// <summary>A fresh backup name for <paramref name="targetPath"/>: "&lt;file&gt;.javbuddy-&lt;guid&gt;.bak".</summary>
    public static string BackupPath(string targetPath) => $"{targetPath}{BackupInfix}{Guid.NewGuid():N}{BackupSuffix}";

    /// <param name="produce">Writes the new file to the given staging path, given the original's probe. It must keep every
    /// video, audio and subtitle stream of the original (ffmpeg -map 0): ReplaceAsync rejects a
    /// file whose stream counts differ.</param>
    /// <param name="verify">Caller-specific check of the probed staging file, run after the
    /// comparison with the original; returns an error message, or null when it's good.</param>
    /// <param name="journal">Records the staging and backup names before either exists, so a run
    /// the process didn't survive is cleaned up (original restored) on the next start.</param>
    /// <param name="change">Set when the new file is meant to differ from the original in length; null for a lossless rewrite.</param>
    public static async Task<VideoRepairResult> ReplaceAsync(
        string targetPath,
        IFfmpegClient ffmpegClient,
        Func<string, FfprobeMediaInfo, Task<FfmpegRunResult>> produce,
        Func<FfprobeMediaInfo, string?> verify,
        ILogger logger,
        LibraryStagingJournal journal,
        CancellationToken ct,
        IntendedChange? change = null)
    {
        if (!File.Exists(targetPath))
        {
            return VideoRepairResult.Failed($"Target file \"{Path.GetFileName(targetPath)}\" not found at {targetPath}.");
        }

        if (RefuseSymbolicLink(targetPath) is { } isLink) return VideoRepairResult.Failed(isLink);

        // Taken before anything is read from the file. The rewrite can take many minutes, and what is at this path at the end
        // may be another file by then, such as a better copy.
        var original = change?.Original ?? FileStamp.Of(targetPath);
        var fileChanged = $"\"{Path.GetFileName(targetPath)}\" was changed, replaced or removed in the meantime, so nothing was replaced. Try again.";
        if (FileStamp.Of(targetPath) != original) return VideoRepairResult.Failed(fileChanged);

        var dir = Path.GetDirectoryName(targetPath) ?? ".";
        var freeSpaceError = DiskSpaceGuard.CheckFreeSpace(
            dir,
            new FileInfo(targetPath).Length,
            "Not enough free disk space to rewrite this file (requires file size plus ~5% headroom).");
        if (freeSpaceError is not null)
        {
            return VideoRepairResult.Failed(freeSpaceError);
        }

        // Probed before producing, so the new file is checked against what the user actually has.
        var originalProbe = await ffmpegClient.ProbeAsync(targetPath, ct);
        if (originalProbe is null)
        {
            return VideoRepairResult.Failed($"\"{Path.GetFileName(targetPath)}\" couldn't be probed, so a rewritten copy couldn't be verified against it; the file was left unchanged.");
        }

        // E.g. a Matroska recording written without a Duration element (streamed or interrupted):
        // ffprobe reads it fine but reports no length, so there is nothing to check truncation against.
        if (originalProbe.DurationSeconds <= 0)
        {
            return VideoRepairResult.Failed($"\"{Path.GetFileName(targetPath)}\" doesn't record its duration, so a rewritten copy couldn't be checked for truncation against it; the file was left unchanged.");
        }

        // Only ffmpeg's MP4 muxer writes a copied cover back as a cover: Matroska's turns the attachment into a
        // one-frame video track (which the stream counts below can't tell apart), and MOV's drops it.
        if (originalProbe.CoverStreamPositions.Count > 0 && Path.GetExtension(targetPath).ToLowerInvariant() is not (".mp4" or ".m4v"))
        {
            return VideoRepairResult.Failed($"\"{Path.GetFileName(targetPath)}\" has embedded cover art, which can only be kept in an MP4 file; the file was left unchanged.");
        }

        var nameWithoutExt = Path.GetFileNameWithoutExtension(targetPath);
        var ext = Path.GetExtension(targetPath);
        var stagingPath = Path.Combine(dir, $"{nameWithoutExt}{MovieVersionParser.RepairStagingMarker}{Guid.NewGuid():N}{ext}");
        var bakPath = BackupPath(targetPath);

        LibraryStagingRecord journalEntry;
        try
        {
            journalEntry = journal.Begin(new LibraryStagingEntry(targetPath, stagingPath, bakPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Could not record the rewrite of {TargetPath} in the file-operation journal", targetPath);
            return VideoRepairResult.Failed($"Couldn't record the rewrite in Javbuddy's data folder, so the file was left unchanged: {ex.Message}");
        }

        // Disposed after every cleanup below has run (it keeps the record if a file is left over).
        using var journalScope = journalEntry;
        try
        {
            logger.LogInformation("Writing ffmpeg output for {TargetPath} to {StagingPath}", targetPath, stagingPath);
            var produced = await produce(stagingPath, originalProbe);
            if (!produced.Success)
            {
                BestEffortFile.TryDeleteFile(stagingPath);
                return VideoRepairResult.Failed(produced.ErrorMessage ?? "FFmpeg process failed.");
            }

            if (!File.Exists(stagingPath) || new FileInfo(stagingPath).Length == 0)
            {
                BestEffortFile.TryDeleteFile(stagingPath);
                return VideoRepairResult.Failed("FFmpeg reported success but produced an empty output file.");
            }

            // On disk before anything is verified or swapped, so a power cut after the swap can't
            // leave an empty or partial file where the original was.
            FlushToDisk(stagingPath);
            var stagingLength = new FileInfo(stagingPath).Length;

            var verifyProbe = await ffmpegClient.ProbeAsync(stagingPath, ct);
            var verifyError = verifyProbe is null || verifyProbe.DurationSeconds <= 0
                ? "The new video file failed its verification probe."
                : CompareWithOriginal(originalProbe, verifyProbe, change?.ExpectedSeconds) ?? verify(verifyProbe);
            if (verifyError is not null)
            {
                BestEffortFile.TryDeleteFile(stagingPath);
                return VideoRepairResult.Failed(verifyError);
            }

            // Before a scene removal records the swap, and once more right before it.
            if (FileStamp.Of(targetPath) != original)
            {
                BestEffortFile.TryDeleteFile(stagingPath);
                return VideoRepairResult.Failed(fileChanged);
            }

            if (change is not null && await change.BeforeSwap(stagingPath, stagingLength) is { } refusal)
            {
                BestEffortFile.TryDeleteFile(stagingPath);
                return VideoRepairResult.Failed(refusal);
            }

            LibraryFile.TryCopyUnixMode(targetPath, stagingPath);
            if (FileStamp.Of(targetPath) != original)
            {
                BestEffortFile.TryDeleteFile(stagingPath);
                return VideoRepairResult.Failed(fileChanged);
            }

            // The verified length goes in the journal before the original is moved aside: it is the
            // proof recovery needs before it would ever delete a parked original.
            journalEntry.Commit(stagingLength);

            // Rotation. The backup name is new, so nothing already there is overwritten or deleted.
            File.Move(targetPath, bakPath);
            // The parked file is the one that will be deleted, so it is the one that has to be the original: another could have
            // taken its place between the check above and the move.
            if (FileStamp.Of(bakPath) != original)
            {
                BestEffortFile.TryDeleteFile(stagingPath);
                RestoreBackup(targetPath, bakPath);
                return VideoRepairResult.Failed(fileChanged);
            }

            File.Move(stagingPath, targetPath);
            BestEffortFile.TryDeleteFile(bakPath);

            logger.LogInformation("Replaced {TargetPath} with the new file", targetPath);
            return VideoRepairResult.Ok(targetPath);
        }
        catch (OperationCanceledException)
        {
            BestEffortFile.TryDeleteFile(stagingPath);
            RestoreBackup(targetPath, bakPath);
            throw;
        }
        catch (Exception ex)
        {
            BestEffortFile.TryDeleteFile(stagingPath);
            RestoreBackup(targetPath, bakPath);
            logger.LogError(ex, "Unexpected error while replacing {TargetPath}", targetPath);
            return VideoRepairResult.Failed($"Replacing the video file failed: {ex.Message}");
        }
    }

    /// <summary>Checks a rewritten (stream-copied) file against the original's probe: duration
    /// within DurationToleranceSeconds or DurationToleranceFraction of it, whichever is larger,
    /// the same number of video, audio, subtitle and cover art streams, and no lost VR or Dolby Vision data. Returns an error message, or null
    /// when it matches. <paramref name="expectedSeconds"/>, for a file that is meant to be shorter, is checked against its
    /// video and audio only: a subtitle still on screen at the end can make the file as a whole longer.</summary>
    public static string? CompareWithOriginal(FfprobeMediaInfo original, FfprobeMediaInfo replacement, double? expectedSeconds = null)
    {
        var tolerance = Math.Max(DurationToleranceSeconds, (expectedSeconds ?? original.DurationSeconds) * DurationToleranceFraction);
        if (expectedSeconds is { } expected)
        {
            var actual = replacement.MediaSeconds ?? replacement.DurationSeconds;
            if (Math.Abs(actual - expected) > tolerance)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"The new video file is {actual:0.0} s long instead of {expected:0.0} s; the original was kept.");
            }
        }
        else if (Math.Abs(replacement.DurationSeconds - original.DurationSeconds) > tolerance)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"The new video file is {replacement.DurationSeconds:0.0} s long but the original is {original.DurationSeconds:0.0} s; the original was kept.");
        }

        var mismatch = new List<string>();
        AddMismatch(mismatch, "video", original.VideoStreamCount, replacement.VideoStreamCount);
        AddMismatch(mismatch, "audio", original.AudioStreamCount, replacement.AudioStreamCount);
        AddMismatch(mismatch, "subtitle", original.SubtitleStreamCount, replacement.SubtitleStreamCount);
        // A cover that became an ordinary video track leaves the video count as it was (e.g. an MP4's chapter thumbnails).
        AddMismatch(mismatch, "cover art", original.CoverStreamPositions.Count, replacement.CoverStreamPositions.Count);
        if (mismatch.Count > 0) return $"The new video file has {string.Join(", ", mismatch)}; the original was kept.";

        return LostSideData(original.VideoSideData, replacement.VideoSideData) is { } lost
            ? $"The new video file has lost information that players need to show it right ({lost}); the original was kept."
            : null;
    }

    /// <summary>The original's <see cref="FfprobeMediaInfo.VideoSideData"/> that the replacement doesn't have, for a message;
    /// null when it has all of it.</summary>
    public static string? LostSideData(IReadOnlyList<VideoSideData> original, IReadOnlyList<VideoSideData> replacement)
    {
        var lost = original.Except(replacement).Select(d => d.Description).Distinct().ToList();
        return lost.Count == 0 ? null : string.Join(", ", lost);
    }

    private static void AddMismatch(List<string> mismatch, string kind, int original, int replacement)
    {
        if (original != replacement)
        {
            mismatch.Add($"{replacement} {kind} stream{(replacement == 1 ? "" : "s")} instead of {original}");
        }
    }

    private static void FlushToDisk(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        stream.Flush(flushToDisk: true);
    }

    private static void RestoreBackup(string targetPath, string bakPath)
    {
        if (!File.Exists(targetPath) && File.Exists(bakPath))
        {
            File.Move(bakPath, targetPath);
        }
    }
}
