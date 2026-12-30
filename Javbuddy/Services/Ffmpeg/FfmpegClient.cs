using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Scenes;

namespace Javbuddy.Services.Ffmpeg;

public interface IFfmpegClient
{
    /// <summary>Probes one file with ffprobe (-show_format -show_streams as JSON) for its duration
    /// and video/audio stream shape. Returns null if ffprobe fails to open or parse the file.</summary>
    Task<FfprobeMediaInfo?> ProbeAsync(string path, CancellationToken ct = default);

    /// <summary>The start times, in seconds, of the video and audio packets in the last
    /// <paramref name="windowSeconds"/> before each of the given positions. Reads only around those positions, from the
    /// keyframe before each window, so earlier packets are returned too. Returns null if ffprobe fails.</summary>
    Task<IReadOnlyList<double>?> ProbePacketTimesAsync(string path, IReadOnlyList<double> positions, double windowSeconds, CancellationToken ct = default);

    /// <summary>Concatenates the given parts via ffmpeg's concat demuxer with stream copy, writing
    /// an FFMETADATA chapter file so the output gets one chapter per source part. Writes the concat
    /// list and metadata file to the OS temp directory (not the source folder, which stays clean for
    /// javinizer-go's next scan) and deletes them afterward regardless of outcome.</summary>
    Task<FfmpegRunResult> ConcatWithChaptersAsync(FfmpegConcatRequest request, IProgress<FfmpegProgress>? progress, CancellationToken ct = default);

    /// <summary>Performs a lossless stream-copy remux with FFmpeg's dts2pts bitstream filter to
    /// reconstruct monotonic PTS timestamps from Picture Order Count (POC) and write CTTS offsets,
    /// fixing broken B-frame playback in web browsers. <paramref name="inputInfo"/> is the input's probe: its embedded
    /// cover art is copied without the filter.</summary>
    Task<FfmpegRunResult> RemuxDts2PtsAsync(string inputPath, FfprobeMediaInfo inputInfo, string outputPath, TimeSpan totalDuration, IProgress<FfmpegProgress>? progress, CancellationToken ct = default);

    /// <summary>Writes one frame at <paramref name="seconds"/> as a 360p WebP still (a scene
    /// screenshot). crop cuts a VR or 3D frame to one eye.</summary>
    Task<FfmpegRunResult> ExtractStillWebpAsync(string inputPath, double seconds, EyeCrop crop, string outputPath, CancellationToken ct = default);

    /// <summary>Writes one full-resolution frame at <paramref name="seconds"/> as a high-quality WebP (the source for a
    /// generated poster or fanart, which a 360p still is too small for). leftEyeOnly crops a side-by-side VR frame to its left half. WebP rather than JPEG because the bundled
    /// ffmpeg is built with only the libwebp and libsvtav1 encoders (see the Dockerfile); the caller converts it.</summary>
    Task<FfmpegRunResult> ExtractFrameWebpAsync(string inputPath, double seconds, bool leftEyeOnly, string outputPath, CancellationToken ct = default);

    /// <summary>Writes a short, silent 360p AV1 WebM at the source frame rate (a scene hover preview, played muted
    /// and looping) starting at <paramref name="seconds"/>.</summary>
    Task<FfmpegRunResult> ExtractPreviewVideoAsync(string inputPath, double seconds, double durationSeconds, EyeCrop crop, string outputPath, CancellationToken ct = default);

    /// <summary>Stream-copies the input to outputPath with its chapters replaced by the ones in
    /// ffMetadata (FFMETADATA1 text), keeping every stream and the global tags.</summary>
    Task<FfmpegRunResult> RemuxWithChaptersAsync(string inputPath, string ffMetadata, string outputPath, TimeSpan totalDuration, IProgress<FfmpegProgress>? progress, CancellationToken ct = default);

    /// <summary>Stream-copies <paramref name="durationSeconds"/> from <paramref name="startSeconds"/> into a file of ffmpeg's
    /// <paramref name="muxer"/> ("mp4", "webm", "matroska"; a lossless clip export). Stream copy can only start on a keyframe, so the
    /// clip begins at the keyframe before the start and runs to the exact end; probe the output for where it really starts. Keeps
    /// the video (not cover art) and audio streams only.</summary>
    Task<FfmpegRunResult> ExportClipCopyAsync(string inputPath, double startSeconds, double durationSeconds, string muxer, string outputPath, CancellationToken ct = default);

    /// <summary>The main video stream's packets from the keyframe at or before <paramref name="fromSeconds"/> up to
    /// <paramref name="toSeconds"/>, in file order. Null if ffprobe fails.</summary>
    Task<IReadOnlyList<VideoPacket>?> ProbeVideoPacketsAsync(string path, FfprobeMediaInfo info, double fromSeconds, double toSeconds, CancellationToken ct = default);

    /// <summary>Decodes the main video from the keyframe at or before <paramref name="fromSeconds"/> up to
    /// <paramref name="toSeconds"/> and returns the time the file gives each frame, in the order the frames are really shown.
    /// Null if ffprobe fails.</summary>
    Task<IReadOnlyList<double>?> ProbeShownFrameTimesAsync(string path, FfprobeMediaInfo info, double fromSeconds, double toSeconds, CancellationToken ct = default);

    /// <summary>Stream-copies only the kept stretches of the input, closed up, with every stream but data ones. Each
    /// stretch must start on a keyframe and end where no kept frame needs a later one (SceneRemovalPlan finds both).</summary>
    Task<FfmpegRunResult> CutAsync(FfmpegCutRequest request, IProgress<FfmpegProgress>? progress, CancellationToken ct = default);

    /// <summary>Decodes the main video from <paramref name="fromSeconds"/> to <paramref name="toSeconds"/> the way a player
    /// going through it would, and returns when each frame is shown. Null when ffmpeg fails.</summary>
    Task<IReadOnlyList<double>?> DecodeFrameTimesAsync(string path, double fromSeconds, double toSeconds, CancellationToken ct = default);

    /// <summary>Decodes the whole file (downscaled) through blackdetect and scdet and returns every
    /// black stretch and hard cut they report; null when ffmpeg fails. Slow: a full
    /// decode, so callers run it as a background job. sink, when given, gets each signal as soon as
    /// ffmpeg reports it.</summary>
    Task<FfmpegSceneSignals?> DetectSceneSignalsAsync(string inputPath, TimeSpan totalDuration, IProgress<FfmpegProgress>? progress, IFfmpegSceneSignalSink? sink = null, CancellationToken ct = default);

    /// <summary>Writes the video's trickplay tile sheets as 0.webp, 1.webp, … into outputDirectory.
    /// Decodes the whole file (or its keyframes).</summary>
    Task<FfmpegRunResult> GenerateTrickplayAsync(string inputPath, FfmpegTrickplayRequest request, string outputDirectory, TimeSpan totalDuration, IProgress<FfmpegProgress>? progress, CancellationToken ct = default);
}

/// <summary>Every ffmpeg/ffprobe run goes through <see cref="RunInstrumentedAsync{T}"/>, which takes the gate slot (if any)
/// and records the run's metrics. The gates and timeouts are for tests; the app uses the process-wide ones.
/// A run that never got a gate slot or a binary (binary missing, or cancelled while queued on a gate) is not counted; a
/// <c>Process.Start</c> failure after that counts as a failed run with reason "other". So does any failure before the process
/// exists, such as an IOException writing the concat or chapter temp files; the run's duration and active-process time include
/// those temp-file writes.</summary>
public sealed partial class FfmpegClient(IFfmpegBinaryResolver binaryResolver, JavbuddyMetrics metrics, ILogger<FfmpegClient> logger, FfmpegGate? longGate = null, FfmpegGate? shortGate = null, FfmpegTimeouts? timeouts = null) : IFfmpegClient
{
    private readonly FfmpegTimeouts timeouts = timeouts ?? new FfmpegTimeouts();
    private readonly ILogger logger = logger;

    private readonly FfmpegGate longGate = longGate ?? FfmpegGate.Long;
    private readonly FfmpegGate shortGate = shortGate ?? FfmpegGate.Short;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    [GeneratedRegex(@"time=(\d+):(\d+):(\d+(?:\.\d+)?)")]
    private static partial Regex TimeProgressPattern();

    public async Task<FfprobeMediaInfo?> ProbeAsync(string path, CancellationToken ct = default)
    {
        if (binaryResolver.FfprobePath is not { } ffprobePath) return null;

        // ffprobe is cheap and not gated, so scanning keeps going while a long decode holds the lane.
        return await RunInstrumentedAsync("probe", null, TimeSpan.Zero, RunIo.None, ct, scope => ProbeCoreAsync(scope, ffprobePath, path, scope.Token), r => r is not null, timeouts.Probe, path, () => null);
    }

