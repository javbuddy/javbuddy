using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Statistics;

namespace Javbuddy.Services.Mcp;

/// <summary>Builds the MCP-only results (<c>McpContracts.cs</c>) from the REST contracts and entities. Pure.</summary>
public static class McpMappers
{
    /// <summary>The value of each metadata field update_movie_metadata edits or apply_movie_metadata applies, by the
    /// name the tool takes: the stored field, not the display title <see cref="MovieDetail.Title"/> falls back to.</summary>
    private static readonly IReadOnlyDictionary<string, Func<Movie, string?>> MetadataFields =
        new Dictionary<string, Func<Movie, string?>>(StringComparer.OrdinalIgnoreCase)
        {
            ["manualTitle"] = m => m.Title,
            ["title"] = m => m.MetaTitle,
            ["originalTitle"] = m => m.MetaOriginalTitle,
            ["releaseDate"] = m => m.MetaReleaseDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["studio"] = m => m.MetaStudio,
            ["label"] = m => m.MetaLabel,
            ["series"] = m => m.MetaSeries,
            ["director"] = m => m.MetaDirector,
            ["description"] = m => m.MetaDescription,
            ["contentType"] = m => ApiEnum.Name(ApiMappers.ToApiContentType(m.ContentType)),
            ["runtime"] = m => m.MetaRuntimeMinutes?.ToString(CultureInfo.InvariantCulture),
            ["cast"] = m => m.MetaActresses,
            ["genres"] = m => m.MetaGenres,
            ["cover"] = m => m.MetaCoverUrl,
        };

    /// <summary>The drifts list_movies' <c>nfoDrift</c> stands for; null, for no filter, when it was left out.</summary>
    public static IReadOnlyCollection<ApiNfoDrift>? ToApiNfoDrifts(McpNfoDrift? drift) => drift switch
    {
        null => null,
        McpNfoDrift.Any => [.. Enum.GetValues<ApiNfoDrift>().Where(k => k != ApiNfoDrift.None)],
        McpNfoDrift.None => [ApiNfoDrift.None],
        McpNfoDrift.JavbuddyChanged => [ApiNfoDrift.JavbuddyChanged],
        McpNfoDrift.ExternalEdit => [ApiNfoDrift.ExternalEdit],
        McpNfoDrift.BothChanged => [ApiNfoDrift.BothChanged],
        McpNfoDrift.Unreadable => [ApiNfoDrift.Unreadable],
        _ => throw new ArgumentOutOfRangeException(nameof(drift), drift, null),
    };

    /// <summary>The area GET /statistics/{area} has under the same name; null for <c>watched</c>, which it doesn't have.</summary>
    public static StatisticsArea? ToStatisticsArea(McpStatisticsArea area) => area switch
    {
        McpStatisticsArea.Overview => StatisticsArea.Overview,
        McpStatisticsArea.Storage => StatisticsArea.Storage,
        McpStatisticsArea.Library => StatisticsArea.Library,
        McpStatisticsArea.Actors => StatisticsArea.Actors,
        McpStatisticsArea.Scenes => StatisticsArea.Scenes,
        McpStatisticsArea.Watched => null,
        _ => throw new ArgumentOutOfRangeException(nameof(area), area, null),
    };

    public static McpLibraryStatistics ToLibraryStatistics(McpStatisticsArea area, LibraryStatistics stats) =>
        new(area, stats.ComputedAt, stats.Overview, stats.Storage, stats.Library, stats.Actors, stats.Scenes);

