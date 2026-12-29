using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;

namespace Javbuddy.Components.Pages.ActorMissingSections;

public enum StatusFilterOption { Untracked, Wanted, Got }

public enum SortFieldOption { ReleaseDate, Code, Title }

/// <summary>The Actor Missing page's selected filters and sort order, and the releases they leave. Not saved anywhere;
/// kept while the page goes from one actor to the next.</summary>
public sealed class ActorMissingFilterState
{
    public StatusFilterOption? Status { get; set; }
    public string Text { get; set; } = "";
    public HashSet<string> Makers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Years { get; } = [];

    public bool HideDuplicates { get; set; } = true;
    public bool HidePreviouslyDeleted { get; set; } = true;
    public bool HideDistributorReleases { get; set; } = true;
    public bool SoloOnly { get; set; }
    public bool HideCompilations { get; set; } = true;
    public bool HideVr { get; set; }
    public bool OnlyWithPosters { get; set; }

    public SortFieldOption SortField { get; private set; } = SortFieldOption.ReleaseDate;
    public bool SortDescending { get; private set; } = true;

    /// <summary>How many rows of the Filter menu are on. The status buttons and the search box show themselves.</summary>
    public int ActiveFilterCount =>
        (HideDuplicates ? 1 : 0) +
        (HidePreviouslyDeleted ? 1 : 0) +
        (HideDistributorReleases ? 1 : 0) +
        (SoloOnly ? 1 : 0) +
        (HideCompilations ? 1 : 0) +
        (HideVr ? 1 : 0) +
        (OnlyWithPosters ? 1 : 0) +
        Makers.Count +
        Years.Count;

    /// <summary>Whether the filters are as the page opens with them, some of which hide releases already.</summary>
    public bool IsDefault =>
        Status is null && string.IsNullOrWhiteSpace(Text) && Makers.Count == 0 && Years.Count == 0
        && HideDuplicates && HidePreviouslyDeleted && HideDistributorReleases && HideCompilations
        && !SoloOnly && !HideVr && !OnlyWithPosters;

    /// <summary>Back to how the page opens; the sort order stays.</summary>
    public void Reset()
    {
        Status = null;
        Text = "";
        Makers.Clear();
        Years.Clear();
        HideDuplicates = HidePreviouslyDeleted = HideDistributorReleases = HideCompilations = true;
        SoloOnly = HideVr = OnlyWithPosters = false;
    }

