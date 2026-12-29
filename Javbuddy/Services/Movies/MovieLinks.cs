using System.Globalization;

namespace Javbuddy.Services.Movies;

/// <summary>The addresses of Movie Detail and of its player opened on a clip, for the pages and the <c>webUrl</c> the API
/// answers.</summary>
public static class MovieLinks
{
    public static string Movie(string code) => $"/movies/{Uri.EscapeDataString(code)}";

    public static string Scene(string code, int sceneId) => $"{Movie(code)}?scene={sceneId}";

    public static string Highlight(string code, int highlightId) => $"{Movie(code)}?highlight={highlightId}";

    /// <summary>The player at a time. An apex has no link of its own, so its clip's start stands in.</summary>
    public static string At(string code, double seconds) =>
        $"{Movie(code)}?t={seconds.ToString("0.###", CultureInfo.InvariantCulture)}";
}
