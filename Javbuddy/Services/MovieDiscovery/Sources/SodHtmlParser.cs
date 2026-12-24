using System.Net;
using System.Text.RegularExpressions;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.MovieDiscovery.Sources;

/// <summary>Parses SOD Create's new release pages on www.sod.co.jp: <c>/newreleases/</c>, one page per release date, and
/// <c>/vr-newreleases/</c>, one page per month. Both use the same markup for a title.</summary>
public static partial class SodHtmlParser
{
    public const string BaseUrl = "https://www.sod.co.jp";

    public const string Studio = "SOD Create";

    // "<h1>2026年12月22日 新作AV配信情報</h1>", or without a day on a VR page: "2026年12月 新作アダルトVR動画配信情報".
    [GeneratedRegex(@"<div class=""pageTitle"">\s*<h1>\s*(?<y>\d{4})年(?<m>\d{1,2})月(?:(?<d>\d{1,2})日)?", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex PageDateRegex();

    // One title, up to the next one. The id is its code, e.g. "START-695" or "3DSVR-2055".
    [GeneratedRegex(@"<div class=""data_list"" id=""(?<code>[A-Za-z0-9]+-[0-9]+)"">(?<body>.*?)(?=<div class=""data_list""|<div class=""btn_base_footer""|\z)", RegexOptions.Singleline, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex ItemRegex();

    [GeneratedRegex(@"<img src=""(?<cover>[^""]+)""", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex CoverRegex();

    [GeneratedRegex(@"<h3>(?<title>[^<]+)</h3>", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex TitleRegex();

    // The cast, separated by spaces. Left out when the site credits nobody.
    [GeneratedRegex(@"<h1>(?<names>[^<]+)</h1>", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex CastRegex();

    // A title that comes out later than the rest of its page, e.g. "<p class="comment">12月29日配信開始</p>".
    [GeneratedRegex(@"<p class=""comment"">\s*(?<m>\d{1,2})月(?<d>\d{1,2})日配信開始", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex OwnDateRegex();

    /// <param name="today">The date in Japan; a title dated after it is upcoming.</param>
    public static IReadOnlyList<DiscoveredMovieItem> ParseListing(string html, DateTime today)
    {
        var page = PageDateRegex().Match(html);
        var items = new List<DiscoveredMovieItem>();
        foreach (Match item in ItemRegex().Matches(html))
        {
            var body = item.Groups["body"].Value;
            var code = item.Groups["code"].Value.ToUpperInvariant();
            var title = TitleRegex().Match(body);
            var cover = CoverRegex().Match(body);
            var releaseDate = ReleaseDate(page, OwnDateRegex().Match(body));
            items.Add(new DiscoveredMovieItem(
                code,
                title.Success ? WebUtility.HtmlDecode(title.Groups["title"].Value).Trim() : code,
                Studio,
                cover.Success ? new Uri(new Uri(BaseUrl), WebUtility.HtmlDecode(cover.Groups["cover"].Value)).AbsoluteUri : null,
                [],
                ParseCast(body),
                releaseDate,
                IsUpcoming: releaseDate > today));
        }
        return items;
    }

    private static List<string> ParseCast(string body)
    {
        var cast = CastRegex().Match(body);
        return cast.Success
            ? WebUtility.HtmlDecode(cast.Groups["names"].Value)
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) // any white space, the full-width space included
                .Distinct(StringComparer.Ordinal)
                .ToList()
            : [];
    }

    /// <summary>The title's own date when it has one, else the page's; null when only the month is known.</summary>
    private static DateTime? ReleaseDate(Match page, Match own)
    {
        if (!page.Success) return null;

        var year = int.Parse(page.Groups["y"].Value);
        var month = int.Parse(page.Groups["m"].Value);
        if (own.Success)
        {
            // It names no year: a month before the page's own is in the next one.
            var ownMonth = int.Parse(own.Groups["m"].Value);
            return ToDate(ownMonth < month ? year + 1 : year, ownMonth, int.Parse(own.Groups["d"].Value));
        }
        return page.Groups["d"].Success ? ToDate(year, month, int.Parse(page.Groups["d"].Value)) : null;
    }

    private static DateTime? ToDate(int year, int month, int day) =>
        month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month) ? new DateTime(year, month, day) : null;
}
