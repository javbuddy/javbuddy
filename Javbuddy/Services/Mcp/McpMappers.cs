using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Javbuddy.Models;
using Javbuddy.Services.Api;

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
