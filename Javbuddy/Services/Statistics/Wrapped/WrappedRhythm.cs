namespace Javbuddy.Services.Statistics.Wrapped;

/// <summary>When it was watched: the Time, Calendar, Clock and Records cards.</summary>
public static class WrappedRhythm
{
    // A longer pause between two playbacks starts a new session.
    private static readonly TimeSpan SessionGap = TimeSpan.FromMinutes(30);

    // A night belongs to the evening it began on until this hour.
    private const int NightEnds = 6;

    public sealed record Session(DateTime StartedAt, double Seconds);

    /// <param name="playbacks">Oldest first.</param>
    public static IReadOnlyList<Session> Sessions(IEnumerable<WrappedPlayback> playbacks)
    {
        var sessions = new List<Session>();
        var end = DateTime.MinValue;
        foreach (var playback in playbacks)
        {
            if (sessions.Count > 0 && playback.StartedAt - end < SessionGap) sessions[^1] = sessions[^1] with { Seconds = sessions[^1].Seconds + playback.Seconds };
            else sessions.Add(new Session(playback.StartedAt, playback.Seconds));
            if (playback.EndedAt > end) end = playback.EndedAt;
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
        var before = input.PreviousYear.Where(p => p.StartedAt < input.End.AddYears(-1)).Sum(p => p.Seconds);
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

        int streak = 1, longestStreak = 1, streakStart = active[0], longestBreak = 0, breakStart = 0;
        for (var i = 1; i < active.Count; i++)
        {
            var gap = active[i] - active[i - 1] - 1;
            streak = gap == 0 ? streak + 1 : 1;
            if (streak > longestStreak) (longestStreak, streakStart) = (streak, active[i] - streak + 1);
            if (gap > longestBreak) (longestBreak, breakStart) = (gap, active[i - 1] + 1);
        }
        // The break still going on counts, too.
        var goingOn = (input.End - DateOf(active[^1])).Days - 2;
        if (goingOn > longestBreak) (longestBreak, breakStart) = (goingOn, active[^1] + 1);

        var week = active.GroupBy(d => WeekOf(DateOf(d))).Select(g => (Start: g.Key, Seconds: g.Sum(d => days[d]))).MaxBy(w => w.Seconds);
        return new WrappedCalendar(
            days, active.Count, months.Count(m => m > 0), bestMonth + 1, months[bestMonth], DateOf(busiest), days[busiest], longestStreak, DateOf(streakStart),
            WrappedInput.Best(
                new WrappedExtra(WrappedText.Count(longestBreak, "day"), "longest break", longestBreak / 7.0,
                    new WrappedDays(DateOf(breakStart), DateOf(breakStart + longestBreak - 1))),
                new WrappedExtra(WrappedText.Duration(week.Seconds), $"busiest week, from {WrappedText.Day(week.Start)}", week.Seconds / (5 * 3600),
                    new WrappedDays(week.Start, week.Start.AddDays(6)))));

        DateTime DateOf(int day) => input.Start.AddDays(day);
    }

    public static WrappedClock? Clock(WrappedInput input)
    {
        if (input.Playbacks.Select(p => p.StartedAt.Date).Distinct().Count() < WrappedLimits.DaysWatched) return null;

        var hours = Hours(input.Playbacks);
        var weekdays = new double[7];
        foreach (var playback in input.Playbacks) weekdays[(int)playback.StartedAt.DayOfWeek] += playback.Seconds;

        var weekend = Weekend(input.Playbacks) / input.Seconds;
        var latest = input.Playbacks
            .Select(p => p.EndedAt)
            .Where(end => end.Hour < NightEnds)
            .OrderByDescending(end => end.TimeOfDay)
            .FirstOrDefault();
        return new WrappedClock(
            hours, weekdays, Night(hours) / input.Seconds,
            WrappedInput.Best(
                latest == default ? null : new WrappedExtra(latest.ToString("HH:mm"), $"latest night, {WrappedText.Day(latest)}", latest.TimeOfDay.TotalHours),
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
        var records = new List<WrappedRecord>();
        var plays = input.Playbacks.Where(p => p.IsPlay).ToList();

        var session = sessions.MaxBy(s => s.Seconds)!;
        if (session.Seconds >= 3600) records.Add(new WrappedRecord(WrappedText.Duration(session.Seconds), "longest session", WrappedText.Day(session.StartedAt)));

        var week = plays.GroupBy(p => (Code: p.Code.ToUpperInvariant(), Week: WeekOf(p.StartedAt))).MaxBy(g => g.Count());
        if (week?.Count() >= 3) records.Add(new WrappedRecord(WrappedText.Count(week.Count(), "play"), "of one movie in a week", week.First().Code));

        var day = plays.GroupBy(p => p.StartedAt.Date)
            .Select(g => (Day: g.Key, Movies: g.DistinctBy(p => p.Code, StringComparer.OrdinalIgnoreCase).Count()))
            .OrderByDescending(d => d.Movies).FirstOrDefault();
        if (day.Movies >= 3) records.Add(new WrappedRecord(WrappedText.Count(day.Movies, "movie"), "in one day", WrappedText.Day(day.Day)));

        var evening = input.Playbacks.Where(p => p.IsClipPlay).GroupBy(p => p.StartedAt.AddHours(-NightEnds).Date).MaxBy(g => g.Count());
        if (evening?.Count() >= 10) records.Add(new WrappedRecord(WrappedText.Count(evening.Count(), "clip"), "in one evening", WrappedText.Day(evening.Key)));

        return records.Count < WrappedLimits.Records ? null : records;
    }

    private static DateTime WeekOf(DateTime at) => at.Date.AddDays(-(((int)at.DayOfWeek + 6) % 7));

    private static bool Same(string code, string other) => string.Equals(code, other, StringComparison.OrdinalIgnoreCase);
}
