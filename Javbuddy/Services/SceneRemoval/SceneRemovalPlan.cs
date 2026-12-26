using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Scenes;

namespace Javbuddy.Services.SceneRemoval;

/// <summary>One stretch of a movie the user can remove: a scene, or footage no scene covers.</summary>
public sealed record SceneRemovalPart(int? SceneId, string Title, double StartSeconds, double EndSeconds)
{
    public bool IsGap => SceneId is null;

    public double LengthSeconds => EndSeconds - StartSeconds;
}

/// <summary>A stretch the user asked to remove, in the original file's time.</summary>
public sealed record RemovalRange(double StartSeconds, double EndSeconds);

/// <summary>One removal as it is really cut. <see cref="Requested"/> is what the user picked; the file loses
/// <see cref="CutStartSeconds"/> to <see cref="CutEndSeconds"/>, which lies inside it apart from a few frames at the start:
/// a lossless cut can only resume on a keyframe, so the last seconds of the requested stretch stay.</summary>
public sealed record SceneCut(RemovalRange Requested, double CutStartSeconds, double CutEndSeconds)
{
    public double LengthSeconds => CutEndSeconds - CutStartSeconds;
}

/// <summary>Pure rules for removing scenes: which parts a movie has, where a lossless cut can go, and
/// where a time in the original ends up in the shortened file.</summary>
public static class SceneRemovalPlan
{
    /// <summary>Footage outside scenes shorter than this isn't offered: a cut leaves up to a keyframe interval behind,
    /// which would otherwise come back as a part that can't be removed.</summary>
    public const double MinGapSeconds = 10;

    /// <summary>How long before the kept footage a cut resumes at the latest. The first frames after a cut in an
    /// open-GOP H.264 file can be damaged (up to 0.4 s measured), and this keeps them out of what the user keeps.</summary>
    public const double ResumeMarginSeconds = 1;

    /// <summary>A cut that would remove less than this isn't worth a rewrite.</summary>
    public const double MinCutSeconds = 1;

    private const double SameTimeSeconds = 0.01;

    /// <summary>The movie's scenes and the longer gaps around them, in order.</summary>
    public static IReadOnlyList<SceneRemovalPart> Parts(IReadOnlyList<ResolvedScene> scenes, double durationSeconds)
    {
        var parts = new List<SceneRemovalPart>();
        var cursor = 0.0;
        foreach (var resolved in scenes.OrderBy(s => s.Scene.StartSeconds))
        {
            var start = Math.Clamp(resolved.Scene.StartSeconds, cursor, durationSeconds);
            var end = Math.Min(resolved.EffectiveEndSeconds ?? durationSeconds, durationSeconds);
            if (end <= start) continue;
            AddGap(parts, cursor, start);
            parts.Add(new SceneRemovalPart(resolved.Scene.Id, resolved.DisplayTitle, start, end));
            cursor = end;
        }
        AddGap(parts, cursor, durationSeconds);
        return parts;
    }

    private static void AddGap(List<SceneRemovalPart> parts, double start, double end)
    {
        if (end - start >= MinGapSeconds) parts.Add(new SceneRemovalPart(null, "No scene", start, end));
    }

    /// <summary>The selected parts as ranges to remove. Selected neighbours are joined, and footage too short to be a part
    /// (between two of them, or at either end of the file) is taken along; a part that wasn't selected never is, however
    /// short.</summary>
    /// <param name="parts">All of the movie's parts, in order.</param>
    public static IReadOnlyList<RemovalRange> Ranges(IReadOnlyList<SceneRemovalPart> parts, IReadOnlyCollection<SceneRemovalPart> selected, double durationSeconds)
    {
        var ranges = new List<RemovalRange>();
        var previousSelected = false;
        for (var i = 0; i < parts.Count; i++)
        {
            var isSelected = selected.Any(s => Same(s, parts[i]));
            if (isSelected)
            {
                // Anything longer than a sliver would be a part of its own, so there is none before the first or after the last.
                var start = i == 0 ? 0 : parts[i].StartSeconds;
                var end = i == parts.Count - 1 ? durationSeconds : parts[i].EndSeconds;
                if (previousSelected) ranges[^1] = ranges[^1] with { EndSeconds = end };
                else ranges.Add(new RemovalRange(start, end));
            }
            previousSelected = isSelected;
        }
        return ranges;
    }

    /// <summary>Whether every one of <paramref name="selected"/> is still a part of the movie, unchanged.</summary>
    public static bool StillThere(IReadOnlyList<SceneRemovalPart> selected, IReadOnlyList<SceneRemovalPart> parts) =>
        selected.All(s => parts.Any(p => Same(s, p)));

    private static bool Same(SceneRemovalPart a, SceneRemovalPart b) =>
        a.SceneId == b.SceneId
        && Math.Abs(a.StartSeconds - b.StartSeconds) <= SameTimeSeconds
        && Math.Abs(a.EndSeconds - b.EndSeconds) <= SameTimeSeconds;

