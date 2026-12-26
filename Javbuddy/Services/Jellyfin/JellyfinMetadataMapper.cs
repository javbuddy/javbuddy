using System.Text;
using System.Text.RegularExpressions;
using Javbuddy.Models;
using Javbuddy.Services.MediaServer;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.Jellyfin;

/// <summary>Picks the Jellyfin/MediaServer item that is a movie and applies it onto the Movie's Jellyfin* link fields —
/// the "Open in Jellyfin" link only; it does not decide ownership (the local library does) and carries no
/// metadata (that comes from the local file-based source, see Services/LocalLibrary, or javinizer-go).</summary>
public static partial class JellyfinMetadataMapper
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

    /// <summary>Whether a linked item is certainly another movie than <paramref name="code"/>: it carries the code only as
    /// part of a longer one ("ABP-1234" or "XABP-123" for "ABP-123"), which is what Jellyfin's substring search can find by
    /// mistake. An item with the code in another spelling ("118abp00123", "ABP-123A"), with no recognizable code or
    /// without a path isn't: it may well be the right one. Letters in front alone don't settle it either, because a site's
    /// name can be glued on ("siteABP-123"), unless <paramref name="ownedCodes"/>, the codes of the other movies that have
    /// a file, has that longer code.</summary>
    public static bool IsAnotherMovie(MediaServerItemDto item, string? code, IReadOnlyCollection<string> ownedCodes)
    {
        if (string.IsNullOrWhiteSpace(item.Path) || FindMatch([item], code) is not null) return false;

        var runs = CodeRunRegex().Matches(code ?? "").Select(m => m.Value).ToList();
        if (runs.Count < 2) return false;

        string[] texts = [item.Path, item.Name ?? "", item.OriginalTitle ?? ""];
        bool AnyMatch(string pattern) => texts.Any(t => Regex.IsMatch(t, pattern, CodeOptions));

        // Leading zeros don't count, as in a content id ("abp00123").
        var parts = runs.Select(r => char.IsAsciiDigit(r[0]) ? "0*" + (r.TrimStart('0') is { Length: > 0 } digits ? digits : "0") : r).ToList();
        var before = KindOf(runs[0]);
        var after = KindOf(runs[^1]);
        // What may be the right movie is matched generously, what counts as another one strictly.
        if (AnyMatch($"(?<!{before}){string.Join("[^A-Za-z0-9]{0,3}", parts)}(?!{after})")) return false;

        var longer = $"(?<front>{before}*){string.Join(@"[-_\s]*", parts)}(?<back>{after}*)(?![A-Za-z0-9])";
        var key = CodeNormalization.GetCanonicalKey(code);
        var others = texts.SelectMany(t => Regex.Matches(t, longer, CodeOptions)).ToList();
        return others.Count > 0 && others.All(o =>
            // A distributor's prefix ("TKABP-123") makes a code longer too, but it's the same movie.
            CodeNormalization.GetCanonicalKey(o.Value) != key
            // More digits are another number, whatever is in front.
            && (o.Groups["back"].Value is { Length: > 0 } back && char.IsAsciiDigit(back[0])
                || ownedCodes.Contains(o.Groups["front"].Value + code, StringComparer.OrdinalIgnoreCase)));
    }

    private const RegexOptions CodeOptions = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private static string KindOf(string run) => char.IsAsciiDigit(run[0]) ? "[0-9]" : "[A-Za-z]";

    [GeneratedRegex("[A-Za-z]+|[0-9]+")]
    private static partial Regex CodeRunRegex();

    public static void ApplyMatch(Movie movie, MediaServerItemDto item, DateTime now)
    {
        movie.JellyfinItemId = item.Id;
        movie.JellyfinServerId = item.ServerId;
        movie.JellyfinLinkVerified = true;
        movie.JellyfinCheckedAt = now;
        movie.JellyfinRetryAt = null;
    }
}