    /// <summary>The figures the Watched tab shows, each list cut like the other areas'.</summary>
    public static McpWatchedStatistics ToWatchedStatistics(WatchedStatistics stats)
    {
        return new(
            stats.Seconds,
            stats.ClipSeconds,
            stats.Plays,
            stats.ClipPlays,
            stats.LocalMovies,
            stats.Watched,
            ApiMappers.Utc(stats.Since),
            First(stats.Most.ByPlays, m => new McpWatchedMoviePlays(m.MovieId, m.Code, (int)m.Value)),
            First(stats.Most.ByTime, m => new McpWatchedMovieTime(m.MovieId, m.Code, m.Value)),
            First(stats.Clips.Scenes, ToClip),
            First(stats.Clips.Highlights, ToClip),
            First(stats.Clips.Apexes, ToClip),
            First(stats.Actors.ByPlays, a => new McpWatchedActorPlays(a.Id, a.Name, (int)a.Value)),
            First(stats.Actors.ByTime, a => new McpWatchedActorTime(a.Id, a.Name, a.Value)));

        static McpWatchedClip ToClip(PlayedClip c) => new(c.Id, c.MovieId, c.Code, c.Title, c.StartSeconds, c.Plays);

        static List<TTo> First<TFrom, TTo>(IEnumerable<TFrom> items, Func<TFrom, TTo> map) => [.. items.Take(ApiStatisticsOperations.MaxEntries).Select(map)];
    }

    public static McpPlay ToPlay(Play play) => new(play.Code, play.Title, play.MovieId, ToPlayKind(play.Kind), ApiMappers.Utc(play.StartedAt), play.Seconds);

    public static McpPlayKind ToPlayKind(PlaybackKind kind) => kind switch
    {
        PlaybackKind.Movie => McpPlayKind.Movie,
        PlaybackKind.Scene => McpPlayKind.Scene,
        PlaybackKind.Highlight => McpPlayKind.Highlight,
        PlaybackKind.Apex => McpPlayKind.Apex,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    public static McpMovieState ToMovieState(MovieDetail movie) => new(
        movie.Id,
        movie.Code,
        movie.Title,
        movie.Status,
        movie.IsFavorite,
        [.. movie.Tags.Select(t => new McpMovieTag(t.Id, t.Label))],
        [.. movie.Cast.Select(c => new McpCastName(c.Name, c.ActorId))],
        movie.Review,
        movie.NfoDrift,
        movie.WebUrl);

    public static McpCatalogRelease ToCatalogRelease(CatalogReleaseDetail release, CatalogRelated related) => new(
        release.Code,
        release.Title,
        release.OriginalTitle,
        release.Description,
        release.ReleaseDate,
        release.RuntimeMinutes,
        release.Studio,
        release.Label,
        release.Series,
        release.Director,
        release.Actresses,
        release.Genres,
        release.PosterUrl,
        release.TrailerUrl,
        release.GalleryUrls,
        release.Status,
        release.MovieId,
        release.MatchedCode,
        release.WebUrl,
        [.. related.Items.Select(r => new McpRelatedRelease(r.Code, r.Title, r.ReleaseDate, r.Status))],
        related.Total);

    /// <summary>Each of <paramref name="fields"/> (metadata field names, as the tools take them) with its value on
    /// <paramref name="movie"/>, blank as null, keyed by its canonical name. An unknown name is left out.</summary>
    public static IReadOnlyDictionary<string, string?> MetadataFieldValues(Movie movie, IEnumerable<string> fields)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var name in fields)
        {
            var key = MetadataFields.Keys.FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
            if (key is not null)
            {
                var value = MetadataFields[key](movie);
                values[key] = string.IsNullOrWhiteSpace(value) ? null : value;
            }
        }
        return values;
    }

    /// <summary>A PATCH body of the given fields: each null one is left out (unchanged), an empty one sent as null
    /// (cleared).</summary>
    public static JsonElement ToBody(IReadOnlyDictionary<string, string?> fields) => JsonSerializer.SerializeToElement(ToBodyObject(fields));

    /// <summary><see cref="ToBody"/> as an object a tool can add its non-text fields to.</summary>
    public static JsonObject ToBodyObject(IReadOnlyDictionary<string, string?> fields)
    {
        var body = new JsonObject();
        foreach (var (name, value) in fields)
        {
            if (value is null) continue;
            body[name] = value.Length == 0 ? null : value;
        }
        return body;
    }
}