    /// <summary>Sorts by the field, or turns the order around when it is the one in use.</summary>
    public void SelectSort(SortFieldOption field)
    {
        if (SortField == field)
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortField = field;
            SortDescending = field == SortFieldOption.ReleaseDate;
        }
    }

    /// <summary>The releases of <paramref name="filmography"/> the filters leave, sorted, and their counts.</summary>
    public ActorMissingReleases Apply(IReadOnlyList<R18DevReleaseRow> filmography)
    {
        IEnumerable<R18DevReleaseRow> working = filmography;
        var duplicateCount = 0;

        if (HideDuplicates)
        {
            var deduped = R18DevReleaseMatcher.CollapseDuplicates(working);
            duplicateCount = filmography.Count - deduped.Count;
            working = deduped;
        }

        if (HideDistributorReleases)
        {
            working = working.Where(r => !CodeNormalization.IsDistributorRelease(r.Movie.DvdId));
        }

        if (SoloOnly)
        {
            working = working.Where(r => r.Movie.IsSolo);
        }

        if (HideCompilations)
        {
            working = working.Where(r => !r.Movie.IsCompilation);
        }

        if (HideVr)
        {
            working = working.Where(r => !r.Movie.IsVr);
        }

        if (OnlyWithPosters)
        {
            working = working.Where(r => !string.IsNullOrWhiteSpace(r.Movie.PosterUrl));
        }

        if (Makers.Count > 0)
        {
            working = working.Where(r => r.Movie.MakerName is not null && Makers.Contains(r.Movie.MakerName));
        }

        if (Years.Count > 0)
        {
            working = working.Where(r => r.Movie.ReleaseDate.HasValue && Years.Contains(r.Movie.ReleaseDate.Value.Year.ToString()));
        }

        if (!string.IsNullOrWhiteSpace(Text))
        {
            var search = Text.Trim();
            working = working.Where(r =>
                r.Movie.DvdId.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                r.Movie.DisplayTitle.Contains(search, StringComparison.OrdinalIgnoreCase));
        }

        // Computed after every filter except status itself, so "All/Untracked/Wanted/Got (N)" and the
        // "X movies (Y untracked · Z wanted · …)" summary always agree with each other and
        // with the grid — previously these counted right after dedup, before the other filters
        // (distributor/compilation/VR/etc.) ran, so they silently drifted from what was on screen.
        // Previously deleted releases are counted before they're hidden, so the summary still
        // says how many the "Hide previously deleted" toggle is holding back.
        var filteredExceptStatus = working.ToList();
        var deletedCount = filteredExceptStatus.Count(r => r.PreviouslyDeleted);
        if (HidePreviouslyDeleted)
        {
            filteredExceptStatus = filteredExceptStatus.Where(r => !r.PreviouslyDeleted).ToList();
        }

        working = Status is { } status
            ? filteredExceptStatus.Where(r => HasStatus(r, status))
            : filteredExceptStatus;

        return new ActorMissingReleases(
            [.. Sort(working)],
            TotalCount: filteredExceptStatus.Count,
            UntrackedCount: filteredExceptStatus.Count(r => HasStatus(r, StatusFilterOption.Untracked)),
            WantedCount: filteredExceptStatus.Count(r => HasStatus(r, StatusFilterOption.Wanted)),
            GotCount: filteredExceptStatus.Count(r => HasStatus(r, StatusFilterOption.Got)),
            deletedCount,
            duplicateCount);
    }

    private IEnumerable<R18DevReleaseRow> Sort(IEnumerable<R18DevReleaseRow> rows) => SortField switch
    {
        SortFieldOption.ReleaseDate => SortDescending
            ? rows.OrderByDescending(r => r.Movie.ReleaseDate.HasValue).ThenByDescending(r => r.Movie.ReleaseDate).ThenBy(r => r.Movie.DvdId)
            : rows.OrderBy(r => !r.Movie.ReleaseDate.HasValue).ThenBy(r => r.Movie.ReleaseDate).ThenBy(r => r.Movie.DvdId),
        SortFieldOption.Code => SortDescending
            ? rows.OrderByDescending(r => r.Movie.DvdId)
            : rows.OrderBy(r => r.Movie.DvdId),
        SortFieldOption.Title => SortDescending
            ? rows.OrderByDescending(r => r.Movie.DisplayTitle)
            : rows.OrderBy(r => r.Movie.DisplayTitle),
        _ => rows
    };

    // The row's StatusClass for an untracked release is "missing" (docs/ui-guidelines.md, "Status color coding").
    private static bool HasStatus(R18DevReleaseRow row, StatusFilterOption status) => row.StatusClass == status switch
    {
        StatusFilterOption.Got => "got",
        StatusFilterOption.Wanted => "wanted",
        _ => "missing",
    };
}

/// <summary>The releases an <see cref="ActorMissingFilterState"/> leaves. The total and the status counts are of what
/// every filter but the status one leaves.</summary>
/// <param name="DeletedCount">Previously deleted releases, also while they are hidden.</param>
/// <param name="DuplicateCount">Releases left out as duplicates.</param>
public sealed record ActorMissingReleases(
    List<R18DevReleaseRow> Rows,
    int TotalCount,
    int UntrackedCount,
    int WantedCount,
    int GotCount,
    int DeletedCount,
    int DuplicateCount)
{
    public static ActorMissingReleases None => new([], 0, 0, 0, 0, 0, 0);
}
