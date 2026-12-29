using System.Globalization;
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

    /// <summary>Probes these files, in the given order, as the parts of one video.</summary>
    Task<VrMergeCandidate> ProbeAsync(string folderPath, string codeBase, IReadOnlyList<VrFileEntry> files, CancellationToken ct = default);

    /// <summary>Merges the given parts (already ordered/filtered by the caller) into
    /// "&lt;folder&gt;.mp4" or <see cref="VrMergeRequest.OutputFileName"/>, via a "&lt;folder&gt;.merging.&lt;guid&gt;.mp4" staging name (see
    /// MovieVersionParser.MergeStagingMarker) that is removed however the run ends short of
    /// success, so a failed, cancelled or crashed run never leaves a plausible-looking file for
    /// javinizer-go or a library scan to pick up. The merged file is only kept when every part is in it to its end
    /// (ffmpeg reports success for a truncated part). Source parts are left untouched.</summary>
    Task<VrMergeResult> MergeAsync(VrMergeRequest request, IProgress<FfmpegProgress>? progress, CancellationToken ct = default);
}

public sealed class VrMergeService(IFfmpegClient ffmpegClient, LibraryStagingJournal stagingJournal) : IVrMergeService
{
    /// <summary>How much of a part's end may be missing from the merged file. Healthy merges of up to 26 parts, with
    /// video and audio of different lengths, measured under 0.1 s, however many parts there are. Not
    /// VideoFileReplacer's 0.5 % for long files: that would let half a minute of a two-hour merge go missing.</summary>
    private const double ToleranceSeconds = VideoFileReplacer.DurationToleranceSeconds;

    /// <summary>The next part's first packets can start slightly before the boundary (rounding, B-frames, audio priming), so
    /// packets this close to a part's end don't show that the part itself is complete.</summary>
    private const double BoundarySeconds = 0.25;

    public async Task<VrMergeCandidate?> DetectAsync(string folderPath, CancellationToken ct = default)
    {
        if (!Directory.Exists(folderPath)) return null;

        var files = Directory.GetFiles(folderPath)
            .Select(p => new VrFileEntry(p, Path.GetFileName(p), new FileInfo(p).Length))
            .ToList();

        var detected = VrPartDetector.DetectParts(files);
        if (detected.Count < 2) return null;

        return await ProbeAsync(folderPath, Path.GetFileName(folderPath.TrimEnd('/', '\\')).ToUpperInvariant(), detected, ct);
    }

