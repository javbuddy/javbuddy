using Javbuddy.Services.Movies;

namespace Javbuddy.Services.Ffmpeg;

/// <summary>Technical shape of one probed video file, enough to flag a stream mismatch between VR
/// parts before a stream-copy concat (which silently produces a broken timeline if codecs/timebases
/// differ across parts — see VrMergeService).</summary>
public sealed record FfprobeMediaInfo
{
    public double DurationSeconds { get; init; }

    /// <summary>Where the last video or audio stream ends, counted from the start of the file's content. Shorter than
    /// DurationSeconds when an MKV has a subtitle that outlasts the video or timestamps that don't start at 0. Null when
    /// the file doesn't say it for every video and audio stream.</summary>
    public double? MediaSeconds { get; init; }

    /// <summary>The timestamp the file's content starts at; 0 for nearly every file. ffmpeg subtracts it from what it reads.</summary>
    public double StartSeconds { get; init; }
    public string? VideoCodec { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public double? FrameRate { get; init; }
    public string? AudioCodec { get; init; }
    public int? AudioChannels { get; init; }

    /// <summary>Stream counts by ffprobe codec_type (video includes embedded cover art) — used by
    /// VideoFileReplacer to check a rewritten file kept every stream of the original.</summary>
    public int VideoStreamCount { get; init; }
    public int AudioStreamCount { get; init; }
    public int SubtitleStreamCount { get; init; }

    /// <summary>Which of the VideoStreamCount video streams are embedded cover art (attached pictures), as 0-based
    /// positions among the video streams (ffmpeg's v:N). A cover can come before the real video.</summary>
    public IReadOnlyList<int> CoverStreamPositions { get; init; } = [];

    /// <summary>What the container says about how to show each video track (cover art left out), which a player can't tell
    /// from the picture: the VR layout ("Stereo 3D", "Spherical Mapping"), Dolby Vision, rotation, HDR levels. A rewrite must
    /// keep it all.</summary>
    public IReadOnlyList<VideoSideData> VideoSideData { get; init; } = [];

    /// <summary>The video (cover art left out), audio and subtitle streams in file order.</summary>
    public IReadOnlyList<MediaStream> MediaStreams { get; init; } = [];

    /// <summary>Number of chapters ffprobe reports (via -show_chapters) — used by VrMergeService to
    /// verify a just-merged file really got one chapter per source part before trusting it.</summary>
    public int ChapterCount { get; init; }

    /// <summary>The file's embedded chapters in file order — imported as scenes by
    /// SceneChapterImportService.</summary>
    public IReadOnlyList<FfprobeChapterInfo> Chapters { get; init; } = [];
}

/// <summary>One entry of a video track's side data, e.g. "Stereo 3D (side by side)". Track counts the real video tracks from 0.</summary>
public sealed record VideoSideData(int Track, string Description);

/// <summary>A stream worth keeping in a merge. Index is its position among all the file's streams (ffmpeg's 0:N), Kind
/// ffprobe's codec_type: "video", "audio" or "subtitle".</summary>
public sealed record MediaStream(int Index, string Kind, string? Codec);

/// <summary>One embedded chapter as ffprobe reports it; Title is null when the chapter has none.</summary>
public sealed record FfprobeChapterInfo(double StartSeconds, double EndSeconds, string? Title);

/// <summary>One video packet, in file (decoding) order. PtsSeconds is when it is shown, counted from the start of the
/// file's content.</summary>
public readonly record struct VideoPacket(double PtsSeconds, bool IsKeyframe);

/// <summary>A lossless cut: the stretches of the input to keep, in order and in seconds from the start of its content.
/// ChapterMetadata is FFMETADATA1 text with the new file's chapters; null leaves it without any.</summary>
public sealed record FfmpegCutRequest(string InputPath, FfprobeMediaInfo InputInfo, IReadOnlyList<(double Start, double End)> Keep, string? ChapterMetadata, string OutputPath);

/// <param name="Finishing">Everything is copied, but the new file still has to be completed and checked. That can take minutes
/// on a large file, without a percentage to show for it.</param>
/// <param name="Checking">The job is still looking at the video, before it writes anything.</param>
public sealed record FfmpegProgress(double PercentComplete, TimeSpan Elapsed, bool Finishing = false, bool Checking = false);

public sealed record FfmpegRunResult
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }

    public static FfmpegRunResult Ok() => new() { Success = true };
    public static FfmpegRunResult Failed(string message) => new() { Success = false, ErrorMessage = message };
}

/// <summary>One source part for ConcatWithChaptersAsync: its absolute path, the chapter title it
/// will receive, and its ffprobe'd duration (already converted to microseconds — see
/// VrPartDetector.BuildFfMetadata for why microseconds and how it's rounded).</summary>
public sealed record FfmpegConcatPart(string AbsolutePath, string ChapterTitle, long DurationMicroseconds);

/// <param name="StreamIndexes">The streams of the first part to keep; ffmpeg takes the streams at the same positions from the
/// other parts.</param>
public sealed record FfmpegConcatRequest(IReadOnlyList<FfmpegConcatPart> Parts, IReadOnlyList<int> StreamIndexes, string OutputPath);

/// <summary>A stretch of (near-)black frames found by ffmpeg's blackdetect filter.</summary>
public sealed record FfmpegBlackStretch(double StartSeconds, double EndSeconds);

/// <summary>A hard cut found by ffmpeg's scdet filter, with its scene-change score (0–100).</summary>
public sealed record FfmpegSceneCut(double Seconds, double Score);

/// <summary>Raw signal detection output for one file.</summary>
public sealed record FfmpegSceneSignals(IReadOnlyList<FfmpegBlackStretch> BlackStretches, IReadOnlyList<FfmpegSceneCut> Cuts);

/// <summary>Follows a running scene-signal scan: each report as ffmpeg writes it to
/// stderr, in file order, awaited before the next line is read.</summary>
public interface IFfmpegSceneSignalSink
{
    Task OnBlackStretchAsync(FfmpegBlackStretch black, CancellationToken ct);

    Task OnCutAsync(FfmpegSceneCut cut, CancellationToken ct);

    /// <summary>The decode has got this far into the file (ffmpeg's time= stats); every signal
    /// before it has been reported.</summary>
    Task OnDecodedAsync(double seconds, CancellationToken ct);
}

/// <summary>How to render a video's trickplay tile sheets: one thumbnail of
/// ThumbnailWidth x ThumbnailHeight every IntervalSeconds, TileWidth x TileHeight per sheet.
/// Crop cuts a VR or 3D frame to one eye first; KeyframeOnly decodes only
/// keyframes (much faster, but a thumbnail may come from up to one keyframe gap away). StartSeconds
/// and LengthSeconds limit it to a clip (a highlight's own set); null covers the whole
/// video.</summary>
public sealed record FfmpegTrickplayRequest(
    int IntervalSeconds,
    int ThumbnailWidth,
    int ThumbnailHeight,
    int TileWidth,
    int TileHeight,
    EyeCrop Crop,
    bool KeyframeOnly,
    double? StartSeconds = null,
    double? LengthSeconds = null);
