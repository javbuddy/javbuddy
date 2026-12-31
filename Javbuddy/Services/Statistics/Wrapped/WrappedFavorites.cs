namespace Javbuddy.Services.Statistics.Wrapped;

/// <summary>What and who was watched: the Month by month, Movies, Actors and Taste cards, and the parts of the Clips and
/// Discoveries cards that need no more than the playbacks.</summary>
public static class WrappedFavorites
{
    private const int TopCount = 5;

    /// <summary>The movies with a cover, longest watched first.</summary>
    public static IReadOnlyList<WrappedMovie> Covers(WrappedInput input, int count) =>
        [.. WrappedInput.ByMovie(input.Playbacks)
            .OrderByDescending(g => g.Sum(p => p.Seconds)).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(WrappedInput.Movie)
            .Where(m => !m.Deleted)
            .Take(count)];

    public static IReadOnlyList<WrappedMonth>? Months(WrappedInput input)
    {
        var months = input.Playbacks.ToLookup(p => p.StartedAt.Month);
        if (months.Count < WrappedLimits.MonthsWatched) return null;
        return [.. Enumerable.Range(1, 12).Select(Month)];

        WrappedMonth Month(int month)
        {
            var movie = WrappedInput.ByMovie(months[month]).MaxBy(g => g.Sum(p => p.Seconds));
            return new WrappedMonth(
                month,
                months[month].Sum(p => p.Seconds),
                movie is null ? null : WrappedInput.Movie(movie),
                movie?.Sum(p => p.Seconds) ?? 0,
                input.ActorSeconds(months[month]).FirstOrDefault());
        }
    }

    public static WrappedMovies? Movies(WrappedInput input)
    {
        var movies = WrappedInput.ByMovie(input.Playbacks)
            .Select(g => new WrappedTopMovie(
                WrappedInput.Movie(g), g.Sum(p => p.Seconds), [.. g.Where(p => p.IsPlay).Select(p => p.StartedAt.Date).Distinct().Order()]))
            .Where(m => m.Movie.Plays > 0)
            .OrderByDescending(m => m.Movie.Plays).ThenByDescending(m => m.Seconds)
            .ToList();
        if (movies.Count < WrappedLimits.MoviesPlayed) return null;

        var parts = WrappedInput.ByMovie(input.Playbacks.Where(p => !p.IsClip))
            .Select(g => (g.First().Code, Days: DaysToFinish(g)))
            .MaxBy(m => m.Days);
        return new WrappedMovies(
            [.. movies.Take(TopCount)],
            WrappedInput.Best(new WrappedExtra(WrappedText.Count(parts.Days, "day"), $"to get through {parts.Code}", parts.Days / 3.0)));
    }

    /// <summary>On how many days a movie was played until nearly all of it had run, or 0 when it never did.</summary>
    private static int DaysToFinish(IEnumerable<WrappedPlayback> playbacks)
    {
        var seconds = 0.0;
        var days = new HashSet<DateTime>();
        foreach (var playback in playbacks)
        {
            seconds += playback.Seconds;
            days.Add(playback.StartedAt.Date);
            if (playback.MovieSeconds > 0 && seconds >= playback.MovieSeconds * 0.9) return days.Count;
        }
        return 0;
    }

    public static WrappedActors? Actors(WrappedInput input)
    {
        if (PlayedMovies(input) < WrappedLimits.MoviesPlayed) return null;
        var actors = input.ActorSeconds(input.Playbacks);
        if (actors.Count == 0) return null;

        var top = actors.Take(TopCount).ToList();
        var topIds = top.Select(a => a.Id).ToHashSet();
        var topShare = input.Playbacks.Where(p => p.Actors.Overlaps(topIds)).Sum(p => p.Seconds) / input.Seconds;
        return new WrappedActors([.. top.Select(a => new WrappedTopActor(a, Together(input, a.Name, p => p.Actors.Contains(a.Id))))], WrappedInput.Best(
            Pair(input),
            Climber(input, actors),
            actors.Count <= TopCount ? null : new WrappedExtra(WrappedText.Count(actors.Count, "actor"), $"your top {top.Count} took {WrappedText.Percent(topShare)} of the time", actors.Count / 20.0)));
    }

    // A bigger one is a compilation, which isn't watched for one of them.
    private const int LargestCast = 8;

