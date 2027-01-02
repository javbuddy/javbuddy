using Javbuddy.Services.Movies;

namespace Javbuddy.Services.R18Dev;

/// <summary>One page of the catalog browse. <paramref name="NextOffset"/> is where the next page
/// starts; <paramref name="HasMore"/> is false once the catalog has no more matches.</summary>
public sealed record R18DevReleaseBrowseResult(
    bool Enabled,
    R18DevCatalogAvailability Availability,
    IReadOnlyList<R18DevReleaseRow> Rows,
    int NextOffset = 0,
    bool HasMore = false)
{
    public bool DumpAvailable => Availability != R18DevCatalogAvailability.NoDump;
}

/// <summary>How many distinct releases match a catalog filter, in total and per library status.
/// <paramref name="Total"/> and <paramref name="Untracked"/> leave out the
/// <paramref name="PreviouslyDeleted"/> ones when the filter hides them.</summary>
public sealed record R18DevCatalogCounts(int Total, int Untracked, int Wanted, int Got, int PreviouslyDeleted = 0)
{
    public int For(R18DevCatalogStatus status) => status switch
    {
        R18DevCatalogStatus.Untracked => Untracked,
        R18DevCatalogStatus.Wanted => Wanted,
        R18DevCatalogStatus.Got => Got,
        _ => Total,
    };
}

/// <summary>Releases sharing a series with a movie, and how many there are in all — an r18.dev
/// preview's "More from this series" shelf. <paramref name="Series"/> and <paramref name="Label"/> also
/// back Movie Detail's series and label badges, tracked or not: a movie without a series has no shelf.</summary>
public sealed record R18DevRelatedReleases(R18DevCatalogRef? Series, R18DevCatalogRef? Label, IReadOnlyList<R18DevReleaseRow> Rows, int Total)
{
    public static readonly R18DevRelatedReleases None = new(null, null, [], 0);
}

/// <summary>Whether the r18.dev source is on, and how far its dump's catalog can be queried.</summary>
public sealed record R18DevCatalogState(bool Enabled, R18DevCatalogAvailability Availability)
{
    /// <summary>On, with a dump whose catalog can be browsed.</summary>
    public bool IsReady => Enabled && Availability == R18DevCatalogAvailability.Ready;
}

public interface IR18DevReleaseBrowseService
{
    /// <summary>Whether the source is on and its catalog can be queried; the other reads return nothing when it can't.</summary>
    Task<R18DevCatalogState> GetStateAsync(CancellationToken ct = default);

    /// <summary>One page of r18.dev releases matching <paramref name="filter"/>, newest first, each
    /// marked Got / Wanted / Untracked against the local library. The filter's library status is applied
    /// over the whole catalog, not just this page. Retailer/distributor variants of one release are
    /// collapsed and distributor-only releases hidden, as on the actor Missing page's defaults;
    /// releases whose canonical code is in <paramref name="alreadyShown"/> (shown on an earlier page)
    /// are skipped.</summary>
    Task<R18DevReleaseBrowseResult> BrowseAsync(R18DevCatalogFilter filter, int offset, IReadOnlySet<string>? alreadyShown = null, CancellationToken ct = default);

    /// <summary>The browse's releases from <paramref name="skip"/>, at most <paramref name="take"/> of them, in
    /// <see cref="BrowseAsync"/>'s order: its pages are read from the start, each skipping the releases shown on the
    /// pages before, as the Movies page's "Show more" does, until the range is filled. <c>HasMore</c> says whether any
    /// follow. A deep range costs one dump query per <see cref="R18DevReleaseBrowseService.PageSize"/> rows before it, so
    /// <paramref name="skip"/> beyond <see cref="R18DevReleaseBrowseService.MaxRangeSkip"/> is refused with an
    /// <see cref="ArgumentOutOfRangeException"/>.</summary>
    Task<R18DevReleaseBrowseResult> BrowseRangeAsync(R18DevCatalogFilter filter, int skip, int take, CancellationToken ct = default);

    /// <summary>How many releases match <paramref name="filter"/> (ignoring its status), per status,
    /// and how many of them match a previously deleted movie. All zero when the catalog can't be
    /// queried.</summary>
    Task<R18DevCatalogCounts> CountAsync(R18DevCatalogFilter filter, CancellationToken ct = default);

    /// <summary>The filter menu's genres and year range. <see cref="R18DevCatalogOptions.None"/> when
    /// the catalog can't be queried.</summary>
    Task<R18DevCatalogOptions> GetFilterOptionsAsync(CancellationToken ct = default);

    /// <summary>The names of the catalog's studios, which the studio filter takes. Empty when the catalog can't be
    /// queried.</summary>
    Task<IReadOnlyList<string>> GetStudiosAsync(CancellationToken ct = default);

