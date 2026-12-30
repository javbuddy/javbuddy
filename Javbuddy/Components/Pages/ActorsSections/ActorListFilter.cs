using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;

namespace Javbuddy.Components.Pages.ActorsSections;

// Saved in the view-state cookie as their integer values, so only ever append. The filter enums live with ActorListQuery.
public enum ActorViewMode { Grid, Table }

/// <summary>The Actors list's selected filters and sort order, and the <see cref="ActorListQuery"/> they make.</summary>
public sealed class ActorListFilter
{
    public static readonly string[] SortFields = ActorListQuery.SortFields;

    public string Text { get; set; } = "";
    public ActorMovieFilter Movies { get; set; } = ActorMovieFilter.All;
    public ActorPhotoFilter Photo { get; set; } = ActorPhotoFilter.All;
    public ActorImageFilter Images { get; set; } = ActorImageFilter.All;
    public ActorStatusFilter Status { get; set; } = ActorStatusFilter.All;
    public ActorTransgenderFilter Transgender { get; set; } = ActorTransgenderFilter.All;
    /// <summary>Keeps actors with at least one movie of any selected type; empty means no filtering.</summary>
    public HashSet<MovieContentType> ContentTypes { get; } = [];

    /// <summary>Drops actors with any movie of a selected type.</summary>
    public HashSet<MovieContentType> ExcludedContentTypes { get; } = [];

    /// <summary>Steps a content type through include, exclude and off, as the Movies page's excludable groups do.</summary>
    public void CycleContentType(MovieContentType type)
    {
        ContentTypes.CycleInclusion(ExcludedContentTypes, type);
    }

    public void ClearContentTypes()
    {
        ContentTypes.Clear();
        ExcludedContentTypes.Clear();
    }
    public bool JellyfinLinkedOnly { get; set; }

    /// <summary>Whether Jellyfin is on and configured, set by the page. While it isn't, the menu has no entry for
    /// <see cref="JellyfinLinkedOnly"/>, so one restored from the saved view doesn't filter (but stays saved).</summary>
    public bool JellyfinEnabled { get; set; } = true;

    private bool JellyfinFilterActive => JellyfinEnabled && JellyfinLinkedOnly;

    public bool FavoritesOnly { get; set; }
    public bool NoMetadataOnly { get; set; }
    public bool MissingMoviesOnly { get; set; }

    /// <summary>Includes unidentified placeholders (<see cref="ActorCardModel.IsPlaceholder"/>), which the list hides
    /// otherwise. A display option, not a filter (it adds rows), so it isn't counted as one. Not saved with the view: they
    /// are hidden again the next time the page opens.</summary>
    public bool ShowUnidentified { get; set; }
    public HashSet<string> CupSizes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int? HeightMin { get; private set; }
    public int? HeightMax { get; private set; }
    public string SortField { get; private set; } = "name";
    public bool SortDescending { get; private set; }

    /// <summary>The smallest and largest height in the library, or null when no actor has one — the
    /// height filter's track. Set by the page once the actors are loaded.</summary>
    public (int Min, int Max)? HeightBounds { get; set; }

    public int EffectiveHeightMin => HeightBounds is { } b ? Math.Clamp(HeightMin ?? b.Min, b.Min, b.Max) : 0;
    public int EffectiveHeightMax => HeightBounds is { } b ? Math.Clamp(HeightMax ?? b.Max, b.Min, b.Max) : 0;

    private bool HeightFilterActive => HeightBounds is { } b && (EffectiveHeightMin > b.Min || EffectiveHeightMax < b.Max);

    public int ActiveFilterCount =>
        (Movies != ActorMovieFilter.All ? 1 : 0) +
        (Photo != ActorPhotoFilter.All ? 1 : 0) +
        (Images != ActorImageFilter.All ? 1 : 0) +
        ContentTypes.Count + ExcludedContentTypes.Count +
        (JellyfinFilterActive ? 1 : 0) +
        (FavoritesOnly ? 1 : 0) +
        (NoMetadataOnly ? 1 : 0) +
        (MissingMoviesOnly ? 1 : 0) +
        (Status != ActorStatusFilter.All ? 1 : 0) +
        (Transgender != ActorTransgenderFilter.All ? 1 : 0) +
        CupSizes.Count +
        (HeightFilterActive ? 1 : 0);