    private static WrappedExtra? Pair(WrappedInput input)
    {
        var pairs = new Dictionary<(int, int), HashSet<string>>();
        foreach (var playback in input.Playbacks)
        {
            var cast = playback.Actors.Where(input.Actors.ContainsKey).Order().ToList();
            if (cast.Count is < 2 or > LargestCast) continue;
            for (var i = 0; i < cast.Count; i++)
                for (var j = i + 1; j < cast.Count; j++)
                {
                    if (!pairs.TryGetValue((cast[i], cast[j]), out var movies)) pairs[(cast[i], cast[j])] = movies = new(StringComparer.OrdinalIgnoreCase);
                    movies.Add(playback.Code);
                }
        }
        if (pairs.Count == 0) return null;
        var ((first, second), together) = pairs.OrderByDescending(p => p.Value.Count).ThenBy(p => p.Key).First();
        var (firstName, secondName) = (input.Actors[first].Name, input.Actors[second].Name);
        return new WrappedExtra(
            WrappedText.Count(together.Count, "movie"), $"with both {firstName} and {secondName}", together.Count / 3.0,
            Together: Together(input, $"{firstName} and {secondName}", p => p.Actors.Contains(first) && p.Actors.Contains(second)));
    }

    private static WrappedTogether Together(WrappedInput input, string who, Func<WrappedPlayback, bool> isIn)
    {
        const int Shown = 6;
        var movies = WrappedInput.ByMovie(input.Playbacks.Where(isIn))
            .Select(g => (Movie: WrappedInput.Movie(g), Seconds: g.Sum(p => p.Seconds)))
            .OrderByDescending(m => m.Seconds)
            .ToList();
        return new WrappedTogether(who, movies.Count, movies[0].Seconds, [.. movies.Take(Shown).Select(m => m.Movie)]);
    }

    /// <summary>The actors watched on their birthday, or null when there was none.</summary>
    public static WrappedBirthdays? Birthdays(WrappedInput input)
    {
        const int Shown = 4, Movies = 4, Favorites = 10;
        var actors = input.ActorSeconds(input.Playbacks).Where(a => input.Birthdays.ContainsKey(a.Id)).ToList();
        var watched = actors.Select(Watched).OfType<WrappedBirthday>().Take(Shown).ToList();
        return watched.Count == 0 ? null : new WrappedBirthdays(watched, [.. actors.Take(Favorites).Select(a => (a.Name, input.Birthdays[a.Id]))]);

        WrappedBirthday? Watched(ActorStat actor)
        {
            var born = input.Birthdays[actor.Id];
            var day = WrappedBirthdays.In(input.Year, born);
            var playbacks = input.Playbacks
                .Where(p => p.StartedAt.Date == day && (p.IsPlay || p.IsClipPlay) && p.Actors.Count <= LargestCast && p.Actors.Contains(actor.Id))
                .ToList();
            if (playbacks.Count == 0) return null;
            var movies = WrappedInput.ByMovie(playbacks).ToList();
            var age = input.Year - born.Year;
            return new WrappedBirthday(
                actor, day,
                // Another one is a mistake in the date.
                age is >= 18 and < 100 ? age : null,
                playbacks.Sum(p => p.Seconds), movies.Count,
                [.. movies.OrderByDescending(m => m.Sum(p => p.Seconds)).Take(Movies)
                    .Select(m => new WrappedBirthdayMovie(WrappedInput.Movie(m), m.First().StartedAt)).OrderBy(m => m.StartedAt)]);
        }
    }

    private static WrappedExtra? Climber(WrappedInput input, IReadOnlyList<ActorStat> actors)
    {
        if (!input.HasPreviousYear) return null;
        var before = input.ActorSeconds(input.PreviousYear).Select((a, i) => (a.Id, Rank: i + 1)).ToDictionary(a => a.Id, a => a.Rank);
        var climber = actors.Take(10)
            .Select((a, i) => (Actor: a, Rank: i + 1, Before: before.GetValueOrDefault(a.Id)))
            .Where(a => a.Before > a.Rank)
            .OrderByDescending(a => a.Before - a.Rank)
            .FirstOrDefault();
        return climber.Actor is null
            ? null
            : new WrappedExtra($"{WrappedText.Rank(climber.Before)} to {WrappedText.Rank(climber.Rank)}", $"{climber.Actor.Name}, since last year", (climber.Before - climber.Rank) / 10.0);
    }

