using System.Globalization;

namespace Javbuddy.Services.Statistics.Wrapped;

/// <summary>When it was watched: the Time, Calendar, Clock and Records cards.</summary>
public static class WrappedRhythm
{
    // A longer pause between two playbacks starts a new session.
    private static readonly TimeSpan SessionGap = TimeSpan.FromMinutes(30);

    // A night belongs to the evening it began on until this hour.
    private const int NightEnds = 6;
    private const int EveningBegins = 18;

    public sealed record Session(DateTime StartedAt, DateTime EndedAt, double Seconds);

    /// <param name="playbacks">Oldest first.</param>
    public static IReadOnlyList<Session> Sessions(IEnumerable<WrappedPlayback> playbacks)
    {
        var sessions = new List<Session>();
        WrappedPlayback? first = null, last = null;
        foreach (var playback in playbacks)
        {
            if (last is not null && playback.StartedUtc - last.EndedUtc < SessionGap)
            {
                if (playback.EndedUtc > last.EndedUtc) last = playback;
                // Two players at once don't make it longer.
                var seconds = Math.Min(sessions[^1].Seconds + playback.Seconds, (last.EndedUtc - first!.StartedUtc).TotalSeconds);
                sessions[^1] = sessions[^1] with { EndedAt = last.EndedAt, Seconds = seconds };
                continue;
            }
            first = last = playback;
            sessions.Add(new Session(playback.StartedAt, playback.EndedAt, playback.Seconds));
        }
        return sessions;
    }

    public static WrappedTime Time(WrappedInput input, IReadOnlyList<Session> sessions)
    {
        var playbacks = input.Playbacks;
        var plays = playbacks.Where(p => p.IsPlay).ToList();
        var timed = plays.Where(p => p.MovieSeconds > 0).ToList();
        var toTheEnd = timed.Count == 0 ? 0 : (double)timed.Count(p => p.Seconds >= p.MovieSeconds * 0.9) / timed.Count;
        var days = input.Seconds / 86400;
        var firstAndLast = plays.Count > 1 && !Same(plays[0].Code, plays[^1].Code)
            ? new WrappedExtra(WrappedText.Day(plays[0].StartedAt), $"first movie {plays[0].Code}, latest {plays[^1].Code} on {WrappedText.Day(plays[^1].StartedAt)}", 1)
            : null;
        return new WrappedTime(
            input.Seconds,
            playbacks.Where(p => p.IsClip).Sum(p => p.Seconds),
            plays.Count,
            playbacks.Count(p => p.IsClipPlay),
            sessions.Max(s => s.Seconds),
            Change(input),
            WrappedInput.Best(
                new WrappedExtra($"{days:0.0}\u00a0days", "without a break", days),
                timed.Count < 10 ? null : new WrappedExtra(WrappedText.Percent(toTheEnd), "of movie plays ran to the end", toTheEnd / 0.5),
                new WrappedExtra(WrappedText.Duration(input.Seconds / sessions.Count), $"average of {sessions.Count:N0} sessions", sessions.Count / 10.0),
                firstAndLast));
    }

    // Against the same days, so a running year isn't held against a whole one.
    private static int? Change(WrappedInput input)
    {
        if (!input.HasPreviousYear) return null;
        // From the last day, as the day after 28 February isn't the same one in every year.
        var end = input.End.AddDays(-1).AddYears(-1).AddDays(1);
        var before = input.PreviousYear.Where(p => p.StartedAt < end).Sum(p => p.Seconds);
        return before <= 0 ? null : (int)Math.Round((input.Seconds / before - 1) * 100);
    }

