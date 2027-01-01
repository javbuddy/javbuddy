using Javbuddy.Services.MovieDiscovery;

namespace Javbuddy.Components.Pages.MovieDiscoverSections;

// Saved in the view-state cookie as their integer values, so only ever append.
public enum DiscoverReleaseFilter { All, Released, Upcoming }

public enum DiscoverSort { ReleaseDate, Found, Code, MyActors }

/// <summary>All releases at once, or one at a time.</summary>
public enum DiscoverView { Grid, Swipe }

/// <summary>Movies &gt; Discover's filters, sort order and grouping, and what they leave of the scanned releases. The page
/// holds every release in memory, so this filters there rather than in a query.</summary>
public sealed class DiscoverFilter
{
    public static readonly DiscoverSort[] Sorts = Enum.GetValues<DiscoverSort>();

    /// <summary><see cref="DiscoveredStudioSection.SourceName"/> of the one section the ungrouped list is shown as.</summary>
    public const string CombinedSourceName = "all";

    public string Text { get; set; } = "";
    public DiscoverReleaseFilter Release { get; set; }

    /// <summary>Keeps releases crediting at least one actress the library tracks.</summary>
    public bool MyActorsOnly { get; set; }

    /// <summary>Source names of the studios to keep; empty means all of them.</summary>
    public HashSet<string> Studios { get; } = new(StringComparer.OrdinalIgnoreCase);

    public DiscoverSort Sort { get; private set; }
    public bool SortDescending { get; private set; } = true;
    public bool GroupByStudio { get; set; } = true;

    /// <summary>Shows every studio's jump logo rather than the first few.</summary>
    public bool LogosExpanded { get; set; }

    /// <summary>Null until the user picks one: a phone then starts with the swipe view, anything else with the grid.</summary>
    public DiscoverView? View { get; set; }

    public bool HasActiveFilters =>
        !string.IsNullOrWhiteSpace(Text) || Release != DiscoverReleaseFilter.All || MyActorsOnly || Studios.Count > 0;

    public static string SortLabel(DiscoverSort sort) => sort switch
    {
        DiscoverSort.Found => "Recently Found",
        DiscoverSort.Code => "Code",
        DiscoverSort.MyActors => "My Actors",
        _ => "Release Date",
    };

    /// <summary>Clicking the current sort flips its direction; a new one starts descending, except Code, which starts A–Z.</summary>
    public void SetSort(DiscoverSort sort)
    {
        SortDescending = Sort == sort ? !SortDescending : sort != DiscoverSort.Code;
        Sort = sort;
    }

    /// <summary>Clears every filter; the sort order, grouping and view stay.</summary>
    public void Clear()
    {
        Text = "";
        Release = DiscoverReleaseFilter.All;
        MyActorsOnly = false;
        Studios.Clear();
    }

    /// <summary>The sections to show: the studios' own in the order given, without the ones the filters empty, or all
    /// their releases as one section when not grouped.</summary>
    public List<DiscoveredStudioSection> Apply(IReadOnlyList<DiscoveredStudioSection> sections)
    {
        var kept = Kept(sections);
        if (!GroupByStudio)
        {
            kept = [new DiscoveredStudioSection(CombinedSourceName, "All studios", null, kept.SelectMany(s => s.Candidates).ToList())];
        }
        return kept.Where(s => s.Candidates.Count > 0).Select(s => s with { Candidates = Sorted(s.Candidates) }).ToList();
    }

    /// <summary>The same releases as one list sorted across the studios, whether grouped or not: the swipe view's.</summary>
    public List<DiscoveredMovieCandidateView> ApplyUngrouped(IReadOnlyList<DiscoveredStudioSection> sections) =>
        Sorted(Kept(sections).SelectMany(s => s.Candidates));

    private IEnumerable<DiscoveredStudioSection> Kept(IReadOnlyList<DiscoveredStudioSection> sections) => sections
        .Where(s => Studios.Count == 0 || Studios.Contains(s.SourceName))
        .Select(s => s with { Candidates = s.Candidates.Where(v => MatchesExceptActors(v) && (!MyActorsOnly || MyActorCount(v) > 0)).ToList() });