    public bool HasActiveFilters => !string.IsNullOrWhiteSpace(Text) || ActiveFilterCount > 0;

    /// <summary>True when "favorites only" is the sole filter — the empty list then means "no
    /// favorites yet" rather than "nothing matches".</summary>
    public bool OnlyFavoritesFiltered =>
        FavoritesOnly && ActiveFilterCount == 1 && string.IsNullOrWhiteSpace(Text);

    public string MovieFilterLabel => Movies == ActorMovieFilter.NoMovies ? "No Movies" : "Has Movies";
    public string PhotoFilterLabel => Photo == ActorPhotoFilter.MissingPhoto ? "Missing Photo" : "Has Photo";
    public string ImageFilterLabel => Images == ActorImageFilter.NoImages ? "No Images" : "Has Images";
    public string StatusFilterLabel => Status switch
    {
        ActorStatusFilter.ActiveOnly => "Active only",
        ActorStatusFilter.RetiredOnly => "Retired only",
        _ => "Status: All"
    };

    public string TransgenderFilterLabel => Transgender switch
    {
        ActorTransgenderFilter.TransgenderOnly => "Transgender only",
        ActorTransgenderFilter.Exclude => "Exclude transgender",
        _ => "Transgender: All"
    };

    public void CycleTransgender() => Transgender = Transgender switch
    {
        ActorTransgenderFilter.All => ActorTransgenderFilter.TransgenderOnly,
        ActorTransgenderFilter.TransgenderOnly => ActorTransgenderFilter.Exclude,
        _ => ActorTransgenderFilter.All
    };

    public void CycleMovies() => Movies = Movies switch
    {
        ActorMovieFilter.All => ActorMovieFilter.HasMovies,
        ActorMovieFilter.HasMovies => ActorMovieFilter.NoMovies,
        _ => ActorMovieFilter.All
    };

    public void CyclePhoto() => Photo = Photo switch
    {
        ActorPhotoFilter.All => ActorPhotoFilter.HasPhoto,
        ActorPhotoFilter.HasPhoto => ActorPhotoFilter.MissingPhoto,
        _ => ActorPhotoFilter.All
    };

    public void CycleImages() => Images = Images switch
    {
        ActorImageFilter.All => ActorImageFilter.HasImages,
        ActorImageFilter.HasImages => ActorImageFilter.NoImages,
        _ => ActorImageFilter.All
    };

    public void CycleStatus() => Status = Status switch
    {
        ActorStatusFilter.All => ActorStatusFilter.ActiveOnly,
        ActorStatusFilter.ActiveOnly => ActorStatusFilter.RetiredOnly,
        _ => ActorStatusFilter.All
    };

    /// <summary>A limit at the edge of <see cref="HeightBounds"/> is stored as "no limit", so the
    /// filter keeps covering the whole library as it grows.</summary>
    public void SetHeightRange((int Min, int Max) range)
    {
        if (HeightBounds is not { } bounds) return;

        HeightMin = range.Min <= bounds.Min ? null : range.Min;
        HeightMax = range.Max >= bounds.Max ? null : range.Max;
    }

    /// <summary>Clicking the current sort field flips its direction; a new field starts descending,
    /// except Name, which starts A–Z.</summary>
    public void SetSort(string field)
    {
        if (SortField == field)
        {
            SortDescending = !SortDescending;
        }
        else
        {
            SortField = field;
            SortDescending = field != "name";
        }
    }

    /// <summary>Clears every filter; the sort order stays.</summary>
    public void Clear()
    {
        Text = "";
        Movies = ActorMovieFilter.All;
        Photo = ActorPhotoFilter.All;
        Images = ActorImageFilter.All;
        ClearContentTypes();
        Status = ActorStatusFilter.All;
        Transgender = ActorTransgenderFilter.All;
        JellyfinLinkedOnly = false;
        FavoritesOnly = false;
        NoMetadataOnly = false;
        MissingMoviesOnly = false;
        ShowUnidentified = false;
        CupSizes.Clear();
        HeightMin = null;
        HeightMax = null;
    }

    /// <summary>Makes these the only filters.</summary>
    public void ShowOnly(IEnumerable<string> cupSizes, int? heightMin, int? heightMax)
    {
        Clear();
        CupSizes.UnionWith(cupSizes);
        HeightMin = heightMin;
        HeightMax = heightMax;
    }