    /// <summary>Up to <paramref name="limit"/> releases from <paramref name="code"/>'s series in the
    /// dump, newest first, without the movie itself; none when it has no series. Also returns the
    /// movie's series and label ids for Movie Detail's badges.</summary>
    Task<R18DevRelatedReleases> GetRelatedAsync(string code, int limit, CancellationToken ct = default);

    /// <summary>The dump's entry for <paramref name="code"/>, for Movie Detail's preview of a release that isn't in the
    /// library yet; null while the r18.dev source is disabled or the dump has no such release.</summary>
    Task<R18DevMovieDetail?> GetPreviewAsync(string code, CancellationToken ct = default);

    /// <summary>Catalog releases whose code starts with <paramref name="term"/>, marked against the
    /// local library — the header search's and Add New's suggestions. Empty while r18.dev is disabled
    /// or its catalog can't be queried.</summary>
    Task<IReadOnlyList<R18DevReleaseRow>> SuggestAsync(string term, int limit, CancellationToken ct = default);
}

/// <summary>The Movies page's "All releases (r18.dev)" browse and the other catalog lookups: joins
/// the sidecar dump store (which can't see the main database) with the local library.</summary>
public sealed class R18DevReleaseBrowseService(IR18DevSettingsService settingsService, IR18DevDumpStore dumpStore, R18DevLibrarySnapshotCache libraryCache, TimeProvider timeProvider) : IR18DevReleaseBrowseService
{
    /// <summary>Rows fetched per page — what the Movies page shows per "Show more".</summary>
    public const int PageSize = 200;

    /// <summary>The deepest <c>skip</c> <see cref="BrowseRangeAsync"/> takes: 25 dump pages' worth of releases.</summary>
    public const int MaxRangeSkip = 5000;

    public async Task<R18DevReleaseBrowseResult> BrowseAsync(R18DevCatalogFilter filter, int offset, IReadOnlySet<string>? alreadyShown = null, CancellationToken ct = default)
    {
        var (enabled, availability) = await GetAvailabilityAsync(ct);
        if (!enabled || availability != R18DevCatalogAvailability.Ready)
        {
            return new R18DevReleaseBrowseResult(enabled, availability, []);
        }

        var library = await LoadLibraryAsync(ct);
        var keys = library.KeyFilterFor(filter.Status, filter.HidePreviouslyDeleted);
        if (keys is { Exclude: false, Keys.Count: 0 })
        {
            // "Wanted"/"Got" with nothing in the library under that status.
            return new R18DevReleaseBrowseResult(true, availability, []);
        }

        var entries = await dumpStore.GetCatalogPageAsync(filter, keys, offset, PageSize, ct);
        var rows = R18DevReleaseMatcher.CollapseDuplicates(library.Classify(entries))
            .Where(r => alreadyShown is null || !alreadyShown.Contains(r.CanonicalKey))
            .ToList();

        return new R18DevReleaseBrowseResult(true, availability, rows, offset + entries.Count, entries.Count == PageSize);
    }

    public async Task<R18DevCatalogState> GetStateAsync(CancellationToken ct = default)
    {
        var (enabled, availability) = await GetAvailabilityAsync(ct);
        return new R18DevCatalogState(enabled, availability);
    }

    public async Task<R18DevReleaseBrowseResult> BrowseRangeAsync(R18DevCatalogFilter filter, int skip, int take, CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(skip, MaxRangeSkip);
        var rows = new List<R18DevReleaseRow>();
        var shown = new HashSet<string>(StringComparer.Ordinal);
        var offset = 0;
        R18DevReleaseBrowseResult page;
        do
        {
            page = await BrowseAsync(filter, offset, shown, ct);
            if (!page.Enabled || page.Availability != R18DevCatalogAvailability.Ready) return page;
            rows.AddRange(page.Rows);
            shown.UnionWith(page.Rows.Select(r => r.CanonicalKey));
            offset = page.NextOffset;
        }
        // One past the range, to know whether more follow.
        while (page.HasMore && rows.Count <= skip + take);

        return new R18DevReleaseBrowseResult(true, page.Availability, [.. rows.Skip(skip).Take(take)], offset, page.HasMore || rows.Count > skip + take);
    }

