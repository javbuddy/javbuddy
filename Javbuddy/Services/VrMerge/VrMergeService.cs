using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Services.VideoRepair;

namespace Javbuddy.Services.VrMerge;

public interface IVrMergeService
{
    /// <summary>Scans a folder for VR release parts (see VrPartDetector.DetectParts) and probes each
    /// survivor for duration/stream shape. Returns null if fewer than 2 parts are detected.</summary>
    Task<VrMergeCandidate?> DetectAsync(string folderPath, CancellationToken ct = default);

    /// <summary>Merges the given parts (already ordered/filtered by the caller) into
    /// "&lt;folder&gt;.mp4", via a "&lt;folder&gt;.merging.&lt;guid&gt;.mp4" staging name (see
    /// MovieVersionParser.MergeStagingMarker) that is removed however the run ends short of
    /// success, so a failed, cancelled or crashed run never leaves a plausible-looking file for
    /// javinizer-go or a library scan to pick up. Source parts are left untouched.</summary>
    Task<VrMergeResult> MergeAsync(VrMergeRequest request, IProgress<FfmpegProgress>? progress, CancellationToken ct = default);
}

public class VrMergeService(IFfmpegClient ffmpegClient, LibraryStagingJournal? stagingJournal = null) : IVrMergeService
{
    public async Task<VrMergeCandidate?> DetectAsync(string folderPath, CancellationToken ct = default)
    {
        if (!Directory.Exists(folderPath)) return null;

        var files = Directory.GetFiles(folderPath)
            .Select(p => new VrFileEntry(p, Path.GetFileName(p), new FileInfo(p).Length))
            .ToList();

        var detected = VrPartDetector.DetectParts(files);
        if (detected.Count < 2) return null;

        var codeBase = Path.GetFileName(folderPath.TrimEnd('/', '\\')).ToUpperInvariant();
        var parts = new List<VrMergeCandidatePart>();
        var warnings = new List<string>();
        FfprobeMediaInfo? reference = null;

        for (var i = 0; i < detected.Count; i++)
        {
            var file = detected[i];
            var chapterTitle = VrPartDetector.ChapterTitle(codeBase, i);
            var info = await ffmpegClient.ProbeAsync(file.Path, ct);

            if (info is null)
            {
                warnings.Add($"Could not read \"{file.Name}\" with ffprobe — check it's a valid video file.");
                parts.Add(new VrMergeCandidatePart
                {
                    Path = file.Path,
                    Name = file.Name,
                    SizeBytes = file.SizeBytes,
                    DurationSeconds = 0,
                    ChapterTitle = chapterTitle,
                });
                continue;
            }

            reference ??= info;
            if (info.VideoCodec != reference.VideoCodec || info.Width != reference.Width || info.Height != reference.Height)
            {
                warnings.Add($"\"{file.Name}\" has a different video codec or resolution than the first part — stream copy may produce a broken file.");
            }
            if (info.AudioCodec != reference.AudioCodec || info.AudioChannels != reference.AudioChannels)
            {
                warnings.Add($"\"{file.Name}\" has a different audio codec or channel count than the first part.");
            }

            parts.Add(new VrMergeCandidatePart
            {
                Path = file.Path,
                Name = file.Name,
                SizeBytes = file.SizeBytes,
                DurationSeconds = info.DurationSeconds,
                VideoCodec = info.VideoCodec,
                Width = info.Width,
                Height = info.Height,
                FrameRate = info.FrameRate,
                AudioCodec = info.AudioCodec,
                AudioChannels = info.AudioChannels,
                ChapterTitle = chapterTitle,
            });
        }

        return new VrMergeCandidate
        {
            FolderPath = folderPath,
            CodeBase = codeBase,
            Parts = parts,
            Warnings = warnings,
        };
    }

    public async Task<VrMergeResult> MergeAsync(VrMergeRequest request, IProgress<FfmpegProgress>? progress, CancellationToken ct = default)
    {
        if (request.OrderedParts.Count < 2)
        {
            return VrMergeResult.Failed("At least two parts are required to merge.");
        }

        foreach (var part in request.OrderedParts)
        {
            if (VrPartDetector.HasControlCharacter(part.Path))
            {
                return VrMergeResult.Failed("A part's file or folder name contains a line break or another control character; rename it before merging.");
            }

            if (!File.Exists(part.Path))
            {
                return VrMergeResult.Failed($"\"{part.Name}\" no longer exists — it may have been moved or deleted since detection.");
            }
        }

        var folderName = Path.GetFileName(request.FolderPath.TrimEnd('/', '\\'));
        var outputPath = Path.Combine(request.FolderPath, folderName + ".mp4");
        if (File.Exists(outputPath))
        {
            return VrMergeResult.Failed($"\"{Path.GetFileName(outputPath)}\" already exists in this folder — remove or rename it before merging.");
        }

        // A fresh name per run, carrying the staging marker library scans skip (FindVideoFiles), so
        // a partial file is never taken for a movie version and two runs never share one.
        var mergingPath = Path.Combine(request.FolderPath, $"{folderName}{MovieVersionParser.MergeStagingMarker}{Guid.NewGuid():N}.mp4");

        var freeSpaceError = DiskSpaceGuard.CheckFreeSpace(
            request.FolderPath,
            request.OrderedParts.Sum(p => p.SizeBytes),
            "Not enough free disk space to merge these parts (need the combined part size plus ~5%).");
        if (freeSpaceError is not null)
        {
            return VrMergeResult.Failed(freeSpaceError);
        }

        var concatParts = request.OrderedParts
            .Select((p, i) => new FfmpegConcatPart(
                p.Path,
                VrPartDetector.ChapterTitle(request.CodeBase, i),
                (long)Math.Round(p.DurationSeconds * 1_000_000)))
            .ToList();

        // Whatever ends the run short of the final rename (a failed result, cancellation, an
        // exception from ffmpeg or the probe), the staging file is removed.
        // Recorded before the staging file exists, so a merge the process didn't survive is
        // cleaned up on the next start (see LibraryStagingJournal).
        LibraryStagingRecord? journalEntry;
        try
        {
            journalEntry = stagingJournal?.Begin(new LibraryStagingEntry(outputPath, mergingPath, BackupPath: null));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return VrMergeResult.Failed($"Couldn't record the merge in Javbuddy's data folder, so nothing was written: {ex.Message}");
        }

        using var journalScope = journalEntry;
        var moved = false;
        try
        {
            var runResult = await ffmpegClient.ConcatWithChaptersAsync(new FfmpegConcatRequest(concatParts, mergingPath), progress, ct);
            if (!runResult.Success)
            {
                return VrMergeResult.Failed(runResult.ErrorMessage ?? "ffmpeg failed to merge the parts.");
            }

            if (!File.Exists(mergingPath) || new FileInfo(mergingPath).Length == 0)
            {
                return VrMergeResult.Failed("ffmpeg reported success but produced no output file.");
            }

            var verifyInfo = await ffmpegClient.ProbeAsync(mergingPath, ct);
            if (verifyInfo is null || verifyInfo.ChapterCount != request.OrderedParts.Count)
            {
                var actual = verifyInfo?.ChapterCount.ToString() ?? "unknown";
                return VrMergeResult.Failed($"Merged file failed verification (expected {request.OrderedParts.Count} chapters, found {actual}).");
            }

            File.Move(mergingPath, outputPath);
            moved = true;
            return VrMergeResult.Ok(outputPath);
        }
        finally
        {
            if (!moved)
            {
                BestEffortFile.TryDeleteFile(mergingPath);
            }
        }
    }

}
