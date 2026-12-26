using System.Security.Cryptography;
using Javbuddy.Models;
using Javbuddy.Services.R18Dev;

namespace Javbuddy.Services.Movies;

/// <summary><paramref name="CatalogSeries"/>/<paramref name="CatalogLabel"/> open the Movies page in its
/// "All releases (r18.dev)" browse, narrowed to that r18.dev series or label. <paramref name="ActorTagId"/> filters
/// the library by an actor tag (Tag.IsActorTag), which the Genre filter doesn't list. <paramref name="ContentType"/>
/// filters it by one content type; <paramref name="Library"/>, <paramref name="Resolution"/>, <paramref name="Codec"/>,
/// <paramref name="Label"/>, <paramref name="Series"/>, <paramref name="Director"/>, <paramref name="ActorAge"/>,
/// <paramref name="ReleaseYear"/>, <paramref name="Status"/>, <paramref name="Counts"/> and <paramref name="Feature"/> are clicked on the Statistics page.</summary>
public sealed record MovieFilterNavigationTarget(
    string? Studio = null,
    string? Genre = null,
    string? CodePrefix = null,
    R18DevCatalogRef? CatalogSeries = null,
    R18DevCatalogRef? CatalogLabel = null,
    int? ActorTagId = null,
    MovieContentType? ContentType = null,
    string? Library = null,
    MovieResolutionFilterOption? Resolution = null,
    string? Codec = null,
    string? Label = null,
    string? Series = null,
    string? Director = null,
    IntRange? ActorAge = null,
    int? ReleaseYear = null,
    MovieStatus? Status = null,
    MovieCountSelection? Counts = null,
    MovieFeatureFilterOption? Feature = null)
{
    public bool IsCatalogTarget => CatalogSeries is not null || CatalogLabel is not null;
}

/// <summary>Holds short-lived, user-triggered navigation filter targets (e.g. clicking a studio
/// or genre badge on MovieDetail) so the Movies grid at "/" can receive and apply the filter
/// without polluting the URL with query string parameters. Singleton so it bridges circuits and
/// prerendered requests across enhanced navigation. Each target is kept under its own random id, which the
/// address to navigate to carries (<see cref="QueryParameter"/>), so only the tab that was clicked in finds it; the
/// Movies page takes the id out of the address bar once it has applied the filter.</summary>
public sealed class MovieFilterNavigationState(TimeProvider timeProvider)
{
    /// <summary>The query parameter of the Movies page that carries a pending filter's id.</summary>
    public const string QueryParameter = "filter";

    /// <summary>The most targets held at once; the oldest is dropped first.</summary>
    public const int MaxPending = 100;

    private static readonly TimeSpan Expiry = TimeSpan.FromSeconds(30);

    private sealed record Pending(string Id, MovieFilterNavigationTarget Target, DateTimeOffset SetAt);

    private readonly Lock gate = new();

    // Oldest first.
    private readonly List<Pending> pending = [];

    /// <summary>Opens the Movies grid filtered by one studio, genre or code prefix. Like the other setters, returns the
    /// address to navigate to.</summary>
    public string SetPendingFilter(string? studio = null, string? genre = null, string? codePrefix = null) =>
        SetPendingFilter(new MovieFilterNavigationTarget(studio, genre, codePrefix));

    public string SetPendingFilter(MovieFilterNavigationTarget target) => Add(target);

    /// <summary>Opens the Movies page's r18.dev catalog browse narrowed to one series or label.</summary>
    public string SetPendingCatalogFilter(R18DevCatalogRef? series = null, R18DevCatalogRef? label = null) =>
        Add(new MovieFilterNavigationTarget(CatalogSeries: series, CatalogLabel: label));

    /// <summary>Opens the Movies grid filtered by one actor tag.</summary>
    public string SetPendingActorTagFilter(int actorTagId) => Add(new MovieFilterNavigationTarget(ActorTagId: actorTagId));

    /// <summary>Opens the Movies grid filtered by one content type (clicked on a movie's detail page).</summary>
    public string SetPendingContentTypeFilter(MovieContentType contentType) => Add(new MovieFilterNavigationTarget(ContentType: contentType));

    /// <summary>The target kept under <paramref name="id"/>, or null when there is none (never set, consumed or expired).
    /// It stays, for the interactive render that follows a prerender.</summary>
    public MovieFilterNavigationTarget? PeekPendingFilter(string? id)
    {
        lock (gate)
        {
            DropExpired();
            return pending.Find(p => p.Id == id)?.Target;
        }
    }

    /// <summary>As <see cref="PeekPendingFilter"/>, and forgets the target.</summary>
    public MovieFilterNavigationTarget? ConsumePendingFilter(string? id)
    {
        lock (gate)
        {
            var target = PeekPendingFilter(id);
            pending.RemoveAll(p => p.Id == id);
            return target;
        }
    }

    private string Add(MovieFilterNavigationTarget target)
    {
        var id = RandomNumberGenerator.GetHexString(16, lowercase: true);
        lock (gate)
        {
            DropExpired();
            if (pending.Count >= MaxPending) pending.RemoveAt(0);
            pending.Add(new Pending(id, target, timeProvider.GetUtcNow()));
        }
        return $"/?{QueryParameter}={id}";
    }

    private void DropExpired()
    {
        var now = timeProvider.GetUtcNow();
        pending.RemoveAll(p => now - p.SetAt > Expiry);
    }
}