    public async Task<VrMergeCandidate> ProbeAsync(string folderPath, string codeBase, IReadOnlyList<VrFileEntry> files, CancellationToken ct = default)
    {
        var parts = new List<VrMergeCandidatePart>();
        var warnings = new List<string>();
        FfprobeMediaInfo? reference = null;

        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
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
                MediaSeconds = info.MediaSeconds,
                VideoCodec = info.VideoCodec,
                Width = info.Width,
                Height = info.Height,
                FrameRate = info.FrameRate,
                AudioCodec = info.AudioCodec,
                AudioChannels = info.AudioChannels,
                MediaStreams = info.MediaStreams,
                VideoSideData = info.VideoSideData,
                ChapterTitle = chapterTitle,
            });
        }

        // Parts ffprobe couldn't read have a warning of their own.
        if (CheckTracks([.. parts.Where(p => p.MediaStreams.Count > 0)]) is { } problem) warnings.Add(problem);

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

            // Without its length neither the chapters nor the check of the merged file would be right.
            if (part.DurationSeconds <= 0)
            {
                return VrMergeResult.Failed($"The length of \"{part.Name}\" is unknown, so a merged file couldn't be checked for missing video. The part may be incomplete or damaged; nothing was merged.");
            }
        }

        if (CheckTracks(request.OrderedParts) is { } trackProblem)
        {
            return VrMergeResult.Failed(trackProblem);
        }

        var folderName = Path.GetFileName(request.FolderPath.TrimEnd('/', '\\'));
        var outputPath = Path.Combine(request.FolderPath, request.OutputFileName ?? folderName + ".mp4");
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
        LibraryStagingRecord journalEntry;
        try
        {
            journalEntry = stagingJournal.Begin(new LibraryStagingEntry(outputPath, mergingPath, BackupPath: null));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return VrMergeResult.Failed($"Couldn't record the merge in Javbuddy's data folder, so nothing was written: {ex.Message}");
        }

        using var journalScope = journalEntry;
        var moved = false;
        try
        {
            var runResult = await ffmpegClient.ConcatWithChaptersAsync(new FfmpegConcatRequest(concatParts, [.. request.OrderedParts[0].MediaStreams.Select(s => s.Index)], mergingPath), progress, ct);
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

            if (FindMissingTracks(verifyInfo, request.OrderedParts[0]) is { } lost)
            {
                return VrMergeResult.Failed($"Merged file failed verification: {lost} The merged file was removed and the parts were left unchanged.");
            }

            if (await FindMissingVideoAsync(mergingPath, verifyInfo.DurationSeconds, request.OrderedParts, ct) is { } missing)
            {
                return VrMergeResult.Failed($"Merged file failed verification: {missing} The merged file was removed and the parts were left unchanged.");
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

    /// <summary>Subtitle formats that ffmpeg can't copy into an MP4 file, which a merge always writes.</summary>
    private static readonly string[] SubtitlesMp4CantHold = ["subrip", "srt", "ass", "ssa", "webvtt", "text", "hdmv_pgs_subtitle", "dvb_subtitle", "xsub"];

    /// <summary>Why these parts can't be merged without losing or mixing up tracks, or null. ffmpeg's concat demuxer takes the
    /// streams of every part by the positions they have in the first one: a track only a later part has is dropped, and where
    /// the positions differ, one part's sound would go on in another's subtitles.</summary>
    public static string? CheckTracks(IReadOnlyList<VrMergeCandidatePart> parts)
    {
        if (parts.Count == 0) return null;

        var first = parts[0];
        if (first.MediaStreams.All(s => s.Kind != "video")) return $"\"{first.Name}\" has no video track, so the parts can't be merged.";

        var layout = first.MediaStreams.Select(s => (s.Index, s.Kind)).ToList();
        if (parts.FirstOrDefault(p => !p.MediaStreams.Select(s => (s.Index, s.Kind)).SequenceEqual(layout)) is { } other)
        {
            var (ofFirst, ofOther) = (DescribeTracks(first), DescribeTracks(other));
            return ofFirst == ofOther
                ? $"The tracks of \"{other.Name}\" are in another order than those of \"{first.Name}\", so merging would mix them up. Sort the parts without merging them."
                : $"The parts don't have the same tracks: \"{first.Name}\" has {ofFirst}, but \"{other.Name}\" has {ofOther}. Merging would lose some of them. Sort the parts without merging them.";
        }

        return parts.SelectMany(p => p.MediaStreams).FirstOrDefault(s => s.Kind == "subtitle" && SubtitlesMp4CantHold.Contains(s.Codec)) is { } subtitle
            ? $"The parts have embedded subtitles ({subtitle.Codec}) that the merged MP4 file can't hold, so merging would lose them. Sort the parts without merging them."
            : null;
    }

    private static string DescribeTracks(VrMergeCandidatePart part)
    {
        int Count(string kind) => part.MediaStreams.Count(s => s.Kind == kind);
        return $"{Count("video")} video, {Count("audio")} audio and {Count("subtitle")} subtitle track(s)";
    }

    /// <summary>What of the first part's tracks and VR or Dolby Vision data the merged file lacks, or null.</summary>
    private static string? FindMissingTracks(FfprobeMediaInfo merged, VrMergeCandidatePart first)
    {
        foreach (var kind in (string[])["video", "audio", "subtitle"])
        {
            var (expected, actual) = (first.MediaStreams.Count(s => s.Kind == kind), merged.MediaStreams.Count(s => s.Kind == kind));
            if (expected != actual) return $"it has {actual} {kind} track(s) but the parts have {expected}.";
        }

        return VideoFileReplacer.LostSideData(first.VideoSideData, merged.VideoSideData) is { } lost
            ? $"it has lost information that players need to show it right ({lost})."
            : null;
    }

    /// <summary>Checks that the merged file holds every part to its end; returns what is wrong, or null. The total length
    /// alone isn't enough: ffmpeg starts each part where the previous one claims to end, so a truncated part followed by
    /// another leaves a gap but not a shorter file. A merged file that is longer than its parts is fine: parts cut
    /// without re-encoding bring a few hidden seconds along.</summary>
    private async Task<string?> FindMissingVideoAsync(string mergedPath, double mergedSeconds, IReadOnlyList<VrMergeCandidatePart> parts, CancellationToken ct)
    {
        // ffmpeg places the parts by their full duration, but a part's video and audio may rightly end before that.
        var starts = new List<double>();
        var ends = new List<double>();
        var start = 0d;
        foreach (var part in parts)
        {
            starts.Add(start);
            ends.Add(start + (part.MediaSeconds ?? part.DurationSeconds));
            start += part.DurationSeconds;
        }

        if (mergedSeconds < ends[^1] - ToleranceSeconds)
        {
            var stoppedIn = parts[ends.FindIndex(end => mergedSeconds < end - ToleranceSeconds)];
            return string.Create(
                CultureInfo.InvariantCulture,
                $"it is {mergedSeconds:0.0} s long but the parts add up to {ends[^1]:0.0} s. It stops in \"{stoppedIn.Name}\", which is probably incomplete or damaged.");
        }

        var times = await ffmpegClient.ProbePacketTimesAsync(mergedPath, ends, ToleranceSeconds, ct);
        if (times is null)
        {
            return "ffprobe couldn't read it to check that every part is complete.";
        }

        for (var i = 0; i < parts.Count; i++)
        {
            var end = ends[i];
            var last = times.Where(t => t < end - BoundarySeconds).DefaultIfEmpty(0).Max();
            if (end - last > ToleranceSeconds)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"the last {end - Math.Max(last, starts[i]):0.0} s of \"{parts[i].Name}\" are missing. That part is probably incomplete or damaged.");
            }
        }

        return null;
    }
}