    // Each position costs a seek and up to a keyframe interval of reading (over 100 MB at 100 Mbit/s), so the limit grows with them.
    public async Task<IReadOnlyList<double>?> ProbePacketTimesAsync(string path, IReadOnlyList<double> positions, double windowSeconds, CancellationToken ct = default)
    {
        if (binaryResolver.FfprobePath is not { } ffprobePath) return null;

        return await RunInstrumentedAsync("probe", null, TimeSpan.Zero, RunIo.None, ct, async scope =>
        {
            var stdout = await RunFfprobeAsync(scope, ffprobePath, BuildPacketTimesArguments(path, positions, windowSeconds), scope.Token);
            return stdout is null ? null : ParsePacketTimes(stdout);
        }, r => r is not null, timeouts.Probe * Math.Max(1, positions.Count), path, () => null);
    }

    public static List<string> BuildPacketTimesArguments(string path, IReadOnlyList<double> positions, double windowSeconds) =>
    [
        "-read_intervals", string.Join(',', positions.Select(p => $"{FormatSeconds(Math.Max(0, p - windowSeconds))}%{FormatSeconds(p)}")),
        "-show_entries", "packet=codec_type,pts_time",
        path,
    ];

    /// <summary>The pts_time of every video and audio packet in ffprobe's JSON (-show_entries packet); null when the JSON
    /// can't be parsed.</summary>
    public static IReadOnlyList<double>? ParsePacketTimes(string json)
    {
        try
        {
            return (JsonSerializer.Deserialize<FfprobeOutput>(json, JsonOptions)?.Packets ?? [])
                .Where(p => p.CodecType is "video" or "audio")
                .Select(p => double.TryParse(p.PtsTime, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ? seconds : (double?)null)
                .OfType<double>()
                .ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<FfprobeMediaInfo?> ProbeCoreAsync(FfmpegRunScope scope, string ffprobePath, string path, CancellationToken ct)
    {
        var stdout = await RunFfprobeAsync(scope, ffprobePath, ["-show_format", "-show_streams", "-show_chapters", path], ct);
        return stdout is null ? null : ParseProbeOutput(stdout);
    }

    /// <summary>Runs ffprobe with JSON output and returns its stdout, or null when it exits with an error.</summary>
    private static async Task<string?> RunFfprobeAsync(FfmpegRunScope scope, string ffprobePath, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        // "error" rather than "quiet" so a failure's reason (moov atom not found, ...) reaches stderr for the failure metric; stdout is unaffected.
        var startInfo = CreateStartInfo(ffprobePath, ["-v", "error", "-print_format", "json", .. arguments], readStdout: true);

        using var process = new Process { StartInfo = startInfo };
        scope.StartAtLowPriority(process);
        // stderr is redirected, so it has to be read too: ffprobe blocks once the pipe buffer fills.
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        string stdout;
        try
        {
            stdout = await process.StandardOutput.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            scope.Observe(await stderrTask);
        }
        catch (OperationCanceledException)
        {
            scope.Kill(process);
            throw;
        }

        return process.ExitCode == 0 ? stdout : null;
    }

    /// <summary>Maps ffprobe's JSON (-show_format -show_streams -show_chapters) onto
    /// FfprobeMediaInfo; null when the JSON can't be parsed.</summary>
    public static FfprobeMediaInfo? ParseProbeOutput(string json)
    {
        FfprobeOutput? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<FfprobeOutput>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }

        if (parsed is null) return null;

        var durationSeconds = double.TryParse(parsed.Format?.Duration, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
        // Skip embedded cover art (an mjpeg/png "video" stream flagged attached_pic), which can come before the real video;
        // the clip copy's -map 0:V skips it the same way.
        var videoStreams = parsed.Streams?.Where(s => s.CodecType == "video").ToList() ?? [];
        var videoStream = videoStreams.FirstOrDefault(s => s.Disposition?.AttachedPic != 1);
        var audioStream = parsed.Streams?.FirstOrDefault(s => s.CodecType == "audio");

        return new FfprobeMediaInfo
        {
            DurationSeconds = durationSeconds,
            StartSeconds = ParseSeconds(parsed.Format?.StartTime),
            MediaSeconds = MediaSeconds(parsed, durationSeconds),
            VideoCodec = videoStream?.CodecName,
            Width = videoStream?.Width,
            Height = videoStream?.Height,
            FrameRate = ParseFrameRate(videoStream?.RFrameRate),
            AudioCodec = audioStream?.CodecName,
            AudioChannels = audioStream?.Channels,
            VideoStreamCount = videoStreams.Count,
            CoverStreamPositions = [.. videoStreams.Index().Where(s => s.Item.Disposition?.AttachedPic == 1).Select(s => s.Index)],
            AudioStreamCount = parsed.Streams?.Count(s => s.CodecType == "audio") ?? 0,
            SubtitleStreamCount = parsed.Streams?.Count(s => s.CodecType == "subtitle") ?? 0,
            VideoSideData = [.. videoStreams.Where(s => s.Disposition?.AttachedPic != 1).Index().SelectMany(s => SideData(s.Index, s.Item)).Distinct()],
            MediaStreams = [.. (parsed.Streams ?? [])
                .Where(s => s.CodecType is "video" or "audio" or "subtitle" && s.Disposition?.AttachedPic != 1)
                .Select(s => new MediaStream(s.Index, s.CodecType!, s.CodecName))],
            ChapterCount = parsed.Chapters?.Count ?? 0,
            Chapters = (parsed.Chapters ?? [])
                .Select(c => new FfprobeChapterInfo(
                    ParseSeconds(c.StartTime),
                    ParseSeconds(c.EndTime),
                    ChapterTitle(c.Tags)))
                .ToList(),
        };
    }

    // With the stereo layout and the projection: MOV keeps a "Stereo 3D" entry for a side-by-side video, but of type "unspecified".
    private static IEnumerable<VideoSideData> SideData(int track, FfprobeStream stream) =>
        (stream.SideData ?? [])
            // Bit rates the decoder worked out, not something the file says.
            .Where(d => d.Type is { Length: > 0 } and not "CPB properties")
            .Select(d => new VideoSideData(track, d.Detail is { } detail ? $"{d.Type} ({detail})" : d.Type!));

    private static double? MediaSeconds(FfprobeOutput parsed, double durationSeconds)
    {
        var ends = (parsed.Streams ?? [])
            .Where(s => s.CodecType == "audio" || (s.CodecType == "video" && s.Disposition?.AttachedPic != 1))
            .Select(StreamEndSeconds)
            .ToList();
        if (ends.Count == 0 || ends.Contains(null)) return null;

        var media = ends.Max()!.Value - ParseSeconds(parsed.Format?.StartTime);
        return media > 0 ? Math.Min(media, durationSeconds) : null;
    }

    // MKV has no stream duration, only a DURATION tag ("00:00:13.023000000"), which ffmpeg writes as the end timestamp.
    private static double? StreamEndSeconds(FfprobeStream stream)
    {
        if (double.TryParse(stream.Duration, NumberStyles.Float, CultureInfo.InvariantCulture, out var duration))
        {
            return ParseSeconds(stream.StartTime) + duration;
        }

        var parts = stream.Tags?.GetValueOrDefault("DURATION")?.Split(':');
        return parts is [var h, var m, var s]
            && int.TryParse(h, NumberStyles.None, CultureInfo.InvariantCulture, out var hours)
            && int.TryParse(m, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            && double.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds)
            ? (hours * 3600d) + (minutes * 60) + seconds
            : null;
    }

    // Tag keys keep the container's casing (MKV can carry TITLE), so match case-insensitively.
    private static string? ChapterTitle(Dictionary<string, string>? tags)
    {
        var title = tags?.FirstOrDefault(t => string.Equals(t.Key, "title", StringComparison.OrdinalIgnoreCase)).Value;
        return title.TrimToNull();
    }

    private static double ParseSeconds(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ? seconds : 0;

    public async Task<FfmpegRunResult> ConcatWithChaptersAsync(FfmpegConcatRequest request, IProgress<FfmpegProgress>? progress, CancellationToken ct = default)
    {
        if (binaryResolver.FfmpegPath is not { } ffmpegPath)
        {
            return FfmpegRunResult.Failed("ffmpeg is not available. Install it on the PATH or set Ffmpeg__Path to the executable, then restart Javbuddy.");
        }

        var totalDuration = TimeSpan.FromMicroseconds(request.Parts.Sum(p => p.DurationMicroseconds));
        return await RunInstrumentedAsync("concat", null, totalDuration, new RunIo([.. request.Parts.Select(p => p.AbsolutePath)], request.OutputPath), ct, scope => ConcatCoreAsync(scope, ffmpegPath, request, totalDuration, progress, ct), r => r.Success);
    }

    private async Task<FfmpegRunResult> ConcatCoreAsync(FfmpegRunScope scope, string ffmpegPath, FfmpegConcatRequest request, TimeSpan totalDuration, IProgress<FfmpegProgress>? progress, CancellationToken ct)
    {
        var concatListPath = Path.Combine(Path.GetTempPath(), $"javbuddy-vr-merge-{Guid.NewGuid():N}.concat.txt");
        var metadataPath = Path.Combine(Path.GetTempPath(), $"javbuddy-vr-merge-{Guid.NewGuid():N}.metadata.txt");

        try
        {
            await File.WriteAllTextAsync(concatListPath, VrMerge.VrPartDetector.BuildConcatList(request.Parts.Select(p => p.AbsolutePath).ToList()), ct);
            await File.WriteAllTextAsync(metadataPath, VrMerge.VrPartDetector.BuildFfMetadata(request.Parts.Select(p => (p.ChapterTitle, p.DurationMicroseconds)).ToList()), ct);

            return await RunWithProgressAsync(scope, ffmpegPath, BuildConcatArguments(concatListPath, metadataPath, request.StreamIndexes, request.OutputPath), totalDuration, progress, ct);
        }
        finally
        {
            BestEffortFile.TryDeleteFile(concatListPath);
            BestEffortFile.TryDeleteFile(metadataPath);
        }
    }

    /// <summary>Every stream is mapped by its position: without a -map, ffmpeg keeps one video, audio and subtitle track and
    /// silently drops the rest. Not -map 0:V: the concat demuxer doesn't pass on that a stream is cover art, which would become
    /// a video track (checked with ffmpeg 9.1).</summary>
    public static List<string> BuildConcatArguments(string concatListPath, string metadataPath, IReadOnlyList<int> streamIndexes, string outputPath) =>
    [
        "-hide_banner", "-nostdin", "-y", "-fflags", "+genpts",
        "-f", "concat", "-safe", "0", "-i", concatListPath,
        "-i", metadataPath,
        .. streamIndexes.SelectMany(i => (string[])["-map", string.Create(CultureInfo.InvariantCulture, $"0:{i}")]),
        "-c", "copy", "-map_metadata", "1",
        "-avoid_negative_ts", "make_zero",
        .. KeepSideDataArguments(outputPath), outputPath,
    ];

    /// <summary>Goes right before the output of every rewrite of a video. Without -strict unofficial, ffmpeg's MP4 muxer leaves
    /// out the VR layout and the Dolby Vision configuration with no more than a warning. For .m4v ffmpeg picks its iPod muxer,
    /// which never writes the VR layout and refuses HEVC. Checked with ffmpeg 9.1.</summary>
    private static string[] KeepSideDataArguments(string outputPath) =>
        Path.GetExtension(outputPath).Equals(".m4v", StringComparison.OrdinalIgnoreCase)
            ? ["-strict", "unofficial", "-f", "mp4"]
            : ["-strict", "unofficial"];

    public Task<FfmpegRunResult> ExtractStillWebpAsync(string inputPath, double seconds, EyeCrop crop, string outputPath, CancellationToken ct = default) =>
        RunAsync("still", inputPath, outputPath, BuildStillArguments(inputPath, seconds, crop, outputPath), ct);

    public Task<FfmpegRunResult> ExtractFrameWebpAsync(string inputPath, double seconds, bool leftEyeOnly, string outputPath, CancellationToken ct = default) =>
        RunAsync("still", inputPath, outputPath, BuildFrameWebpArguments(inputPath, seconds, leftEyeOnly, outputPath), ct);

    public static List<string> BuildFrameWebpArguments(string inputPath, double seconds, bool leftEyeOnly, string outputPath) =>
    [
        "-hide_banner", "-nostdin", "-y",
        "-ss", FormatSeconds(seconds), "-i", inputPath,
        "-frames:v", "1", "-an", "-sn",
        // Full size, but the same BT.601 conversion every other WebP here uses (see WebpScaleOptions): without it a
        // BT.709 source comes out with darker, pinker skin tones.
        "-vf", (leftEyeOnly ? "crop=iw/2:ih:0:0," : "") + $"scale=iw:ih:{WebpScaleOptions}",
        "-c:v", "libwebp", "-quality", "95", "-compression_level", "4",
        outputPath,
    ];

    public Task<FfmpegRunResult> ExtractPreviewVideoAsync(string inputPath, double seconds, double durationSeconds, EyeCrop crop, string outputPath, CancellationToken ct = default) =>
        RunAsync("preview", inputPath, outputPath, BuildPreviewVideoArguments(inputPath, seconds, durationSeconds, crop, outputPath), ct);

    public async Task<FfmpegRunResult> ExportClipCopyAsync(string inputPath, double startSeconds, double durationSeconds, string muxer, string outputPath, CancellationToken ct = default)
    {
        if (binaryResolver.FfmpegPath is not { } ffmpegPath)
        {
            return FfmpegRunResult.Failed("ffmpeg is not available.");
        }

        // Ungated: a stream copy uses almost no CPU, so it has no reason to queue behind a decode.
        var arguments = BuildClipCopyArguments(inputPath, startSeconds, durationSeconds, muxer, outputPath);
        return await RunInstrumentedAsync("clip_export", null, TimeSpan.FromSeconds(Math.Max(durationSeconds, 0)), new RunIo([inputPath], outputPath), ct, scope => RunCoreAsync(scope, ffmpegPath, arguments, ct), r => r.Success);
    }

    // Input seeking with stream copy starts at the keyframe before -ss; -t still ends at start + duration, and make_zero shifts the
    // pre-roll's negative timestamps to start at 0. Only video (0:V leaves out attached cover pictures) and audio are mapped:
    // subtitle (mov_text, SRT, PGS), data (tmcd) and attachment streams fit only some containers and would fail the whole copy.
    public static List<string> BuildClipCopyArguments(string inputPath, double startSeconds, double durationSeconds, string muxer, string outputPath) =>
    [
        "-hide_banner", "-nostdin", "-y",
        "-ss", FormatSeconds(startSeconds), "-i", inputPath,
        "-t", FormatSeconds(durationSeconds),
        "-map", "0:V", "-map", "0:a?",
        "-c", "copy", "-avoid_negative_ts", "make_zero",
        "-f", muxer,
        outputPath,
    ];

    public async Task<FfmpegRunResult> RemuxWithChaptersAsync(string inputPath, string ffMetadata, string outputPath, TimeSpan totalDuration, IProgress<FfmpegProgress>? progress, CancellationToken ct = default)
    {
        if (binaryResolver.FfmpegPath is not { } ffmpegPath)
        {
            return FfmpegRunResult.Failed("ffmpeg is not available.");
        }

        // Deliberately not gated: writing chapters is user-initiated and shouldn't queue behind hours of background trickplay or scene detection.
        return await RunInstrumentedAsync("remux_chapters", null, totalDuration, new RunIo([inputPath], outputPath), ct, scope => RemuxChaptersCoreAsync(scope, ffmpegPath, inputPath, ffMetadata, outputPath, totalDuration, progress, ct), r => r.Success);
    }

    private Task<FfmpegRunResult> RemuxChaptersCoreAsync(FfmpegRunScope scope, string ffmpegPath, string inputPath, string ffMetadata, string outputPath, TimeSpan totalDuration, IProgress<FfmpegProgress>? progress, CancellationToken ct) =>
        WithChapterMetadataAsync(ffMetadata, ct, metadataPath =>
            RunWithProgressAsync(scope, ffmpegPath, BuildChapterRemuxArguments(inputPath, metadataPath, outputPath), totalDuration, progress, ct, activity: " while writing chapters"));

    /// <summary>Writes the chapter metadata to a file in the OS temp directory for <paramref name="run"/>, and deletes it
    /// afterwards regardless of outcome.</summary>
    private static async Task<FfmpegRunResult> WithChapterMetadataAsync(string ffMetadata, CancellationToken ct, Func<string, Task<FfmpegRunResult>> run)
    {
        var metadataPath = Path.Combine(Path.GetTempPath(), $"javbuddy-chapters-{Guid.NewGuid():N}.metadata.txt");
        try
        {
            await File.WriteAllTextAsync(metadataPath, ffMetadata, ct);
            return await run(metadataPath);
        }
        finally
        {
            BestEffortFile.TryDeleteFile(metadataPath);
        }
    }

    public async Task<IReadOnlyList<VideoPacket>?> ProbeVideoPacketsAsync(string path, FfprobeMediaInfo info, double fromSeconds, double toSeconds, CancellationToken ct = default)
    {
        if (binaryResolver.FfprobePath is not { } ffprobePath) return null;

        return await RunInstrumentedAsync("probe", null, TimeSpan.Zero, RunIo.None, ct, async scope =>
        {
            var stdout = await RunFfprobeAsync(scope, ffprobePath, BuildVideoPacketsArguments(path, info, fromSeconds, toSeconds), scope.Token);
            return stdout is null ? null : ParseVideoPackets(stdout, info.StartSeconds);
        }, r => r is not null, timeouts.Probe * 4, path, () => null);
    }

    public static List<string> BuildVideoPacketsArguments(string path, FfprobeMediaInfo info, double fromSeconds, double toSeconds) =>
    [
        "-select_streams", string.Create(CultureInfo.InvariantCulture, $"v:{MainVideoPosition(info)}"),
        "-read_intervals", $"{FormatSeconds(fromSeconds + info.StartSeconds)}%{FormatSeconds(toSeconds + info.StartSeconds)}",
        "-show_entries", "packet=pts_time,flags",
        path,
    ];

    public async Task<IReadOnlyList<double>?> ProbeShownFrameTimesAsync(string path, FfprobeMediaInfo info, double fromSeconds, double toSeconds, CancellationToken ct = default)
    {
        if (binaryResolver.FfprobePath is not { } ffprobePath) return null;

        return await RunInstrumentedAsync("probe", null, TimeSpan.Zero, RunIo.None, ct, async scope =>
        {
            var stdout = await RunFfprobeAsync(scope, ffprobePath, BuildShownFrameTimesArguments(path, info, fromSeconds, toSeconds), scope.Token);
            return stdout is null ? null : ParseShownFrameTimes(stdout, info.StartSeconds);
        }, r => r is not null, timeouts.Probe * 4, path, () => null);
    }

    // pts_time, not best_effort_timestamp_time: that one is ffmpeg's guess, which hides wrong times. ffprobe decodes on one
    // thread unless told otherwise.
    public static List<string> BuildShownFrameTimesArguments(string path, FfprobeMediaInfo info, double fromSeconds, double toSeconds) =>
    [
        "-threads", "0",
        "-select_streams", string.Create(CultureInfo.InvariantCulture, $"v:{MainVideoPosition(info)}"),
        "-read_intervals", $"{FormatSeconds(fromSeconds + info.StartSeconds)}%{FormatSeconds(toSeconds + info.StartSeconds)}",
        "-show_entries", "frame=pts_time",
        path,
    ];

    public static IReadOnlyList<double>? ParseShownFrameTimes(string json, double startSeconds)
    {
        try
        {
            return (JsonSerializer.Deserialize<FfprobeOutput>(json, JsonOptions)?.Frames ?? [])
                .Where(f => f.PtsTime is not null)
                .Select(f => ParseSeconds(f.PtsTime) - startSeconds)
                .ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Cover art can come before the real video.
    private static int MainVideoPosition(FfprobeMediaInfo info) =>
        Enumerable.Range(0, Math.Max(info.VideoStreamCount, 1)).Except(info.CoverStreamPositions).FirstOrDefault();

    public static IReadOnlyList<VideoPacket>? ParseVideoPackets(string json, double startSeconds)
    {
        try
        {
            return (JsonSerializer.Deserialize<FfprobeOutput>(json, JsonOptions)?.Packets ?? [])
                .Where(p => p.PtsTime is not null)
                .Select(p => new VideoPacket(ParseSeconds(p.PtsTime) - startSeconds, p.Flags?.Contains('K') == true))
                .ToList();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<FfmpegRunResult> CutAsync(FfmpegCutRequest request, IProgress<FfmpegProgress>? progress, CancellationToken ct = default)
    {
        if (binaryResolver.FfmpegPath is not { } ffmpegPath)
        {
            return FfmpegRunResult.Failed("ffmpeg is not available.");
        }

        // Ungated, like writing chapters: the user is waiting for it, and a stream copy needs almost no CPU.
        // The whole input, not what is kept of it: ffmpeg reads on through the removed stretches, and its time= is that of the
        // packets before the filter moves them (checked with ffmpeg 9.1).
        var total = TimeSpan.FromSeconds(request.InputInfo.DurationSeconds);
        return await RunInstrumentedAsync("cut", null, total, new RunIo([request.InputPath], request.OutputPath), ct, scope =>
            request.ChapterMetadata is { } metadata
                ? WithChapterMetadataAsync(metadata, ct, metadataPath => CutCoreAsync(scope, metadataPath))
                : CutCoreAsync(scope, null), r => r.Success);

        async Task<FfmpegRunResult> CutCoreAsync(FfmpegRunScope scope, string? metadataPath)
        {
            var result = await RunWithProgressAsync(scope, ffmpegPath, BuildCutArguments(request, metadataPath), total, progress, ct, CopyProgressParser(), " while cutting the file");
            if (result.Success) progress?.Report(Copied(total));
            return result;
        }
    }

    /// <summary>Like <see cref="ParseProgressLine"/>, and <see cref="FfmpegProgress.Finishing"/> from the moment ffmpeg has copied
    /// everything and starts moving an MP4's index to the front. That takes a while on a large file, and ffmpeg says nothing
    /// more until it is done.</summary>
    public static Func<string, TimeSpan, FfmpegProgress?> CopyProgressParser()
    {
        var copied = false;
        return (line, total) =>
        {
            if (!copied && line.Contains("Starting second pass", StringComparison.Ordinal))
            {
                copied = true;
                return Copied(total);
            }
            return copied ? null : ParseProgressLine(line, total);
        };
    }

    private static FfmpegProgress Copied(TimeSpan total) => new(100, total, Finishing: true);

    // mkvmerge's per-track statistics describe the uncut track, and MediaInfo reports them as the file's bit rate and size.
    private static readonly string[] TrackStatisticsTags =
        ["BPS", "NUMBER_OF_FRAMES", "NUMBER_OF_BYTES", "_STATISTICS_WRITING_APP", "_STATISTICS_WRITING_DATE_UTC", "_STATISTICS_TAGS"];

    /// <summary>One pass over the input: the noise filter drops every packet shown outside the kept stretches and setts moves
    /// the rest up. Not the concat demuxer with in and out points: that one cuts by decoding time, so it keeps frames that
    /// refer to removed ones, and an open-GOP HEVC file then lost its first five seconds after a cut (checked with ffmpeg 9.1).
    /// Cover art is copied without the filters, as in <see cref="BuildDts2PtsRemuxArguments"/>.</summary>
    public static List<string> BuildCutArguments(FfmpegCutRequest request, string? metadataPath)
    {
        var info = request.InputInfo;
        var arguments = new List<string> { "-hide_banner", "-nostdin", "-y", "-i", request.InputPath };
        if (metadataPath is not null) arguments.AddRange(["-i", metadataPath]);
        arguments.AddRange(["-map", "0", "-map", "-0:d?", "-map_metadata", "0", "-map_chapters", metadataPath is null ? "-1" : "1", "-c", "copy"]);

        var filter = BuildCutFilter(request.Keep);
        foreach (var position in Enumerable.Range(0, info.VideoStreamCount).Except(info.CoverStreamPositions))
        {
            arguments.AddRange([string.Create(CultureInfo.InvariantCulture, $"-bsf:v:{position}"), filter]);
        }
        if (info.AudioStreamCount > 0) arguments.AddRange(["-bsf:a", filter]);
        if (info.SubtitleStreamCount > 0) arguments.AddRange(["-bsf:s", filter]);

        if (SceneChapterPlan.IsMp4Family(request.OutputPath))
        {
            arguments.AddRange(["-movflags", "+faststart"]);
        }
        else
        {
            foreach (var tag in TrackStatisticsTags)
            {
                arguments.AddRange(["-metadata:s", $"{tag}=", "-metadata:s", $"{tag}-eng="]);
            }
        }
        arguments.AddRange([.. KeepSideDataArguments(request.OutputPath), request.OutputPath]);
        return arguments;
    }

    private static string BuildCutFilter(IReadOnlyList<(double Start, double End)> keep)
    {
        // Half a millisecond early at both ends, so a timestamp rounded to milliseconds falls on the right side.
        static string At(double seconds) => (seconds - 0.0005).ToString("0.000000", CultureInfo.InvariantCulture);

        var inside = string.Join('+', keep.Select(k => InsideOf(k.Start, k.End)));
        // A stretch from the very start has no lower bound: in a file that was trimmed without re-encoding, the keyframe its
        // first frames are built from has a time before zero.
        static string InsideOf(double start, double end) =>
            start <= 0 ? $"lt(pts*tb\\,{At(end)})" : $"gte(pts*tb\\,{At(start)})*lt(pts*tb\\,{At(end)})";

        var shift = new List<string>();
        var previousEnd = 0.0;
        foreach (var (start, end) in keep)
        {
            var removed = (start - previousEnd).ToString("0.000000", CultureInfo.InvariantCulture);
            shift.Add($"gte(PTS*TB\\,{At(start)})*{removed}");
            previousEnd = end;
        }
        var ticks = $"round(({string.Join('+', shift)})/TB)";
        return $"noise=amount=0:drop=not({inside}),setts=pts=PTS-{ticks}:dts=DTS-{ticks}";
    }

    public async Task<IReadOnlyList<double>?> DecodeFrameTimesAsync(string path, double fromSeconds, double toSeconds, CancellationToken ct = default)
    {
        if (binaryResolver.FfmpegPath is not { } ffmpegPath) return null;

        var from = Math.Max(fromSeconds, 0);
        return await RunInstrumentedAsync("cut_check", null, TimeSpan.Zero, RunIo.None, ct, async scope =>
        {
            using var process = new Process { StartInfo = CreateStartInfo(ffmpegPath, BuildFrameTimesArguments(path, from, toSeconds)) };
            scope.StartAtLowPriority(process);
            var times = new List<double>();
            try
            {
                while (await process.StandardError.ReadLineAsync(scope.Token) is { } line)
                {
                    scope.Observe(line);
                    if (ShowinfoTimePattern().Match(line) is { Success: true } match)
                    {
                        times.Add(from + double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture));
                    }
                }
                await process.WaitForExitAsync(scope.Token);
            }
            catch (OperationCanceledException)
            {
                scope.Kill(process);
                throw;
            }
            return process.ExitCode == 0 ? (IReadOnlyList<double>)times : null;
        }, r => r is not null, timeouts.Short, path, () => null);
    }

    public static List<string> BuildFrameTimesArguments(string path, double fromSeconds, double toSeconds) =>
    [
        "-hide_banner", "-nostdin", "-nostats",
        "-ss", FormatSeconds(fromSeconds), "-t", FormatSeconds(toSeconds - fromSeconds), "-i", path,
        "-map", "0:V:0", "-vf", "showinfo", "-f", "null", "-",
    ];

    public async Task<FfmpegSceneSignals?> DetectSceneSignalsAsync(string inputPath, TimeSpan totalDuration, IProgress<FfmpegProgress>? progress, IFfmpegSceneSignalSink? sink = null, CancellationToken ct = default)
    {
        if (binaryResolver.FfmpegPath is not { } ffmpegPath) return null;

        return await RunInstrumentedAsync("scene_detect", longGate, totalDuration, new RunIo([inputPath]), ct, scope => DetectSceneSignalsCoreAsync(scope, ffmpegPath, inputPath, totalDuration, progress, sink, ct), r => r is not null);
    }

    private static async Task<FfmpegSceneSignals?> DetectSceneSignalsCoreAsync(FfmpegRunScope scope, string ffmpegPath, string inputPath, TimeSpan totalDuration, IProgress<FfmpegProgress>? progress, IFfmpegSceneSignalSink? sink, CancellationToken ct)
    {
        using var process = new Process { StartInfo = CreateStartInfo(ffmpegPath, BuildSceneDetectionArguments(inputPath)) };
        scope.StartAtLowPriority(process);

        var blacks = new List<FfmpegBlackStretch>();
        var cuts = new List<FfmpegSceneCut>();
        try
        {
            // Stats lines end in \r, which ReadLineAsync also treats as a line break, so progress and
            // filter reports arrive as separate lines.
            string? line;
            while ((line = await process.StandardError.ReadLineAsync(ct)) is not null)
            {
                scope.Observe(line);
                switch (ParseSceneSignalLine(line))
                {
                    case FfmpegBlackStretch black:
                        blacks.Add(black);
                        if (sink is not null) await sink.OnBlackStretchAsync(black, ct);
                        break;
                    case FfmpegSceneCut cut:
                        cuts.Add(cut);
                        if (sink is not null) await sink.OnCutAsync(cut, ct);
                        break;
                    default:
                        if (ParseProgressLine(line, totalDuration) is { } p)
                        {
                            progress?.Report(p);
                            if (sink is not null) await sink.OnDecodedAsync(p.Elapsed.TotalSeconds, ct);
                        }
                        break;
                }
            }
            await process.WaitForExitAsync(ct);
        }
        catch
        {
            // Cancelled, or the sink failed: don't leave the decode running.
            scope.Kill(process);
            throw;
        }

        return process.ExitCode == 0 ? new FfmpegSceneSignals(blacks, cuts) : null;
    }

    /// <summary>Audio/subtitles skipped and the picture scaled to 480 px wide before the filters, which
    /// makes them cheap next to the decode itself (the dominating cost). blackdetect reports black
    /// stretches of at least 0.3 s (pixels under 10% luma); scdet reports cuts scoring 8+ — both
    /// deliberately permissive, SceneBoundaryDetector filters them.</summary>
    public static List<string> BuildSceneDetectionArguments(string inputPath) =>
    [
        "-hide_banner", "-nostdin",
        "-i", inputPath,
        "-an", "-sn", "-dn",
        "-vf", "scale=480:-2,blackdetect=d=0.3:pix_th=0.10,scdet=threshold=8",
        "-f", "null", "-",
    ];

    [GeneratedRegex(@"black_start:\s*([\d.]+)\s+black_end:\s*([\d.]+)")]
    private static partial Regex BlackDetectPattern();

    [GeneratedRegex(@"lavfi\.scd\.score:\s*([\d.]+),\s*lavfi\.scd\.time:\s*([\d.]+)")]
    private static partial Regex SceneCutPattern();

    /// <summary>A blackdetect or scdet report in one ffmpeg stderr line, or null.</summary>
    public static object? ParseSceneSignalLine(string line)
    {
        if (BlackDetectPattern().Match(line) is { Success: true } black)
        {
            return new FfmpegBlackStretch(
                double.Parse(black.Groups[1].Value, CultureInfo.InvariantCulture),
                double.Parse(black.Groups[2].Value, CultureInfo.InvariantCulture));
        }
        if (SceneCutPattern().Match(line) is { Success: true } cut)
        {
            return new FfmpegSceneCut(
                double.Parse(cut.Groups[2].Value, CultureInfo.InvariantCulture),
                double.Parse(cut.Groups[1].Value, CultureInfo.InvariantCulture));
        }
        return null;
    }

    /// <summary>-map 0 keeps every stream but -map -0:d? drops data streams: an MP4's existing
    /// chapters also live in a QuickTime chapter data track, which would otherwise be copied along
    /// (duplicate chapters in MP4, and a hard failure writing Matroska). Chapters come from the
    /// metadata input (-map_chapters 1), global tags from the original (-map_metadata 0).</summary>
    public static List<string> BuildChapterRemuxArguments(string inputPath, string metadataPath, string outputPath)
    {
        var arguments = new List<string>
        {
            "-hide_banner", "-nostdin", "-y",
            "-i", inputPath, "-i", metadataPath,
            "-map", "0", "-map", "-0:d?",
            "-map_metadata", "0", "-map_chapters", "1",
            "-c", "copy",
        };
        if (SceneChapterPlan.IsMp4Family(outputPath))
        {
            arguments.AddRange(["-movflags", "+faststart"]);
        }
        arguments.AddRange([.. KeepSideDataArguments(outputPath), outputPath]);
        return arguments;
    }

    // WebP (VP8) is always decoded as limited-range BT.601, but sources are usually BT.709, and ffmpeg
    // hands libwebp the YUV planes as-is — without out_color_matrix skin tones came out darker and
    // pinker. The input matrix comes from the source's colour tags (untagged is treated as BT.601).
    // Measured on scene media and trickplay sheets.
    private const string WebpScaleOptions = "flags=lanczos+accurate_rnd+full_chroma_int:out_color_matrix=bt601:out_range=tv";

    // A real video codec carries its colour tags in the stream, so the preview stays BT.709.
    // setparams tags every frame: -colorspace and friends on the encoder lose to an
    // untagged source's frame properties, leaving primaries and transfer "unknown" in the file.
    private const string VideoScaleOptions = "flags=lanczos+accurate_rnd+full_chroma_int:out_color_matrix=bt709:out_range=tv";
    private const string Bt709Tags = "setparams=colorspace=bt709:color_primaries=bt709:color_trc=bt709:range=tv";

    // One thumbnail per interval (the fps filter takes the frame nearest each interval's middle),
    // scaled to the exact thumbnail size the manifest records, then packed into sheets. Verified on
    // a real 2 h 1080p file: full decode ~9 min on 4 cores, keyframe-only ~41 s.
    // showinfo logs each thumbnail's timestamp for progress: ffmpeg's own time= follows the output,
    // which only moves once a whole sheet (1000 s of video) is written. Measured on a
    // real 1080p file: identical sheets, no measurable slowdown.
    public static List<string> BuildTrickplayArguments(string inputPath, FfmpegTrickplayRequest request, string outputDirectory)
    {
        var arguments = new List<string> { "-hide_banner", "-nostdin", "-y" };
        if (request.KeyframeOnly)
        {
            arguments.AddRange(["-skip_frame", "nokey"]);
        }
        // A clip seeks on the input, which is frame-accurate when decoding and restarts the
        // timestamps at 0, so the fps filter samples the clip just as it does a whole video.
        if (request.StartSeconds is { } start)
        {
            arguments.AddRange(["-ss", start.ToString("0.###", CultureInfo.InvariantCulture)]);
        }
        if (request.LengthSeconds is { } length)
        {
            arguments.AddRange(["-t", length.ToString("0.###", CultureInfo.InvariantCulture)]);
        }
        var filters = new List<string>();
        if (CropFilter(request.Crop) is { } crop) filters.Add(crop);
        filters.Add(string.Create(CultureInfo.InvariantCulture, $"fps=1/{request.IntervalSeconds}"));
        filters.Add(string.Create(CultureInfo.InvariantCulture, $"scale={request.ThumbnailWidth}:{request.ThumbnailHeight}:{WebpScaleOptions}"));
        filters.Add("showinfo");
        filters.Add(string.Create(CultureInfo.InvariantCulture, $"tile={request.TileWidth}x{request.TileHeight}"));
        arguments.AddRange([
            "-i", inputPath,
            "-an", "-sn", "-dn",
            "-vf", string.Join(',', filters),
            "-c:v", "libwebp", "-quality", "75",
            "-start_number", "0",
            Path.Combine(outputDirectory, "%d.webp"),
        ]);
        return arguments;
    }

    public async Task<FfmpegRunResult> GenerateTrickplayAsync(string inputPath, FfmpegTrickplayRequest request, string outputDirectory, TimeSpan totalDuration, IProgress<FfmpegProgress>? progress, CancellationToken ct = default)
    {
        if (binaryResolver.FfmpegPath is not { } ffmpegPath)
        {
            return FfmpegRunResult.Failed("ffmpeg is not available.");
        }

        // A highlight's clip is a few seconds of video, so it goes in the short lane rather than waiting behind a full decode.
        var gate = request.StartSeconds is null ? longGate : shortGate;
        // A clip only covers LengthSeconds of the video, so that is the media it processes.
        var inputDuration = request.LengthSeconds is { } length ? TimeSpan.FromSeconds(length) : totalDuration;
        return await RunInstrumentedAsync("trickplay", gate, inputDuration, new RunIo(request.StartSeconds is null ? [inputPath] : [], OutputDirectory: outputDirectory), ct, scope => GenerateTrickplayCoreAsync(scope, ffmpegPath, inputPath, request, outputDirectory, totalDuration, progress, scope.Token), r => r.Success,
            // A highlight clip (short lane) gets a deadline scaled to its length (a full decode of up to 15 minutes of video); the
            // full-file sheet generation is a long decode and is left unbounded.
            request.StartSeconds is null ? null : timeouts.ForClip(request.LengthSeconds ?? 0), inputPath, TimedOutResult);
    }

    private Task<FfmpegRunResult> GenerateTrickplayCoreAsync(FfmpegRunScope scope, string ffmpegPath, string inputPath, FfmpegTrickplayRequest request, string outputDirectory, TimeSpan totalDuration, IProgress<FfmpegProgress>? progress, CancellationToken ct) =>
        RunWithProgressAsync(scope, ffmpegPath, BuildTrickplayArguments(inputPath, request, outputDirectory), totalDuration, progress, ct, ParseShowinfoLine);

    /// <summary>Parses one showinfo filter line (e.g. "[Parsed_showinfo_2 @ 0x…] n:  54 pts:     54
    /// pts_time:540 duration: …") into a percent-complete against the known total duration, like
    /// ParseProgressLine. Returns null for any other line.</summary>
    public static FfmpegProgress? ParseShowinfoLine(string line, TimeSpan totalDuration)
    {
        var match = ShowinfoTimePattern().Match(line);
        if (!match.Success) return null;

        var elapsed = TimeSpan.FromSeconds(double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture));
        var percent = totalDuration > TimeSpan.Zero
            ? Math.Clamp(elapsed.TotalSeconds / totalDuration.TotalSeconds * 100.0, 0, 100)
            : 0;
        return new FfmpegProgress(percent, elapsed);
    }

    [GeneratedRegex(@"^\[Parsed_showinfo_\d+ @ [^\]]+\] n:\s*\d+ pts:\s*-?\d+ pts_time:(\d+(?:\.\d+)?)")]
    private static partial Regex ShowinfoTimePattern();

    // Input seeking (-ss before -i) jumps straight to the nearest keyframe instead of decoding from
    // the start — essential on multi-GB 8K VR files over a network share.
    public static List<string> BuildStillArguments(string inputPath, double seconds, EyeCrop crop, string outputPath) =>
    [
        "-hide_banner", "-nostdin", "-y",
        "-ss", FormatSeconds(seconds), "-i", inputPath,
        "-frames:v", "1", "-an",
        "-vf", SceneVideoFilter(crop),
        "-c:v", "libwebp", "-quality", "85", "-compression_level", "6",
        outputPath,
    ];

    // A video codec over animated WebP: motion compensation makes it ~120 KB at 10 fps instead of
    // ~408 KB at higher quality. AV1 (SVT-AV1 2.3, as bundled) replaced VP9 crf 32 / cpu-used 2
    // after a comparison on 11 four-second clips from six real movies (1080p, 4K and 8K VR):
    // preset 6 crf 34 came out 26% smaller at a slightly higher VMAF (96.0 vs 95.7, no clip more
    // than 0.6 lower), and faster to encode, for ~125 MB more peak memory. crf 36 or preset 8 lost
    // more than 0.5 VMAF on about half the clips. The source frame rate (not the WebP's 10 fps)
    // made it ~209 KB instead of ~119 KB on ~30 fps clips; -fpsmax caps it at 60, since SVT-AV1
    // rejects anything above 240 fps (a 300 fps source failed outright, where libvpx encoded it) and a
    // hover preview gains nothing past 60. ClipMediaGenerator.PreviewCodec marks
    // previews made with this codec; bump it when the codec changes so old ones are regenerated.
    public static List<string> BuildPreviewVideoArguments(string inputPath, double seconds, double durationSeconds, EyeCrop crop, string outputPath) =>
    [
        "-hide_banner", "-nostdin", "-y",
        "-ss", FormatSeconds(seconds), "-t", FormatSeconds(durationSeconds), "-i", inputPath,
        "-an", "-sn", "-dn",
        "-vf", SceneVideoFilter(crop, bt709: true),
        "-fpsmax", "60",
        "-c:v", "libsvtav1", "-crf", "34", "-preset", "6",
        "-pix_fmt", "yuv420p", "-f", "webm",
        outputPath,
    ];

    // Still settings chosen from the encoder comparison on (compression_level 6 is worth
    // it on a single still).
    private static string SceneVideoFilter(EyeCrop crop, bool bt709 = false)
    {
        var filters = new List<string>();
        if (CropFilter(crop) is { } cropFilter) filters.Add(cropFilter);
        // A half-size eye gets its own shape back.
        var width = crop switch
        {
            EyeCrop.LeftHalfWidth => "trunc(360*iw/ih)*2",
            EyeCrop.TopHalfHeight => "trunc(90*iw/ih)*2",
            _ => "-2",
        };
        filters.Add($"scale={width}:360:{(bt709 ? VideoScaleOptions : WebpScaleOptions)}");
        // Else scale records the old shape for the player to restore.
        if (width != "-2") filters.Add("setsar=1");
        if (bt709) filters.Add(Bt709Tags);
        return string.Join(',', filters);
    }

    private static string? CropFilter(EyeCrop crop) => crop switch
    {
        EyeCrop.Left or EyeCrop.LeftHalfWidth => "crop=iw/2:ih:0:0",
        EyeCrop.Top or EyeCrop.TopHalfHeight => "crop=iw:ih/2:0:0",
        _ => null,
    };

    private static string FormatSeconds(double seconds) =>
        Math.Max(seconds, 0).ToString("0.###", CultureInfo.InvariantCulture);

    private async Task<FfmpegRunResult> RunAsync(string operation, string inputPath, string outputPath, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        if (binaryResolver.FfmpegPath is not { } ffmpegPath)
        {
            return FfmpegRunResult.Failed("ffmpeg is not available.");
        }

        // Only stills and hover previews come through here: the short lane. No input duration is known, so they add no media seconds,
        // and they read only a few MB of a large file, so they declare no inputs for the input-bytes counter either.
        return await RunInstrumentedAsync(operation, shortGate, TimeSpan.Zero, new RunIo([], outputPath), ct, scope => RunCoreAsync(scope, ffmpegPath, arguments, scope.Token), r => r.Success, timeouts.Short, inputPath, TimedOutResult);
    }

    private static FfmpegRunResult TimedOutResult() => FfmpegRunResult.Failed("ffmpeg timed out and was killed.");

    private static async Task<FfmpegRunResult> RunCoreAsync(FfmpegRunScope scope, string ffmpegPath, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        // Nothing reads progress here, only the final error line: keep stderr to errors so it stays small.
        using var process = new Process { StartInfo = CreateStartInfo(ffmpegPath, ["-loglevel", "error", "-nostats", .. arguments]) };
        scope.StartAtLowPriority(process);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        await WaitForExitOrKillAsync(scope, process, ct);

        var stderr = await stderrTask;
        scope.Observe(stderr);
        return process.ExitCode == 0
            ? FfmpegRunResult.Ok()
            : FfmpegRunResult.Failed($"ffmpeg exited with code {process.ExitCode}: {LastLine(stderr)}");
    }

    /// <summary>The files a run reads and writes, for the byte counters: <see cref="InputPaths"/>, plus the output file or the
    /// directory the run fills (trickplay writes N.webp sheets into a fresh staging directory).</summary>
    /// Only whole-file operations declare inputs: a probe reads headers, a still, preview or highlight clip a few MB, so they declare none
    /// and add nothing to the input-bytes counter.
    private sealed record RunIo(IReadOnlyList<string> InputPaths, string? OutputFile = null, string? OutputDirectory = null)
    {
        public static RunIo None { get; } = new([]);
    }

    /// <summary>Runs <paramref name="body"/> (one process lifecycle) inside <paramref name="gate"/>'s slot, if any, and records
    /// its metrics: time queued on the gate, the run's duration from slot acquired to finished (queue time excluded),
    /// and its outcome (success per <paramref name="succeeded"/>, cancelled on cancellation, otherwise failed). A failed run
    /// also counts its failure reason, as bucketed by the <see cref="FfmpegRunScope"/> from the stderr the body observed.
    /// <paramref name="inputDuration"/> is the media the run covers; it is added to the input-media-seconds counter on
    /// success only, and not at all when zero (unknown), and divided by the run's wall time for the speed-ratio histogram.
    /// On success rather than incrementally from progress: progress is only parsed when a caller asks for it, and a failed
    /// or cancelled run would otherwise count media it never finished. Input and output bytes are also measured on success
    /// only (best effort: a missing or unreadable file adds nothing and never fails the run).</summary>
    private async Task<T> RunInstrumentedAsync<T>(string operation, FfmpegGate? gate, TimeSpan inputDuration, RunIo io, CancellationToken ct, Func<FfmpegRunScope, Task<T>> body, Func<T, bool> succeeded, TimeSpan? timeout = null, string? subject = null, Func<T>? onTimeout = null)
    {
        var gateName = gate?.Name ?? FfmpegGate.UngatedName;
        // One span per run; the wait for a gate slot is its own child, so queueing behind other ffmpeg work
        // shows apart from the run itself.
        using var activity = JavbuddyTracing.Source.StartActivity($"ffmpeg {operation}");
        activity?.SetTag("javbuddy.ffmpeg.operation", operation);
        activity?.SetTag("javbuddy.ffmpeg.gate", gateName);
        IDisposable? slot = null;
        var waited = Stopwatch.StartNew();
        if (gate is not null)
        {
            metrics.FfmpegWaitStarted(gateName);
            try
            {
                slot = gate.TryEnter();
                if (slot is null)
                {
                    // Only an actual wait gets a span: queueing behind other ffmpeg work is a distinct cause of a slow run.
                    using var waitActivity = JavbuddyTracing.Source.StartActivity("ffmpeg gate wait");
                    slot = await gate.EnterAsync(ct);
                }
            }
            catch (OperationCanceledException)
            {
                activity.SetOutcome("cancelled");
                throw;
            }
            finally
            {
                metrics.FfmpegWaitEnded(gateName);
            }
        }

        using (slot)
        {
            // Inside the using so nothing between taking the slot and disposing it can leak it.
            if (gate is not null) metrics.FfmpegGateWaitSeconds.Record(waited.Elapsed.TotalSeconds, new KeyValuePair<string, object?>("gate", gateName));
            var outcome = MetricOutcome.Failed;
            var scope = new FfmpegRunScope(operation, metrics);
            // The deadline covers the run itself, not the wait for a gate slot. A hung decode (stale network mount, a spinning file)
            // would otherwise hold its slot until shutdown; cancelling the linked token makes the body kill the process tree.
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (timeout is { } limit && onTimeout is not null) timeoutCts.CancelAfter(limit);
            scope.Token = timeoutCts.Token;
            var ran = Stopwatch.StartNew();
            metrics.FfmpegProcessStarted(gateName);
            try
            {
                var result = await body(scope);
                if (succeeded(result)) outcome = MetricOutcome.Succeeded;
                return result;
            }
            catch (OperationCanceledException) when (onTimeout is not null && timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                // Our deadline, not the caller's cancellation: a failed run, so the caller sees a failure rather than a shutdown.
                scope.MarkTimedOut();
                logger.LogWarning("{Operation} timed out after {Timeout} and was killed: {Path}", operation, timeout, subject);
                return onTimeout();
            }
            catch (OperationCanceledException)
            {
                outcome = MetricOutcome.Cancelled;
                throw;
            }
            finally
            {
                var elapsedSeconds = ran.Elapsed.TotalSeconds;
                // Trace attributes keep their own words (success, failure, cancelled), which every other span uses too.
                activity.SetOutcome(
                    outcome switch { MetricOutcome.Succeeded => "success", MetricOutcome.Cancelled => "cancelled", _ => "failure" },
                    errorType: outcome == MetricOutcome.Failed ? scope.FailureReason : null);
                metrics.FfmpegProcessEnded(gateName);
                var operationTag = new KeyValuePair<string, object?>("operation", operation);
                metrics.RecordFfmpegRun(operation, outcome);
                metrics.FfmpegDurationSeconds.Record(elapsedSeconds, operationTag);
                if (outcome == MetricOutcome.Failed)
                    metrics.FfmpegFailures.Add(1, operationTag, new KeyValuePair<string, object?>("reason", scope.FailureReason));
                if (outcome == MetricOutcome.Succeeded)
                {
                    if (inputDuration > TimeSpan.Zero)
                    {
                        metrics.FfmpegInputMediaSeconds.Add(inputDuration.TotalSeconds, operationTag);
                        if (elapsedSeconds > 0) metrics.FfmpegSpeedRatio.Record(inputDuration.TotalSeconds / elapsedSeconds, operationTag);
                    }
                    RecordBytes(metrics.FfmpegInputBytes, operationTag, io.InputPaths.Sum(FileLengthOrZero));
                    RecordBytes(metrics.FfmpegOutputBytes, operationTag, io.OutputFile is null ? 0 : FileLengthOrZero(io.OutputFile));
                    RecordBytes(metrics.FfmpegOutputBytes, operationTag, io.OutputDirectory is null ? 0 : DirectoryBytesOrZero(io.OutputDirectory));
                }
            }
        }
    }

    private static void RecordBytes(System.Diagnostics.Metrics.Counter<long> counter, KeyValuePair<string, object?> operationTag, long bytes)
    {
        if (bytes > 0) counter.Add(bytes, operationTag);
    }

    private static long FileLengthOrZero(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.Length : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return 0;
        }
    }

    private static long DirectoryBytesOrZero(string directory)
    {
        try
        {
            return new DirectoryInfo(directory).EnumerateFiles().Sum(f => f.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return 0;
        }
    }

    private static string LastLine(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? string.Empty;

    /// <summary>ffmpeg arguments for the dts2pts repair remux. -map 0 keeps every
    /// stream: ffmpeg's default selection keeps only one video/audio/subtitle stream, which would
    /// silently drop extra audio tracks and subtitles from a "lossless" repair. -map -0:d? then
    /// drops data streams, the same as the chapter remux: MP4 files can carry RTP hint tracks,
    /// which the MP4 muxer can't write, failing the whole repair. dts2pts only takes H.264/HEVC and
    /// ffmpeg exits with an error when it is set on a PNG or JPEG cover, so it is set on each real video
    /// stream by position. -bsf:V doesn't leave covers out (checked with ffmpeg 6.1 and 9.1), and
    /// -bsf:v:0 can be the cover.</summary>
    public static List<string> BuildDts2PtsRemuxArguments(string inputPath, FfprobeMediaInfo inputInfo, string outputPath)
    {
        var arguments = new List<string>
        {
            "-hide_banner", "-nostdin", "-y",
            "-fflags", "+genpts",
            "-i", inputPath,
            "-map", "0", "-map", "-0:d?",
            "-c", "copy",
        };
        foreach (var position in Enumerable.Range(0, inputInfo.VideoStreamCount).Except(inputInfo.CoverStreamPositions))
        {
            arguments.AddRange([string.Create(CultureInfo.InvariantCulture, $"-bsf:v:{position}"), "dts2pts"]);
        }
        arguments.AddRange(["-avoid_negative_ts", "make_zero"]);
        if (SceneChapterPlan.IsMp4Family(outputPath))
        {
            arguments.AddRange(["-movflags", "+faststart"]);
        }
        arguments.AddRange([.. KeepSideDataArguments(outputPath), outputPath]);
        return arguments;
    }

    public async Task<FfmpegRunResult> RemuxDts2PtsAsync(string inputPath, FfprobeMediaInfo inputInfo, string outputPath, TimeSpan totalDuration, IProgress<FfmpegProgress>? progress, CancellationToken ct = default)
    {
        if (binaryResolver.FfmpegPath is not { } ffmpegPath)
        {
            return FfmpegRunResult.Failed("ffmpeg is not available.");
        }

        if (inputInfo.VideoStreamCount <= inputInfo.CoverStreamPositions.Count)
        {
            return FfmpegRunResult.Failed("The file has no video stream to repair.");
        }

        // Deliberately not gated: a repair is user-initiated and shouldn't queue behind hours of background trickplay or scene detection.
        return await RunInstrumentedAsync("remux_dts2pts", null, totalDuration, new RunIo([inputPath], outputPath), ct, scope => RemuxDts2PtsCoreAsync(scope, ffmpegPath, inputPath, inputInfo, outputPath, totalDuration, progress, ct), r => r.Success);
    }

    private async Task<FfmpegRunResult> RemuxDts2PtsCoreAsync(FfmpegRunScope scope, string ffmpegPath, string inputPath, FfprobeMediaInfo inputInfo, string outputPath, TimeSpan totalDuration, IProgress<FfmpegProgress>? progress, CancellationToken ct)
    {
        var result = await RunWithProgressAsync(scope, ffmpegPath, BuildDts2PtsRemuxArguments(inputPath, inputInfo, outputPath), totalDuration, progress, ct, CopyProgressParser());
        if (result.Success) progress?.Report(Copied(totalDuration));
        return result;
    }

    /// <summary>What every ffmpeg and ffprobe process starts with. stderr is always redirected, so the caller has to read it.</summary>
    private static ProcessStartInfo CreateStartInfo(string binaryPath, IEnumerable<string> arguments, bool readStdout = false)
    {
        var startInfo = new ProcessStartInfo(binaryPath)
        {
            RedirectStandardOutput = readStdout,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
        return startInfo;
    }

    /// <summary>Waits for the process to exit; when <paramref name="ct"/> is cancelled first, kills it and rethrows.</summary>
    private static async Task WaitForExitOrKillAsync(FfmpegRunScope scope, Process process, CancellationToken ct)
    {
        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            scope.Kill(process);
            throw;
        }
    }

    /// <summary>Runs one ffmpeg process from start to exit, reporting the progress <paramref name="parseLine"/> (by default
    /// <see cref="ParseProgressLine"/>) finds in its stderr. <paramref name="activity"/> ends the message of a failed run, after
    /// the exit code.</summary>
    private async Task<FfmpegRunResult> RunWithProgressAsync(FfmpegRunScope scope, string ffmpegPath, IEnumerable<string> arguments, TimeSpan totalDuration, IProgress<FfmpegProgress>? progress, CancellationToken ct,
        Func<string, TimeSpan, FfmpegProgress?>? parseLine = null, string activity = "")
    {
        using var process = new Process { StartInfo = CreateStartInfo(ffmpegPath, arguments) };
        scope.StartAtLowPriority(process);
        var stderrTask = ReadStderrForProgressAsync(scope, process, totalDuration, progress, ct, parseLine);
        await WaitForExitOrKillAsync(scope, process, ct);
        await stderrTask;

        return process.ExitCode == 0
            ? FfmpegRunResult.Ok()
            : FfmpegRunResult.Failed($"ffmpeg exited with code {process.ExitCode}{activity}.");
    }

    private async Task ReadStderrForProgressAsync(FfmpegRunScope scope, Process process, TimeSpan totalDuration, IProgress<FfmpegProgress>? progress, CancellationToken ct,
        Func<string, TimeSpan, FfmpegProgress?>? parseLine = null)
    {
        parseLine ??= ParseProgressLine;
        var reporting = progress is not null && totalDuration > TimeSpan.Zero;
        string? line;
        while ((line = await process.StandardError.ReadLineAsync(ct)) is not null)
        {
            scope.Observe(line);
            if (!reporting) continue;
            try
            {
                if (parseLine(line, totalDuration) is { } parsed) progress!.Report(parsed);
            }
            catch (Exception ex)
            {
                // Keep reading: ffmpeg blocks for good once the unread stderr pipe is full.
                reporting = false;
                logger.LogWarning(ex, "Reporting ffmpeg progress failed; the run continues without progress updates.");
            }
        }
    }

    /// <summary>Parses one line of ffmpeg's stderr progress output (e.g. "frame=123 ... time=00:01:02.34
    /// bitrate=...") into a percent-complete against the known total duration. Public and static for
    /// direct unit testing against real captured ffmpeg stderr lines. Returns null if the line has no
    /// time= field.</summary>
    public static FfmpegProgress? ParseProgressLine(string line, TimeSpan totalDuration)
    {
        var match = TimeProgressPattern().Match(line);
        if (!match.Success) return null;

        var elapsed = new TimeSpan(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), 0)
            + TimeSpan.FromSeconds(double.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture));
        var percent = totalDuration > TimeSpan.Zero
            ? Math.Clamp(elapsed.TotalSeconds / totalDuration.TotalSeconds * 100.0, 0, 100)
            : 0;
        return new FfmpegProgress(percent, elapsed);
    }

    private static double? ParseFrameRate(string? rFrameRate)
    {
        if (string.IsNullOrEmpty(rFrameRate)) return null;
        var parts = rFrameRate.Split('/');
        if (parts.Length != 2) return null;
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num)) return null;
        if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var den) || den == 0) return null;
        return num / den;
    }

    private sealed class FfprobeOutput
    {
        public FfprobeFormat? Format { get; set; }
        public List<FfprobeStream>? Streams { get; set; }
        public List<FfprobeChapter>? Chapters { get; set; }
        public List<FfprobePacket>? Packets { get; set; }
        public List<FfprobeFrame>? Frames { get; set; }
    }

    private sealed class FfprobeFrame
    {
        [JsonPropertyName("pts_time")]
        public string? PtsTime { get; set; }
    }

    private sealed class FfprobePacket
    {
        [JsonPropertyName("codec_type")]
        public string? CodecType { get; set; }

        [JsonPropertyName("pts_time")]
        public string? PtsTime { get; set; }

        public string? Flags { get; set; }
    }

    private sealed class FfprobeChapter
    {
        [JsonPropertyName("start_time")]
        public string? StartTime { get; set; }

        [JsonPropertyName("end_time")]
        public string? EndTime { get; set; }

        public Dictionary<string, string>? Tags { get; set; }
    }

    private sealed class FfprobeFormat
    {
        [JsonPropertyName("start_time")]
        public string? StartTime { get; set; }

        public string? Duration { get; set; }
    }

    private sealed class FfprobeSideData
    {
        [JsonPropertyName("side_data_type")]
        public string? Type { get; set; }

        // Strings for the entries this is about; other kinds of side data may use the same names for something else.
        [JsonPropertyName("type")]
        public JsonElement? StereoType { get; set; }

        public JsonElement? Projection { get; set; }

        public string? Detail => new[] { StereoType, Projection }
            .Where(v => v is { ValueKind: JsonValueKind.String }).Select(v => v!.Value.GetString()).FirstOrDefault();
    }

    private sealed class FfprobeStream
    {
        public int Index { get; set; }

        [JsonPropertyName("side_data_list")]
        public List<FfprobeSideData>? SideData { get; set; }

        [JsonPropertyName("codec_type")]
        public string? CodecType { get; set; }

        [JsonPropertyName("codec_name")]
        public string? CodecName { get; set; }

        public int? Width { get; set; }
        public int? Height { get; set; }

        [JsonPropertyName("r_frame_rate")]
        public string? RFrameRate { get; set; }

        [JsonPropertyName("channels")]
        public int? Channels { get; set; }

        [JsonPropertyName("start_time")]
        public string? StartTime { get; set; }

        public string? Duration { get; set; }

        public FfprobeDisposition? Disposition { get; set; }

        public Dictionary<string, string>? Tags { get; set; }
    }

    private sealed class FfprobeDisposition
    {
        [JsonPropertyName("attached_pic")]
        public int? AttachedPic { get; set; }
    }
}
