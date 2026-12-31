namespace Javbuddy.Services.Statistics.Wrapped;

/// <summary>What the cards of one year are worked out from. All times are in the server's time zone.</summary>
/// <param name="End">The day after the last one covered: New Year, or tomorrow while the year is running.</param>
/// <param name="Playbacks">Of the year, oldest first.</param>
/// <param name="Earlier">All before it, oldest first.</param>
/// <param name="Actors">The known actors in any of them, by id. An unidentified performer isn't one.</param>
/// <param name="Tags">The names of the tags of any of them, by id.</param>
public sealed record WrappedInput(
    int Year,
    DateTime End,
    IReadOnlyList<WrappedPlayback> Playbacks,
    IReadOnlyList<WrappedPlayback> Earlier,
    IReadOnlyDictionary<int, ActorStat> Actors,
    IReadOnlyDictionary<int, string> Tags)
{
    /// <summary>When the actors were born, as far as that is known, by id.</summary>
    public IReadOnlyDictionary<int, DateTime> Birthdays { get; init; } = new Dictionary<int, DateTime>();

    /// <summary>The last day isn't over yet.</summary>
    public bool IsRunning { get; init; }

    public DateTime Start { get; } = new(Year, 1, 1);

    public double Seconds { get; } = Playbacks.Sum(p => p.Seconds);

    /// <summary>When the first recorded playback started.</summary>
    public DateTime Since => (Earlier.Count > 0 ? Earlier[0] : Playbacks[0]).StartedAt;

    /// <summary>The history goes back far enough to call something new.</summary>
    public bool HasHistory => Since <= Start - WrappedLimits.History;

    /// <summary>The history covers the year from its first days on. When it began later, what was watched before that isn't
    /// known, and nothing can be called unwatched.</summary>
    public bool CoversYear => Since < Start.AddDays(7);

    /// <summary>The year before was recorded from its beginning, give or take the first days nothing was watched on.</summary>
    public bool HasPreviousYear => Since < Start.AddYears(-1).AddDays(7);

    public IEnumerable<WrappedPlayback> PreviousYear => Earlier.Where(p => p.StartedAt >= Start.AddYears(-1));

    /// <summary>The movie of these playbacks watched under this code. Gone once its latest playback has no movie.</summary>
    public static WrappedMovie Movie(IGrouping<string, WrappedPlayback> playbacks) =>
        new(playbacks.First().Code, playbacks.Last().MovieId is null, playbacks.Count(p => p.IsPlay));

    public static IEnumerable<IGrouping<string, WrappedPlayback>> ByMovie(IEnumerable<WrappedPlayback> playbacks) =>
        playbacks.GroupBy(p => p.Code, StringComparer.OrdinalIgnoreCase);

    /// <summary>The seconds each known actor was watched, most first.</summary>
    public IReadOnlyList<ActorStat> ActorSeconds(IEnumerable<WrappedPlayback> playbacks) =>
        [.. Totals(playbacks, p => p.Actors)
            .Where(t => Actors.ContainsKey(t.Key))
            .Select(t => Actors[t.Key] with { Value = t.Value })
            .OrderByDescending(a => a.Value).ThenBy(a => a.Id)];

    /// <summary>The seconds of the playbacks added up for each of their <paramref name="keys"/>.</summary>
    public static Dictionary<int, double> Totals(IEnumerable<WrappedPlayback> playbacks, Func<WrappedPlayback, IReadOnlySet<int>> keys)
    {
        var totals = new Dictionary<int, double>();
        foreach (var playback in playbacks)
            foreach (var key in keys(playback))
                totals[key] = totals.GetValueOrDefault(key) + playback.Seconds;
        return totals;
    }

    /// <summary>The extras that stand out most. Equal ones keep their order.</summary>
    public static IReadOnlyList<WrappedFact> Best(params IEnumerable<WrappedExtra?> extras) =>
        [.. extras.OfType<WrappedExtra>()
            .Where(e => e.Score >= 1)
            .OrderByDescending(e => e.Score)
            .Take(WrappedLimits.ExtrasPerCard)
            .Select(e => new WrappedFact(e.Value, e.Text, e.Days, e.Together, e.Label, e.Meaning, e.Added))];
}
