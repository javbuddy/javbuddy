using Javbuddy.Components.Pages.MoviesSections;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;

namespace Javbuddy.Components.Pages.ActorDetailSections;

/// <summary>The filmography's first window, as Actor Detail hands it from the prerender to the interactive render,
/// which shows it until it has loaded the whole filmography. Only the cards' fields, like the Movies page's
/// (<see cref="MoviesPersistedState"/>).</summary>
public sealed record PersistedFilmography(
    string RouteName, List<MoviesPersistedState.PersistedMovie> Movies, int Start, MovieStatusCounts Counts, List<string> DownloadingCodes)
{
    /// <summary>What <see cref="ToBytes"/> may come to. It shares the circuit's 128 KB start message (Program.cs) with
    /// the page's header and the photo gallery's 32 KB of JSON, and base64 encoding along the way more than doubles it.</summary>
    public const int BudgetBytes = 20 * 1024;

    public static PersistedFilmography From(string routeName, ActorFilmographyWindow window, IReadOnlySet<string> downloadingCodes) => new(
        routeName,
        window.Movies.Select(MoviesPersistedState.PersistedMovie.FromMovie).ToList(),
        window.Start,
        window.Counts,
        // Only those the window shows: the torrent queue has no limit.
        window.Movies.Select(m => m.Code).OfType<string>().Where(downloadingCodes.Contains).ToList());

    public ActorFilmographyWindow ToWindow() => new(Movies.Select(m => m.ToMovie()).ToList(), Start, Counts);

    /// <summary>Null when it is over <see cref="BudgetBytes"/>: the interactive render then starts with the placeholder.</summary>
    public byte[]? ToBytes() => CompressedJson.ToBytes(this) is { Length: <= BudgetBytes } bytes ? bytes : null;
}
