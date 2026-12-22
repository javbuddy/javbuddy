using Javbuddy.Services.R18Dev;

namespace Javbuddy.Components.Pages.MoviesSections;

/// <summary>The Movies page's "All releases (r18.dev)" browse, which swaps the library grid for the r18.dev catalog:
/// whether it is on, the catalog's own filters and what its Filter menu offers. Saved in the view-state cookie, so
/// coming back to the page keeps it; clearing filters doesn't leave it, since it's a view mode the user picked, not a
/// filter.
///
/// An object rather than a component because the page sets it before anything is rendered (from the cookie, the
/// prerendered state or a clicked series) and two places draw it: the toolbar's Filter menu and
/// <see cref="MovieReleasesBrowser"/>.</summary>
public sealed class MovieCatalogBrowseState(IR18DevReleaseBrowseService releaseBrowseService)
{
    private bool optionsLoaded;

    public bool Active { get; private set; }

    /// <summary>The catalog's own filters. The search box, code prefix and Studio filter are shared with the library
    /// grid and joined in by <see cref="EffectiveFilter"/>.</summary>
    public R18DevCatalogFilter Filter { get; set; } = new();

    public R18DevCatalogOptions Options { get; private set; } = R18DevCatalogOptions.None;

    public void Open() => Active = true;

    public void Open(R18DevCatalogFilter filter)
    {
        Active = true;
        Filter = filter;
    }

    public void Close() => Active = false;

    public void Restore(MoviesViewState state)
    {
        Active = state.BrowseReleases;
        Filter = state.CatalogFilter ?? new();
    }

    // A prefix from a badge click also fills the search box with the same text, so the text is
    // only sent as a free-text query when there is no prefix — otherwise the exact prefix match
    // would be diluted into a "contains" match.
    public R18DevCatalogFilter EffectiveFilter(MovieGridFilterState filters) => Filter with
    {
        CodePrefix = filters.CodePrefix,
        SearchText = string.IsNullOrWhiteSpace(filters.CodePrefix) ? filters.Text : null,
        Studios = filters.Studios.ToList(),
    };

    /// <summary>Loads the genre list and year range for the Filter menu, the first time the catalog is opened.</summary>
    public async Task LoadOptionsAsync()
    {
        if (optionsLoaded) return;
        optionsLoaded = true;
        Options = await Task.Run(() => releaseBrowseService.GetFilterOptionsAsync());
    }
}