    /// <summary>The first moment at or after <paramref name="seconds"/> where the video can stop without breaking a frame
    /// before it: every packet up to there (in file order) is shown before every packet after it. Frames are stored out
    /// of display order, so stopping anywhere else drops a frame that kept ones are built from. Null when there is none
    /// in <paramref name="packets"/>, which must start at a keyframe before <paramref name="seconds"/>.</summary>
    public static double? StopAt(IReadOnlyList<VideoPacket> packets, double seconds)
    {
        // The last packets can't be judged: one that is shown earlier may follow the window.
        const double unjudgedSeconds = 0.5;
        if (packets.Count == 0) return null;
        var windowEnd = packets.Max(p => p.PtsSeconds);

        var earliestFromHere = new double[packets.Count + 1];
        earliestFromHere[^1] = double.PositiveInfinity;
        for (var i = packets.Count - 1; i >= 0; i--)
        {
            earliestFromHere[i] = Math.Min(earliestFromHere[i + 1], packets[i].PtsSeconds);
        }

        var latestBefore = double.NegativeInfinity;
        for (var i = 0; i < packets.Count; i++)
        {
            var candidate = earliestFromHere[i];
            if (candidate > latestBefore && candidate >= seconds - 0.0005 && candidate <= windowEnd - unjudgedSeconds) return candidate;
            latestBefore = Math.Max(latestBefore, packets[i].PtsSeconds);
        }
        return null;
    }

    /// <summary>The last keyframe that starts at or before <paramref name="seconds"/>.</summary>
    public static double? ResumeAt(IReadOnlyList<VideoPacket> packets, double seconds) =>
        packets.Where(p => p.IsKeyframe && p.PtsSeconds <= seconds).Select(p => (double?)p.PtsSeconds).Max();

    /// <summary>The stretches of the original that stay, in order.</summary>
    public static IReadOnlyList<RemovalRange> Kept(IReadOnlyList<SceneCut> cuts, double durationSeconds)
    {
        var kept = new List<RemovalRange>();
        var cursor = 0.0;
        foreach (var cut in cuts)
        {
            if (cut.CutStartSeconds > cursor) kept.Add(new RemovalRange(cursor, cut.CutStartSeconds));
            cursor = cut.CutEndSeconds;
        }
        if (cursor < durationSeconds) kept.Add(new RemovalRange(cursor, durationSeconds));
        return kept;
    }

    /// <summary>How much of what the cuts take out is in the movie's scenes, not in the footage around them.</summary>
    public static double SceneSeconds(IReadOnlyList<SceneCut> cuts, IReadOnlyList<SceneRemovalPart> parts) =>
        cuts.Sum(c => parts.Where(p => !p.IsGap).Sum(p =>
            Math.Max(Math.Min(p.EndSeconds, c.CutEndSeconds) - Math.Max(p.StartSeconds, c.CutStartSeconds), 0)));

    /// <summary>Where the kept stretches meet, in the new file's time.</summary>
    public static IReadOnlyList<double> Joins(IReadOnlyList<RemovalRange> kept)
    {
        var joins = new List<double>();
        var at = 0.0;
        foreach (var range in kept.Take(kept.Count - 1))
        {
            at += range.EndSeconds - range.StartSeconds;
            joins.Add(at);
        }
        return joins;
    }

    /// <summary>Where a moment of the original is in the new file; a removed one maps to the join.</summary>
    public static double Shift(IReadOnlyList<SceneCut> cuts, double seconds) =>
        seconds - cuts.Sum(c => Math.Clamp(seconds - c.CutStartSeconds, 0, c.LengthSeconds));

    /// <summary>What is left of a clip once the requested stretches are gone, in the original's time; null when nothing
    /// is. A clip around a removed stretch keeps both its ends.</summary>
    public static RemovalRange? Trim(IReadOnlyList<SceneCut> cuts, double startSeconds, double endSeconds)
    {
        foreach (var range in cuts.Select(c => c.Requested))
        {
            if (startSeconds >= range.StartSeconds - SameTimeSeconds && startSeconds < range.EndSeconds) startSeconds = range.EndSeconds;
        }
        foreach (var range in cuts.Select(c => c.Requested).Reverse())
        {
            if (endSeconds > range.StartSeconds && endSeconds <= range.EndSeconds + SameTimeSeconds) endSeconds = range.StartSeconds;
        }
        return endSeconds - startSeconds > SameTimeSeconds ? new RemovalRange(startSeconds, endSeconds) : null;
    }

    public static bool IsRemoved(IReadOnlyList<SceneCut> cuts, double seconds) =>
        cuts.Any(c => seconds >= c.Requested.StartSeconds && seconds < c.Requested.EndSeconds);

    /// <summary>The file's own chapters after the cut. Those that were wholly removed go; the seconds a cut leaves behind
    /// belong to the chapter before it (or the one after, at the start of the file).</summary>
    public static IReadOnlyList<PlannedChapter> Chapters(IReadOnlyList<FfprobeChapterInfo> chapters, IReadOnlyList<SceneCut> cuts)
    {
        var result = new List<PlannedChapter>();
        foreach (var chapter in chapters.OrderBy(c => c.StartSeconds))
        {
            if (Trim(cuts, chapter.StartSeconds, chapter.EndSeconds) is not { } left) continue;
            var (start, end) = (Shift(cuts, left.StartSeconds), Shift(cuts, left.EndSeconds));
            if (result.Count == 0 && cuts.Any(c => c.CutStartSeconds <= 0)) start = 0;
            if (result.Count > 0 && cuts.Any(c => Shift(cuts, c.CutStartSeconds) is var join && join >= result[^1].EndSeconds - SameTimeSeconds && join <= start))
            {
                result[^1] = result[^1] with { EndSeconds = start };
            }
            result.Add(new PlannedChapter(start, end, chapter.Title));
        }
        return result;
    }
}