    public static WrappedTaste? Taste(WrappedInput input)
    {
        if (PlayedMovies(input) < WrappedLimits.MoviesPlayed) return null;
        var tags = Shares(input, input.Playbacks).OrderByDescending(t => t.Value).ThenBy(t => t.Key).ToList();
        if (tags.Count == 0) return null;

        var facts = new List<WrappedFact>();
        AddTop(p => p.Director, "Shaken by", "director");
        AddTop(p => p.Studio, "From the bar of", "studio");
        AddTop(p => p.Series, "With a splash of", "series");
        var vr = input.Playbacks.Where(p => p.IsVr == true).Sum(p => p.Seconds) / input.Seconds;
        if (vr >= 0.005) facts.Add(new WrappedFact(WrappedText.Percent(vr), OfTheTime, Together: Together(input, "Watched in VR", p => p.IsVr == true), Label: "Served in VR", Meaning: "Watched in VR"));

        var oldest = input.Playbacks.Where(p => p.ReleaseYear is >= 1950).MinBy(p => p.ReleaseYear);
        return new WrappedTaste(
            [.. tags.Take(TopCount).Select((t, i) => new WrappedShare(input.Tags[t.Key], t.Value, Tagged(input, t.Key, i == 0 ? "your top tag" : $"your {WrappedText.Rank(i + 1)} tag")))],
            facts,
            WrappedInput.Best(
                Grown(input),
                Dropped(input),
                oldest is null ? null : new WrappedExtra(
                    $"{oldest.ReleaseYear}", oldest.Code, (input.Year - oldest.ReleaseYear!.Value) / 10.0,
                    Together: Together(input, $"Released in {oldest.ReleaseYear}", p => p.ReleaseYear == oldest.ReleaseYear), Label: "Oldest bottle", Meaning: "Oldest release"),
                Studios(input)));

        void AddTop(Func<WrappedPlayback, string?> name, string label, string what)
        {
            var top = input.Playbacks.Where(p => !string.IsNullOrWhiteSpace(name(p)))
                .GroupBy(p => name(p)!)
                .Select(g => (Name: g.Key, Seconds: g.Sum(p => p.Seconds)))
                .OrderByDescending(g => g.Seconds).ThenBy(g => g.Name, StringComparer.Ordinal)
                .FirstOrDefault();
            if (top.Name is null) return;
            facts.Add(new WrappedFact(
                top.Name, $"{WrappedText.Percent(top.Seconds / input.Seconds)} {OfTheTime}", Together: Together(input, $"{top.Name}, your top {what}", p => name(p) == top.Name), Label: label, Meaning: $"Top {what}"));
        }
    }

    private const string OfTheTime = "of the time";

    private static WrappedTogether Tagged(WrappedInput input, int tag, string what) => Together(input, $"{input.Tags[tag]}, {what}", p => p.Tags.Contains(tag));

    // How much of the time each known tag was in; a movie with two counts for both.
    private static Dictionary<int, double> Shares(WrappedInput input, IReadOnlyCollection<WrappedPlayback> playbacks)
    {
        var total = playbacks.Sum(p => p.Seconds);
        return total <= 0 ? [] : WrappedInput.Totals(playbacks, p => p.Tags).Where(t => input.Tags.ContainsKey(t.Key)).ToDictionary(t => t.Key, t => t.Value / total);
    }

    // Too few playbacks make a share jump by themselves.
    private const int LeastForShare = 10;

    private static WrappedExtra? Grown(WrappedInput input)
    {
        var third = (input.End - input.Start) / 3;
        if (third < TimeSpan.FromDays(60)) return null;
        var early = input.Playbacks.Where(p => p.StartedAt < input.Start + third).ToList();
        var late = input.Playbacks.Where(p => p.StartedAt >= input.End - third).ToList();
        if (early.Count < LeastForShare || late.Count < LeastForShare) return null;
        return Changed(input, Shares(input, early), Shares(input, late), "Stronger by the end", "Tag, start to end of year");
    }

    private static WrappedExtra? Dropped(WrappedInput input)
    {
        if (!input.HasPreviousYear || input.Playbacks.Count < 2 * LeastForShare) return null;
        var before = input.PreviousYear.ToList();
        return before.Count < 2 * LeastForShare ? null : Changed(input, Shares(input, input.Playbacks), Shares(input, before), "Weaker than last year", "Tag, last year to this", falling: true);
    }

    /// <summary>The tag with the biggest jump from a low share to a high one of at least a tenth.</summary>
    /// <param name="falling">Tells it the other way round, from the high share to the low one.</param>
    private static WrappedExtra? Changed(WrappedInput input, Dictionary<int, double> low, Dictionary<int, double> high, string label, string meaning, bool falling = false)
    {
        var tag = high.Where(t => t.Value >= 0.1)
            // From next to nothing would make any tag an endless rise.
            .Select(t => (Id: t.Key, Low: low.GetValueOrDefault(t.Key), High: t.Value, Times: t.Value / Math.Max(low.GetValueOrDefault(t.Key), 0.01)))
            .OrderByDescending(t => t.Times).ThenBy(t => t.Id)
            .FirstOrDefault();
        if (tag.High == 0) return null;
        var (from, to) = falling ? (tag.High, tag.Low) : (tag.Low, tag.High);
        return new WrappedExtra(input.Tags[tag.Id], $"{WrappedText.Percent(from)} to {WrappedText.Percent(to)}", tag.Times / 3, Together: Tagged(input, tag.Id, falling ? "a tag you watched less" : "a tag you watched more"), Label: label, Meaning: meaning);
    }

