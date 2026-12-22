using System.Text;
using System.Text.RegularExpressions;
using Javbuddy.Models;
using Javbuddy.Services.MediaServer;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.Jellyfin;

/// <summary>Picks the Jellyfin/MediaServer item that is a movie and applies it onto the Movie's Jellyfin* link fields —
/// the "Open in Jellyfin" link only; it does not decide ownership (the local library does) and carries no
/// metadata (that comes from the local file-based source, see Services/LocalLibrary, or javinizer-go).</summary>
public static class JellyfinMetadataMapper
{
    /// <summary>The search hit that really is <paramref name="code"/>, or null. Jellyfin's search is a substring match on
    /// the name and original title, so "ABP-123" also returns "ABP-1234 …"; only an item carrying the code as a whole
    /// token counts. One whose file path has it wins over one that only names it in a title.</summary>
    public static MediaServerItemDto? FindMatch(IReadOnlyList<MediaServerItemDto>? items, string? code)
    {
        if (items is not { Count: > 0 } || CodePattern(code) is not { } pattern) return null;

        bool Has(string? text) => text is not null && Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        var linkable = items.Where(i => !string.IsNullOrWhiteSpace(i.Id)).ToList();
        return linkable.FirstOrDefault(i => Has(i.Path))
            ?? linkable.FirstOrDefault(i => Has(i.Name) || Has(i.OriginalTitle));
    }

    /// <summary>The code's runs of letters and of digits, with any or no separator between them (separators
    /// don't count in a code, see <see cref="CodeNormalization.Normalize"/>) and no ASCII letter or digit on either side.
    /// Japanese text may follow directly, as in "ABP-123美少女".</summary>
    private static string? CodePattern(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;

        var pattern = new StringBuilder("(?<![A-Za-z0-9])");
        char? previous = null;
        var separated = false;
        foreach (var c in code)
        {
            if (!char.IsLetterOrDigit(c))
            {
                separated = true;
                continue;
            }
            if (previous is { } p && (separated || char.IsDigit(p) != char.IsDigit(c))) pattern.Append(@"[-_\s]*");
            pattern.Append(c);
            previous = c;
            separated = false;
        }
        return previous is null ? null : pattern.Append("(?![A-Za-z0-9])").ToString();
    }

    public static void ApplyMatch(Movie movie, MediaServerItemDto item)
    {
        movie.JellyfinItemId = item.Id;
        movie.JellyfinServerId = item.ServerId;
        movie.JellyfinCheckedAt = DateTime.UtcNow;
        movie.JellyfinRetryAt = null;
    }
}
