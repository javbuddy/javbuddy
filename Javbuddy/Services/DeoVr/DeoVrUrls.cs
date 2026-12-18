namespace Javbuddy.Services.DeoVr;

/// <summary>The /deovr routes and the absolute URLs the JSON points DeoVR at, all on
/// the address DeoVR's own request came in on (baseUrl, from <see cref="Javbuddy.Services.Infrastructure.RequestBaseUrl"/>).</summary>
public static class DeoVrUrls
{
    public const string Root = "/deovr";

    public static string Video(string baseUrl, int movieId) => $"{baseUrl}{Root}/movies/{movieId}";

    public static string Thumbnail(string baseUrl, int movieId) => $"{baseUrl}{Root}/thumb/{movieId}";

    /// <summary>The timeline mosaic of the movie's trickplay set with this identity. The
    /// identity is in the path so a replaced set gets a new URL, rather than DeoVR showing a cached
    /// mosaic of the old file.</summary>
    public static string Timeline(string baseUrl, int movieId, string identity) =>
        $"{baseUrl}{Root}/timeline/{movieId}/{identity}/{DeoVrTimeline.FileName}";

    /// <summary>One version's stream; the file name ends the URL so a player sees its extension.</summary>
    public static string Stream(string baseUrl, int movieId, int fileId, string fileName) =>
        $"{baseUrl}{Root}/stream/{movieId}/{fileId}/{Uri.EscapeDataString(fileName)}";

    /// <summary>One of the movie's subtitles, by its index among the main file's siblings.</summary>
    public static string Subtitle(string baseUrl, int movieId, int index) =>
        $"{baseUrl}{Root}/subtitles/{movieId}/{index}";
}