    /// <summary>How many releases <see cref="MyActorsOnly"/> hides only because the studio credits nobody, so one of them
    /// may still have a tracked actress. 0 while that filter is off.</summary>
    public int CountHiddenWithoutCast(IReadOnlyList<DiscoveredStudioSection> sections) => !MyActorsOnly
        ? 0
        : sections
            .Where(s => Studios.Count == 0 || Studios.Contains(s.SourceName))
            .Sum(s => s.Candidates.Count(v => v.Actresses.Count == 0 && MatchesExceptActors(v)));

    private static int MyActorCount(DiscoveredMovieCandidateView view) => view.Actresses.Count(a => a.ActorId is not null);

    private bool MatchesExceptActors(DiscoveredMovieCandidateView view)
    {
        var releaseMatches = Release switch
        {
            DiscoverReleaseFilter.Released => !view.Candidate.IsUpcoming,
            DiscoverReleaseFilter.Upcoming => view.Candidate.IsUpcoming,
            _ => true,
        };
        return releaseMatches && MatchesText(view);
    }

    private bool MatchesText(DiscoveredMovieCandidateView view)
    {
        var text = Text.Trim();
        if (text.Length == 0) return true;

        // "sivr501" finds SIVR-501.
        var compact = text.Replace("-", "", StringComparison.Ordinal);
        return (compact.Length > 0 && view.Candidate.Code.Replace("-", "", StringComparison.Ordinal).Contains(compact, StringComparison.OrdinalIgnoreCase))
            || view.Candidate.Title.Contains(text, StringComparison.OrdinalIgnoreCase)
            || view.Actresses.Any(a => a.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                || a.ActorDisplayName?.Contains(text, StringComparison.OrdinalIgnoreCase) == true);
    }

    // A pre-order has no date, so by release date it goes last in either direction. Ties go newest first, as the list
    // comes from the service.
    private List<DiscoveredMovieCandidateView> Sorted(IEnumerable<DiscoveredMovieCandidateView> views)
    {
        var sorted = Sort switch
        {
            DiscoverSort.Found => Ordered(views, v => v.Candidate.FirstSeenAt),
            DiscoverSort.Code => Ordered(views, v => v.Candidate.Code, StringComparer.OrdinalIgnoreCase),
            DiscoverSort.MyActors => Ordered(views, MyActorCount),
            _ => SortDescending
                ? views.OrderBy(v => v.Candidate.ReleaseDate is null).ThenByDescending(v => v.Candidate.ReleaseDate)
                : views.OrderBy(v => v.Candidate.ReleaseDate is null).ThenBy(v => v.Candidate.ReleaseDate),
        };
        return sorted
            .ThenBy(v => v.Candidate.ReleaseDate is null)
            .ThenByDescending(v => v.Candidate.ReleaseDate)
            .ThenByDescending(v => v.Candidate.FirstSeenAt)
            .ThenBy(v => v.Candidate.Id)
            .ToList();
    }

    private IOrderedEnumerable<DiscoveredMovieCandidateView> Ordered<TKey>(
        IEnumerable<DiscoveredMovieCandidateView> views, Func<DiscoveredMovieCandidateView, TKey> key, IComparer<TKey>? comparer = null) =>
        SortDescending ? views.OrderByDescending(key, comparer) : views.OrderBy(key, comparer);

    public DiscoverViewState ToViewState() => new(Text, Release, MyActorsOnly, [.. Studios], Sort, SortDescending, GroupByStudio, LogosExpanded, View);

    public void Restore(DiscoverViewState state)
    {
        Text = state.Text ?? "";
        Release = state.Release;
        MyActorsOnly = state.MyActorsOnly;
        Studios.Clear();
        Studios.UnionWith(state.Studios ?? []);
        Sort = state.Sort;
        SortDescending = state.SortDescending;
        GroupByStudio = state.GroupByStudio;
        LogosExpanded = state.LogosExpanded;
        View = state.View;
    }
}

/// <summary>Discover's view as saved in its cookie and carried from the prerender into the interactive circuit. The
/// property names are the cookie's JSON, so renaming one drops that part of every saved view.</summary>
public sealed record DiscoverViewState(
    string? Text = "",
    DiscoverReleaseFilter Release = DiscoverReleaseFilter.All,
    bool MyActorsOnly = false,
    List<string>? Studios = null,
    DiscoverSort Sort = DiscoverSort.ReleaseDate,
    bool SortDescending = true,
    bool GroupByStudio = true,
    bool LogosExpanded = false,
    DiscoverView? View = null)
{
    public const string CookieName = "javbuddy-discover-view";
}