    private static WrappedExtra? Studios(WrappedInput input)
    {
        var studios = Names(input.Playbacks);
        var added = input.HasHistory ? studios.Except(Names(input.Earlier), StringComparer.OrdinalIgnoreCase).Count() : 0;
        return new WrappedExtra(WrappedText.Count(studios.Count, "studio"), added > 0 ? $"{added:N0} of them new to you" : "all in one glass", studios.Count / 10.0, Label: "Bottles from");

        static HashSet<string> Names(IEnumerable<WrappedPlayback> playbacks) =>
            playbacks.Select(p => p.Studio).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The clips of a kind with the most plays.</summary>
    public static IReadOnlyList<(WrappedPlayback Playback, int Plays)> TopClips(WrappedInput input, Models.PlaybackKind kind)
    {
        const int Shown = 3;
        return [.. input.Playbacks
            .Where(p => p.IsClipPlay && p.Clip?.Kind == kind && p.MovieId is not null)
            .GroupBy(p => p.Clip!.Id)
            .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Sum(p => p.Seconds)).ThenBy(g => g.Key)
            .Take(Shown)
            .Select(g => (g.First(), g.Count()))];
    }

    /// <summary>The extras of the Clips card that come from the playbacks alone.</summary>
    public static IEnumerable<WrappedExtra?> ClipExtras(WrappedInput input)
    {
        var plays = input.Playbacks.Where(p => p.IsClipPlay).ToList();
        var average = plays.Average(p => p.Seconds);
        yield return new WrappedExtra(WrappedText.Duration(average), "average clip play, loops included", average / 60);

        var mine = plays.Where(p => p.Clip is not null)
            .GroupBy(p => p.Code, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.First().Code, Plays: g.Count(), Clips: g.Select(p => p.Clip).Distinct().Count()))
            .Where(m => m.Clips >= 2)
            .OrderByDescending(m => m.Plays)
            .FirstOrDefault();
        yield return mine.Code is null ? null : new WrappedExtra(WrappedText.Count(mine.Plays, "play"), $"of {mine.Clips} clips from {mine.Code}", mine.Plays / 5.0);
    }

    /// <summary>How many actors were never watched before the year, and the ones of them watched longest.</summary>
    public static (int Count, IReadOnlyList<WrappedNewActor> Top)? NewActors(WrappedInput input)
    {
        const int Shown = 24;
        if (!input.HasHistory) return null;
        var known = input.Earlier.SelectMany(p => p.Actors).ToHashSet();
        var added = input.ActorSeconds(input.Playbacks).Where(a => !known.Contains(a.Id)).ToList();
        return added.Count < WrappedLimits.NewActors ? null : (added.Count, [.. added.Take(Shown).Select(New)]);

        WrappedNewActor New(ActorStat actor)
        {
            var first = input.Playbacks.First(p => p.Actors.Contains(actor.Id)).StartedAt;
            return new WrappedNewActor(actor, first, Together(input, $"{actor.Name}, since {first.Day} {WrappedText.Month(first.Month)}", p => p.Actors.Contains(actor.Id)));
        }
    }

    /// <summary>The movie played again after the longest time.</summary>
    public static WrappedStory? Returned(WrappedInput input)
    {
        var last = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        (WrappedPlayback Playback, TimeSpan Away)? longest = null;
        foreach (var play in input.Earlier.Concat(input.Playbacks).Where(p => p.IsPlay))
        {
            if (play.StartedAt >= input.Start && last.TryGetValue(play.Code, out var before) && play.StartedAt - before > (longest?.Away ?? TimeSpan.FromDays(90)))
                longest = (play, play.StartedAt - before);
            last[play.Code] = play.StartedAt;
        }
        return longest is { } found
            ? new WrappedStory(new WrappedMovie(found.Playback.Code, found.Playback.MovieId is null), "The comeback", $"{found.Playback.Code} returned after {WrappedText.Span(found.Away)}")
            : null;
    }

    public static int PlayedMovies(WrappedInput input) =>
        input.Playbacks.Where(p => p.IsPlay).DistinctBy(p => p.Code, StringComparer.OrdinalIgnoreCase).Count();
}
