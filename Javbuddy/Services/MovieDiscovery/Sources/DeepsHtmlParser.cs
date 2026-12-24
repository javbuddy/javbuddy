using System.Net;
using System.Text.RegularExpressions;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.MovieDiscovery.Sources;

/// <summary>Parses deeps.net: the works list (<c>/item/</c>), which names the new and recent titles, and a title's own page
/// (<c>/item/detail.php?dvmm-476</c>), which has everything else.</summary>
public static partial class DeepsHtmlParser
{
    /// <summary>The folder both pages are in, which their image addresses are relative to.</summary>
    public const string ItemsUrl = "https://deeps.net/item/";

    public const string Studio = "Deeps";

    [GeneratedRegex(@"<a href=""detail\.php\?(?<slug>[a-z0-9]+-[0-9]+)""", RegexOptions.IgnoreCase, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex ListedSlugRegex();

    // The page's own title has the class "shinsaku" (new), "junshinsaku" (recent) or another one for an older title.
    [GeneratedRegex(@"<h1[^>]*>(?<title>[^<]+)</h1>", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"<th>発売日</th>\s*<td>\s*(?<y>\d{4})\.(?<m>\d{1,2})\.(?<d>\d{1,2})", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex ReleaseDateRegex();

    [GeneratedRegex(@"<figure class=""jacket"">\s*<img[^>]*?\ssrc=""(?<cover>[^""]+)""", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex CoverRegex();

    [GeneratedRegex(@"<img src=""(?<image>sample/[^""]+)""", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex GalleryImageRegex();

    [GeneratedRegex(@"<th>出演</th>\s*<td>(?<body>.*?)</td>", RegexOptions.Singleline, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex CastRegex();

    // The list ends with an empty link.
    [GeneratedRegex(@"<a href=""index\.php\?w_[^""]*"">(?<name>[^<]+)</a>", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex PerformerRegex();

    // A number of unnamed performers in place of names, e.g. "仲良し夫婦３組" ("3 happy couples") or "女子大生３組12人".
    [GeneratedRegex(@"\d+(?:名|人|組)$", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex HeadcountRegex();

    /// <summary>The listed titles' page names (their codes in lower case, e.g. <c>dvmm-476</c>), in the site's order.</summary>
    public static IReadOnlyList<string> ParseListing(string html) =>
        ListedSlugRegex().Matches(html)
            .Select(match => match.Groups["slug"].Value)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>The title on its own page, or null when the page doesn't have one.</summary>
    /// <param name="today">The date in Japan; a title dated after it is upcoming.</param>
    public static DiscoveredMovieItem? ParseDetail(string slug, string html, DateTime today)
    {
        var title = TitleRegex().Match(html);
        if (!title.Success) return null;

        var cover = CoverRegex().Match(html);
        var releaseDate = ParseReleaseDate(html);
        return new DiscoveredMovieItem(
            slug.ToUpperInvariant(),
            WebUtility.HtmlDecode(title.Groups["title"].Value).Trim(),
            Studio,
            cover.Success ? ToAbsolute(cover.Groups["cover"].Value) : null,
            GalleryImageRegex().Matches(html)
                .Select(match => ToAbsolute(match.Groups["image"].Value))
                .Distinct(StringComparer.Ordinal)
                .Take(40)
                .ToList(),
            ParseCast(html),
            releaseDate,
            IsUpcoming: releaseDate > today);
    }

    private static List<string> ParseCast(string html) =>
        PerformerRegex().Matches(CastRegex().Match(html).Groups["body"].Value)
            .Select(match => WebUtility.HtmlDecode(match.Groups["name"].Value).Trim())
            .Where(name => name.Length > 0 && !HeadcountRegex().IsMatch(name))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private static DateTime? ParseReleaseDate(string html)
    {
        var match = ReleaseDateRegex().Match(html);
        if (!match.Success) return null;

        var (year, month, day) = (int.Parse(match.Groups["y"].Value), int.Parse(match.Groups["m"].Value), int.Parse(match.Groups["d"].Value));
        return year >= 1 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month) ? new DateTime(year, month, day) : null;
    }

    private static string ToAbsolute(string src) => new Uri(new Uri(ItemsUrl), WebUtility.HtmlDecode(src)).AbsoluteUri;
}
