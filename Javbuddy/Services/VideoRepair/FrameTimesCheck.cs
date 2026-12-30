using Javbuddy.Services.Ffmpeg;

namespace Javbuddy.Services.VideoRepair;

/// <summary>Tells whether a video has lost the times its frames are shown at, which is what Repair Video restores. Such a file
/// has the times in the order the frames are stored, though B-frames are shown in another one. Times that are wrong in any other way (scrambled ones, say) aren't noticed.</summary>
public static class FrameTimesCheck
{
    /// <summary>How often the times of the frames shown in one sample must step back for the file to count as broken.
    /// Broken ones do it at every few frames; a single step can be a spot where a healthy file was joined.</summary>
    public const int BrokenStepsBack = 3;

    // Not the very start: ffprobe reads nothing there in some of these files.
    private static readonly double[] Positions = [0.1, 0.35, 0.6, 0.85];

    private const double TimestampsSeconds = 4;

    // Counted in frames, since a second of a video with few of them holds too few steps back: a file has at least one for
    // every 17 frames, as encoders put at most 16 B-frames in a row.
    private const int DecodedFrames = 60;
    private const double MaxDecodedSeconds = 20;

    /// <summary>Goes by a few samples, so damage between them is missed. Null when none could be read. Takes seconds on a large
    /// file: for a background job, not for opening a dialog.</summary>
    public static async Task<bool?> IsBrokenAsync(IFfmpegClient ffmpegClient, string path, FfprobeMediaInfo info, CancellationToken ct)
    {
        var duration = info.MediaSeconds ?? info.DurationSeconds;
        bool? broken = null;
        foreach (var position in Positions)
        {
            var from = duration * position;
            var packets = await ffmpegClient.ProbeVideoPacketsAsync(path, info, from, from + TimestampsSeconds, ct);
            if (packets is not { Count: > 0 }) continue;

            // Cheap, and enough for most files: times that go back and forth are those of B-frames in order.
            double[] times = [.. packets.Select(p => p.PtsSeconds)];
            if (StepsBack(times) == 0)
            {
                // Also normal for a video without B-frames, so only decoding it tells.
                var seconds = Math.Min(DecodedFrames * (times[^1] - times[0]) / times.Length, MaxDecodedSeconds);
                var shown = await ffmpegClient.ProbeShownFrameTimesAsync(path, info, from, from + Math.Max(seconds, 1), ct);
                if (shown is not { Count: > 0 }) continue;
                if (StepsBack(shown) >= BrokenStepsBack) return true;
            }
            broken = false;
        }
        return broken;
    }

    /// <summary>How many of the times are earlier than the one before them.</summary>
    public static int StepsBack(IReadOnlyList<double> times) => times.Zip(times.Skip(1)).Count(t => t.Second < t.First);
}