    public static WrappedCalendar? Calendar(WrappedInput input)
    {
        var days = new double[DateTime.IsLeapYear(input.Year) ? 366 : 365];
        foreach (var playback in input.Playbacks) days[playback.StartedAt.DayOfYear - 1] += playback.Seconds;
        var active = Enumerable.Range(0, days.Length).Where(d => days[d] > 0).ToList();
        if (active.Count < WrappedLimits.DaysWatched) return null;

        var months = new double[12];
        foreach (var day in active) months[DateOf(day).Month - 1] += days[day];
        var bestMonth = Array.IndexOf(months, months.Max());
        var busiest = Array.IndexOf(days, days.Max());

        int streak = 1, longestStreak = 1, streakStart = active[0], breakStart = 0;
        // The year can begin with a break. When the history begins in it, nothing is known of the days before.
        var longestBreak = input.Earlier.Count > 0 ? active[0] : 0;
        for (var i = 1; i < active.Count; i++)
        {
            var gap = active[i] - active[i - 1] - 1;
            streak = gap == 0 ? streak + 1 : 1;
            if (streak > longestStreak) (longestStreak, streakStart) = (streak, active[i] - streak + 1);
            if (gap > longestBreak) (longestBreak, breakStart) = (gap, active[i - 1] + 1);
        }
        // So does the break at the end, without a day that isn't over yet.
        var goingOn = (input.End - DateOf(active[^1])).Days - (input.IsRunning ? 2 : 1);
        if (goingOn > longestBreak) (longestBreak, breakStart) = (goingOn, active[^1] + 1);

        var week = active.GroupBy(d => WeekOf(DateOf(d))).Select(g => (Start: g.Key, Seconds: g.Sum(d => days[d]))).MaxBy(w => w.Seconds);
        // The first one can begin in the year before.
        var weekStart = week.Start < input.Start ? input.Start : week.Start;
        return new WrappedCalendar(
            days, active.Count, months.Count(m => m > 0), bestMonth + 1, months[bestMonth], DateOf(busiest), days[busiest], longestStreak, DateOf(streakStart),
            WrappedInput.Best(
                new WrappedExtra(WrappedText.Count(longestBreak, "day"), "longest break", longestBreak / 7.0,
                    new WrappedDays(DateOf(breakStart), DateOf(breakStart + longestBreak - 1))),
                new WrappedExtra(WrappedText.Duration(week.Seconds), $"busiest week, from {WrappedText.Day(weekStart)}", week.Seconds / (5 * 3600),
                    new WrappedDays(weekStart, week.Start.AddDays(6)))));

        DateTime DateOf(int day) => input.Start.AddDays(day);
    }

    public static WrappedClock? Clock(WrappedInput input)
    {
        if (input.Playbacks.Select(p => p.StartedAt.Date).Distinct().Count() < WrappedLimits.DaysWatched) return null;

        var hours = Hours(input.Playbacks);
        var weekdays = new double[7];
        foreach (var playback in input.Playbacks) weekdays[(int)playback.StartedAt.DayOfWeek] += playback.Seconds;

        var weekend = Weekend(input.Playbacks) / input.Seconds;
        // By session: one that went on into the morning didn't end in the night.
        var latest = Sessions(input.Playbacks)
            .Where(s => s.EndedAt.Hour < NightEnds)
            .OrderByDescending(s => s.EndedAt.TimeOfDay)
            .FirstOrDefault();
        return new WrappedClock(
            hours, weekdays, Night(hours) / input.Seconds,
            WrappedInput.Best(
                latest is null ? null : new WrappedExtra(Clock(latest.EndedAt), $"latest night, {WrappedText.Day(latest.StartedAt)}", latest.EndedAt.TimeOfDay.TotalHours),
                new WrappedExtra(WrappedText.Percent(weekend), "on Saturdays and Sundays", weekend / 0.4)));
    }

    /// <summary>The seconds in each hour of the day. A playback runs on into the next ones.</summary>
    public static double[] Hours(IEnumerable<WrappedPlayback> playbacks)
    {
        var hours = new double[24];
        foreach (var playback in playbacks)
        {
            var at = playback.StartedAt;
            var left = playback.Seconds;
            while (left > 0)
            {
                var part = Math.Min(left, 3600 - (at - at.Date.AddHours(at.Hour)).TotalSeconds);
                hours[at.Hour] += part;
                left -= part;
                at = at.Date.AddHours(at.Hour + 1);
            }
        }
        return hours;
    }

    /// <summary>From 22:00 to 04:00.</summary>
    public static double Night(double[] hours) => hours[22..].Sum() + hours[..4].Sum();

    public static double Weekend(IEnumerable<WrappedPlayback> playbacks) =>
        playbacks.Where(p => p.StartedAt.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday).Sum(p => p.Seconds);