    /// <summary>The filter/sort part of the saved view; the page adds its display settings.</summary>
    public ActorsViewState ToViewState() => new(
        Text, Movies, Photo, Images, Status,
        JellyfinLinkedOnly, FavoritesOnly, CupSizes.ToList(), HeightMin, HeightMax,
        SortField, SortDescending,
        NoMetadataOnly: NoMetadataOnly, MissingMoviesOnly: MissingMoviesOnly,
        TransgenderFilter: Transgender,
        ContentTypeFilter: ContentTypes.ToList(), ExcludedContentTypeFilter: ExcludedContentTypes.ToList());

    public void Apply(ActorsViewState state)
    {
        Text = state.TextFilter;
        Movies = state.MovieFilter;
        Photo = state.PhotoFilter;
        Images = state.ImageFilter;
        Status = state.StatusFilter;
        JellyfinLinkedOnly = state.JellyfinLinkedOnly;
        FavoritesOnly = state.FavoritesOnly;
        if (state.CupSizeFilter is not null)
        {
            CupSizes.Clear();
            CupSizes.UnionWith(state.CupSizeFilter);
        }
        HeightMin = state.HeightMin;
        HeightMax = state.HeightMax;
        SortField = state.SortField;
        SortDescending = state.SortDescending;
        NoMetadataOnly = state.NoMetadataOnly;
        MissingMoviesOnly = state.MissingMoviesOnly;
        Transgender = state.TransgenderFilter;
        ClearContentTypes();
        if (state.ContentTypeFilter is not null)
        {
            ContentTypes.UnionWith(state.ContentTypeFilter);
        }
        if (state.ExcludedContentTypeFilter is not null)
        {
            ExcludedContentTypes.UnionWith(state.ExcludedContentTypeFilter);
        }
    }

    /// <summary>The query the list runs for this filter and sort: the service filters, sorts and pages it. A height range
    /// is only a filter once it's narrower than <see cref="HeightBounds"/>.</summary>
    public ActorListQuery ToQuery() => new()
    {
        Text = Text,
        Movies = Movies,
        Photo = Photo,
        Images = Images,
        Status = Status,
        Transgender = Transgender,
        ContentTypes = [.. ContentTypes],
        ExcludedContentTypes = [.. ExcludedContentTypes],
        JellyfinLinkedOnly = JellyfinFilterActive,
        FavoritesOnly = FavoritesOnly,
        NoMetadataOnly = NoMetadataOnly,
        MissingMoviesOnly = MissingMoviesOnly,
        ShowUnidentified = ShowUnidentified,
        CupSizes = [.. CupSizes],
        HeightMin = HeightFilterActive ? EffectiveHeightMin : null,
        HeightMax = HeightFilterActive ? EffectiveHeightMax : null,
        SortField = SortField,
        SortDescending = SortDescending,
    };
}

/// <summary>The Actors page's view as saved in its cookie and carried from the
/// prerender into the interactive circuit. The property names are the cookie's
/// JSON, so renaming one drops that part of every saved view.</summary>
public sealed record ActorsViewState(
    string TextFilter = "",
    ActorMovieFilter MovieFilter = ActorMovieFilter.All,
    ActorPhotoFilter PhotoFilter = ActorPhotoFilter.All,
    ActorImageFilter ImageFilter = ActorImageFilter.All,
    ActorStatusFilter StatusFilter = ActorStatusFilter.All,
    bool JellyfinLinkedOnly = false,
    bool FavoritesOnly = false,
    List<string>? CupSizeFilter = null,
    int? HeightMin = null,
    int? HeightMax = null,
    string SortField = "name",
    bool SortDescending = false,
    ActorViewMode ViewMode = ActorViewMode.Grid,
    int SizeStep = ActorsViewState.DefaultSizeStep,
    bool NoMetadataOnly = false,
    bool MissingMoviesOnly = false,
    List<string>? TableColumns = null,
    ActorTransgenderFilter TransgenderFilter = ActorTransgenderFilter.All,
    List<MovieContentType>? ContentTypeFilter = null,
    List<MovieContentType>? ExcludedContentTypeFilter = null)
{
    public const string CookieName = "javbuddy-actors-view";
    public const int MaxSizeStep = 3;
    public const int DefaultSizeStep = 2;
}