    public async Task<R18DevCatalogCounts> CountAsync(R18DevCatalogFilter filter, CancellationToken ct = default)
    {
        var (enabled, availability) = await GetAvailabilityAsync(ct);
        if (!enabled || availability != R18DevCatalogAvailability.Ready)
        {
            return new R18DevCatalogCounts(0, 0, 0, 0);
        }

        var library = await LoadLibraryAsync(ct);
        var total = await dumpStore.CountCatalogAsync(filter, null, ct);
        var wanted = await CountWithAsync(filter, library.WantedKeys, ct);
        var got = await CountWithAsync(filter, library.GotKeys, ct);
        var deleted = await CountWithAsync(filter, library.DeletedOnlyKeys, ct);
        var shown = filter.HidePreviouslyDeleted ? total - deleted : total;
        return new R18DevCatalogCounts(shown, Math.Max(0, shown - wanted - got), wanted, got, deleted);
    }

    private async Task<int> CountWithAsync(R18DevCatalogFilter filter, IReadOnlyCollection<string> keys, CancellationToken ct) =>
        keys.Count == 0 ? 0 : await dumpStore.CountCatalogAsync(filter, new R18DevCanonicalKeyFilter(keys, Exclude: false), ct);

    public async Task<R18DevCatalogOptions> GetFilterOptionsAsync(CancellationToken ct = default)
    {
        var (enabled, availability) = await GetAvailabilityAsync(ct);
        if (!enabled || availability != R18DevCatalogAvailability.Ready) return R18DevCatalogOptions.None;

        var categories = await dumpStore.GetCategoriesAsync(ct);
        var years = await dumpStore.GetReleaseYearBoundsAsync(ct);
        // The dump has placeholder dates years ahead (e.g. 2030-12-31); the slider stops at next
        // year, and its top end means "no upper limit" anyway.
        var maxYear = years is { } y ? Math.Max(y.Min, Math.Min(y.Max, timeProvider.GetUtcNow().Year + 1)) : (int?)null;
        return new R18DevCatalogOptions(categories, years?.Min, maxYear);
    }

    public async Task<IReadOnlyList<string>> GetStudiosAsync(CancellationToken ct = default)
    {
        var (enabled, availability) = await GetAvailabilityAsync(ct);
        return enabled && availability == R18DevCatalogAvailability.Ready ? await dumpStore.GetStudiosAsync(ct) : [];
    }

    public async Task<R18DevRelatedReleases> GetRelatedAsync(string code, int limit, CancellationToken ct = default)
    {
        var (enabled, availability) = await GetAvailabilityAsync(ct);
        if (!enabled || availability != R18DevCatalogAvailability.Ready || string.IsNullOrWhiteSpace(code))
        {
            return R18DevRelatedReleases.None;
        }

        var detail = await dumpStore.GetMovieByCodeAsync(code, ct);
        if (detail is null) return R18DevRelatedReleases.None;
        if (detail.SeriesRef is null) return new R18DevRelatedReleases(null, detail.LabelRef, [], 0);

        var filter = new R18DevCatalogFilter { Series = detail.SeriesRef };
        var self = new R18DevCanonicalKeyFilter([CodeNormalization.GetCanonicalKey(code)], Exclude: true);

        var library = await LoadLibraryAsync(ct);
        // Over-fetched, since collapsing variants can shrink the page.
        var entries = await dumpStore.GetCatalogPageAsync(filter, self, 0, limit * 2, ct);
        var rows = R18DevReleaseMatcher.CollapseDuplicates(library.Classify(entries)).Take(limit).ToList();
        var total = await dumpStore.CountCatalogAsync(filter, self, ct);
        return new R18DevRelatedReleases(detail.SeriesRef, detail.LabelRef, rows, total);
    }

    public async Task<R18DevMovieDetail?> GetPreviewAsync(string code, CancellationToken ct = default)
    {
        var enabled = (await settingsService.GetEffectiveAsync(ct)).Enabled;
        return enabled ? await dumpStore.GetMovieByCodeAsync(code, ct) : null;
    }

    public async Task<IReadOnlyList<R18DevReleaseRow>> SuggestAsync(string term, int limit, CancellationToken ct = default)
    {
        var (enabled, availability) = await GetAvailabilityAsync(ct);
        if (!enabled || availability != R18DevCatalogAvailability.Ready || string.IsNullOrWhiteSpace(term))
        {
            return [];
        }

        var entries = await dumpStore.SuggestAsync(term, limit, ct);
        if (entries.Count == 0) return [];

        var library = await LoadLibraryAsync(ct);
        return library.Classify(entries);
    }

    private async Task<(bool Enabled, R18DevCatalogAvailability Availability)> GetAvailabilityAsync(CancellationToken ct)
    {
        var enabled = (await settingsService.GetEffectiveAsync(ct)).Enabled;
        return enabled ? (true, await dumpStore.GetCatalogAvailabilityAsync(ct)) : (false, R18DevCatalogAvailability.NoDump);
    }

    private Task<R18DevLibrarySnapshot> LoadLibraryAsync(CancellationToken ct) => libraryCache.GetAsync(ct);
}
