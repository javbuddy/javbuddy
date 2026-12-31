using System.Globalization;

namespace Javbuddy.Services.Statistics.Wrapped;

/// <summary>What kind of viewer the year makes: the one whose limit is exceeded most, or an all-rounder.</summary>
public static class ViewerTypes
{
    private const int MovieCount = 5;
    private const int OtherCount = 3;

    // How much of its limit another type has to reach to be worth telling.
    private const double Close = 0.5;

    public static WrappedViewer? Of(WrappedInput input, IReadOnlyList<WrappedRhythm.Session> sessions)
    {
        if (Rank(input, sessions) is not { } ranked) return null;
        var main = MainOf(ranked);
        return new WrappedViewer(
            main,
            Movies(input, sessions, main.Type),
            [.. ranked.Where(t => t.Type.Type != main.Type && t.Reached >= Close).Take(OtherCount).Select(t => t.Type)],
            Before(input));
    }

    private static ViewerType? Before(WrappedInput input)
    {
        if (!input.HasPreviousYear || input.PreviousYear.ToList() is not { Count: > 0 } playbacks) return null;
        var start = input.Start.AddYears(-1);
        var before = new WrappedInput(input.Year - 1, input.Start, playbacks, [.. input.Earlier.Where(p => p.StartedAt < start)], input.Actors, input.Tags);
        return Rank(before, WrappedRhythm.Sessions(playbacks)) is { } ranked ? MainOf(ranked).Type : null;
    }

    private static WrappedViewerType MainOf(IReadOnlyList<(WrappedViewerType Type, double Reached)> ranked) =>
        ranked[0].Reached < 1 ? new WrappedViewerType(ViewerType.AllRounder, 0) : ranked[0].Type;

    /// <summary>All but the all-rounder with how much of its limit each reached, most first. Null with too few plays to tell.</summary>
    private static List<(WrappedViewerType Type, double Reached)>? Rank(WrappedInput input, IReadOnlyList<WrappedRhythm.Session> sessions)
    {
        var plays = input.Playbacks.Where(p => p.IsPlay).ToList();
        if (plays.Count + input.Playbacks.Count(p => p.IsClipPlay) < WrappedLimits.PlaysForType) return null;

        var first = plays.Count == 0 ? 0 : (double)FirstPlays(input).Count / plays.Count;
        var fan = Fan(input);
        var average = input.Seconds / sessions.Count;

        // Too few movie plays say nothing about how often one is seen again.
        var enoughPlays = plays.Count >= WrappedLimits.PlaysForType / 2;
        (ViewerType Type, double Share, double Limit)[] types =
        [
            (ViewerType.NightOwl, WrappedRhythm.Night(WrappedRhythm.Hours(input.Playbacks)) / input.Seconds, 0.4),
            (ViewerType.Weekender, WrappedRhythm.Weekend(input.Playbacks) / input.Seconds, 0.5),
            (ViewerType.Rewatcher, enoughPlays ? 1 - first : 0, 0.4),
            // Without a history everything is a first time.
            (ViewerType.Explorer, enoughPlays && input.HasHistory ? first : 0, 0.7),
            (ViewerType.ClipLooper, input.Playbacks.Where(p => p.IsClip).Sum(p => p.Seconds) / input.Seconds, 0.4),
            (ViewerType.LoyalFan, (fan?.Value ?? 0) / input.Seconds, 0.25),
            (ViewerType.Marathoner, average, 2 * 3600),
        ];
        return [.. types
            .Select(t => (Type: new WrappedViewerType(t.Type, t.Share, t.Type == ViewerType.LoyalFan ? fan?.Name : null), Reached: t.Share / t.Limit))
            .OrderByDescending(t => t.Reached)];
    }

    private static ActorStat? Fan(WrappedInput input) => input.ActorSeconds(input.Playbacks).FirstOrDefault();

    /// <summary>The plays of movies never played before, oldest first.</summary>
    private static List<WrappedPlayback> FirstPlays(WrappedInput input)
    {
        var seen = input.Earlier.Where(p => p.IsPlay).Select(p => p.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. input.Playbacks.Where(p => p.IsPlay && seen.Add(p.Code))];
    }

    private static IReadOnlyList<WrappedViewerMovie> Movies(WrappedInput input, IReadOnlyList<WrappedRhythm.Session> sessions, ViewerType type)
    {
        var all = input.Playbacks;
        switch (type)
        {
            case ViewerType.NightOwl:
                return Most(all.Where(p => InTheNight(p) > 0), m => m.Sum(InTheNight), m => m.MaxBy(p => p.Seconds)!.StartedAt.ToString("HH:mm", CultureInfo.InvariantCulture));
            case ViewerType.Weekender:
                return Longest(all.Where(p => p.StartedAt.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday), Time);
            case ViewerType.Rewatcher:
                return Most(all.Where(p => p.IsPlay), m => m.Count(), m => WrappedText.Count(m.Count(), "play"));
            case ViewerType.Explorer:
                var first = FirstPlays(input).ToDictionary(p => p.Code, p => p.StartedAt, StringComparer.OrdinalIgnoreCase);
                return Longest(all.Where(p => first.ContainsKey(p.Code)), m => WrappedText.Day(first[m.Key]));
            case ViewerType.ClipLooper:
                return Most(all.Where(p => p.IsClipPlay), m => m.Count(), m => WrappedText.Count(m.Count(), "play"));
            case ViewerType.LoyalFan:
                var fan = Fan(input)!.Id;
                return Longest(all.Where(p => p.Actors.Contains(fan)), Time);
            case ViewerType.Marathoner:
                var session = sessions.MaxBy(s => s.Seconds)!;
                return Longest(all.Where(p => p.StartedAt >= session.StartedAt && p.StartedAt <= session.EndedAt), Time);
            default:
                return Longest(all, Time);
        }
    }

    private static double InTheNight(WrappedPlayback playback) => WrappedRhythm.Night(WrappedRhythm.Hours([playback]));

    private static string Time(IEnumerable<WrappedPlayback> playbacks) => WrappedText.Duration(playbacks.Sum(p => p.Seconds));

    private static IReadOnlyList<WrappedViewerMovie> Longest(IEnumerable<WrappedPlayback> playbacks, Func<IGrouping<string, WrappedPlayback>, string> text) =>
        Most(playbacks, m => m.Sum(p => p.Seconds), text);

    private static IReadOnlyList<WrappedViewerMovie> Most(
        IEnumerable<WrappedPlayback> playbacks, Func<IGrouping<string, WrappedPlayback>, double> size, Func<IGrouping<string, WrappedPlayback>, string> text) =>
        [.. WrappedInput.ByMovie(playbacks)
            .OrderByDescending(size).ThenByDescending(m => m.Sum(p => p.Seconds))
            .Take(MovieCount)
            .Select(m => new WrappedViewerMovie(WrappedInput.Movie(m), text(m)))];
}
