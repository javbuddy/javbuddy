using Javbuddy.Models;
using Javbuddy.Services.Statistics;
using Javbuddy.Services.Statistics.Wrapped;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Playbacks for the yearly recap, without a database.</summary>
internal static class WrappedSamples
{
    public const int Year = 2025;

    private static int nextId;

    public static DateTime At(int month, int day, int hour = 20, int minute = 0, int year = Year) => new(year, month, day, hour, minute, 0);

    /// <summary>An hour of a movie, which counts as a play.</summary>
    public static WrappedPlayback Play(string code, DateTime at, double seconds = 3600, int[]? actors = null, int[]? tags = null) =>
        new(Interlocked.Increment(ref nextId), 1, code, PlaybackKind.Movie, null, at, seconds, 7200, true, false, null, null, null, null, null, (actors ?? []).ToHashSet(), (tags ?? []).ToHashSet());

    public static WrappedPlayback Clip(string code, DateTime at, int clip = 1, double seconds = 60, PlaybackKind kind = PlaybackKind.Scene, int[]? actors = null) =>
        Play(code, at, seconds, actors) with { Kind = kind, Clip = new ClipReference(kind, clip), IsPlay = false, IsClipPlay = true };

    /// <summary>Those of <see cref="Year"/> and what was before it, with actors 1 to 30 and the tags 1 to 9.</summary>
    public static WrappedInput Input(IEnumerable<WrappedPlayback> playbacks, DateTime? end = null)
    {
        var all = playbacks.OrderBy(p => p.StartedAt).ToList();
        return new WrappedInput(
            Year, end ?? new DateTime(Year + 1, 1, 1),
            [.. all.Where(p => p.StartedAt.Year == Year)], [.. all.Where(p => p.StartedAt.Year < Year)],
            Enumerable.Range(1, 30).ToDictionary(i => i, i => new ActorStat(i, $"Actor {i}", null, 0)),
            Enumerable.Range(1, 9).ToDictionary(i => i, i => $"Tag {i}"));
    }

    /// <summary>One play a day from 1 January on, each of another movie.</summary>
    public static IEnumerable<WrappedPlayback> Daily(int days, Func<int, WrappedPlayback>? play = null) =>
        Enumerable.Range(0, days).Select(i => play?.Invoke(i) ?? Play($"AAA-{i:000}", At(1, 1).AddDays(i)));

    /// <summary>A recap with only the cards that every year has.</summary>
    public static WrappedYear Recap(int year = Year) => new(
        year, null, null, [], new WrappedTime(7200, 0, 2, 0, 3600, null, []), null, null, null, null, null, null, null, null, null, null, null, null);

    public static WrappedTogether Together(string who, params string[] codes) =>
        new(who, codes.Length, 3600, [.. codes.Select(c => new WrappedMovie(c, false))]);
}