    public static IReadOnlyList<WrappedRecord>? Records(WrappedInput input, IReadOnlyList<Session> sessions)
    {
        List<WrappedPlayback> before = input.HasPreviousYear ? [.. input.PreviousYear] : [];
        var records = new List<WrappedRecord>();

        var session = sessions.MaxBy(s => s.Seconds)!;
        if (session.Seconds >= 3600)
        {
            records.Add(Record(
                records, session.Seconds, WrappedText.Duration, "longest session",
                $"On {WrappedText.Day(session.StartedAt)}, from {Clock(session.StartedAt)} until {Clock(session.EndedAt)}",
                input.Playbacks.Where(p => p.StartedAt >= session.StartedAt && p.StartedAt <= session.EndedAt),
                Sessions(before).Select(s => s.Seconds).DefaultIfEmpty().Max()));
        }

        var week = MostPlayedInWeek(input.Playbacks);
        if (week.Count >= 3)
        {
            var (first, last) = (WrappedText.Day(week[0].StartedAt), WrappedText.Day(week[^1].StartedAt));
            records.Add(Record(
                records, week.Count, n => WrappedText.Count((int)n, "play"), "of one movie in a week",
                $"{week[0].Code.Replace('-', '\u2011')}, {(first == last ? $"on {first}" : $"from {first} to {last}")}", week, MostPlayedInWeek(before).Count));
        }

        var day = MostMoviesInDay(input.Playbacks);
        if (MovieCount(day) >= 3)
        {
            records.Add(Record(
                records, MovieCount(day), n => WrappedText.Count((int)n, "movie"), "in one day",
                $"On {day[0].StartedAt.DayOfWeek}, {WrappedText.Day(day[0].StartedAt)}", day, MovieCount(MostMoviesInDay(before))));
        }

        var evening = MostClipsInEvening(input.Playbacks);
        if (evening.Count >= 10)
        {
            // Just after midnight on New Year, it began in the year before.
            var began = EveningOf(evening[0].StartedAt);
            if (began < input.Start) began = input.Start;
            records.Add(Record(
                records, evening.Count, n => WrappedText.Count((int)n, "clip play"), "in one evening",
                $"On {WrappedText.Day(began)}, from {WrappedText.Count(MovieCount(evening), "movie")}", evening, MostClipsInEvening(before).Count));
        }

        return records.Count < WrappedLimits.Records ? null : records;
    }

    // The first of the movies is the large one, so it is one that no other record has large, if there is any.
    private static WrappedRecord Record(IReadOnlyList<WrappedRecord> others, double size, Func<double, string> show, string text, string story, IEnumerable<WrappedPlayback> playbacks, double before)
    {
        var movies = WrappedInput.ByMovie(playbacks).OrderByDescending(m => m.Sum(p => p.Seconds)).ToList();
        var main = movies.FindIndex(m => !others.Any(o => Same(o.Movies[0].Code, m.Key)));
        if (main > 0) movies = [movies[main], .. movies[..main], .. movies[(main + 1)..]];
        return new WrappedRecord(
            show(size), text, story,
            [.. movies.Take(WrappedLimits.RecordMovies).Select(WrappedInput.Movie)], movies.Count,
            // Two that read the same are the same.
            before <= 0 ? null : new WrappedRecordBefore(show(before), show(before) == show(size) ? 0 : size.CompareTo(before)));
    }

    private static List<WrappedPlayback> MostPlayedInWeek(IEnumerable<WrappedPlayback> playbacks) =>
        [.. playbacks.Where(p => p.IsPlay).GroupBy(p => (Code: p.Code.ToUpperInvariant(), Week: WeekOf(p.StartedAt))).MaxBy(g => g.Count()) ?? Enumerable.Empty<WrappedPlayback>()];

    private static List<WrappedPlayback> MostMoviesInDay(IEnumerable<WrappedPlayback> playbacks) =>
        [.. playbacks.Where(p => p.IsPlay).GroupBy(p => p.StartedAt.Date).MaxBy(MovieCount) ?? Enumerable.Empty<WrappedPlayback>()];

    private static List<WrappedPlayback> MostClipsInEvening(IEnumerable<WrappedPlayback> playbacks) =>
        [.. playbacks.Where(p => p.IsClipPlay && (p.StartedAt.Hour is >= EveningBegins or < NightEnds)).GroupBy(p => EveningOf(p.StartedAt)).MaxBy(g => g.Count()) ?? Enumerable.Empty<WrappedPlayback>()];

    private static int MovieCount(IEnumerable<WrappedPlayback> playbacks) => WrappedInput.ByMovie(playbacks).Count();

    private static DateTime EveningOf(DateTime at) => at.AddHours(-NightEnds).Date;

    private static string Clock(DateTime at) => at.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static DateTime WeekOf(DateTime at) => at.Date.AddDays(-(((int)at.DayOfWeek + 6) % 7));

    private static bool Same(string code, string other) => string.Equals(code, other, StringComparison.OrdinalIgnoreCase);
}
