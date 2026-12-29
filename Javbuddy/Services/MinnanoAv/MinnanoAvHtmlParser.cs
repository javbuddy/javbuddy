using System.Globalization;
using System.Text.RegularExpressions;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.MinnanoAv;

public static partial class MinnanoAvHtmlParser
{
    private const string DefaultBaseUrl = "https://www.minnano-av.com";

    [GeneratedRegex(
        @"<td><a href=""(?<path>actress\d+\.html)[^""]*""><img src=""(?<img>[^""]+)""[^>]*/?></a></td>\s*<td class=""details"">(?<content>.*?)</td>\s*<td>",
        RegexOptions.Singleline, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex SearchResultRowRegex();

    [GeneratedRegex(@"<h2 class=""ttl""><a[^>]*>(?<name>.*?)</a></h2>", RegexOptions.Singleline, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex SearchResultNameRegex();

    [GeneratedRegex(@"<p class=""furi"">(?<line>[^<]*)</p>", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex FuriLineRegex();

    // The search page's title, heading and breadcrumb all say 検索結果 ("search results"), and the heading counts them:
    // <h1>「美帆」のAV女優検索結果 <span>4,996 件</span></h1>
    private const string SearchPageMarker = "検索結果";

    [GeneratedRegex(SearchPageMarker + @"\s*<span>\s*(?<count>[0-9,]+)\s*件", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex SearchResultCountRegex();

    [GeneratedRegex(@"<table[^>]*class=""tbllist actress""[^>]*>(?<rows>.*?)</table>", RegexOptions.Singleline, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex SearchResultTableRegex();

    [GeneratedRegex(@"actress\d+\.html", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex PerformerLinkRegex();

    // Detail page header, e.g. <td><h2>通野未帆 （とおのみほ / Tohno Miho）</h2></td>
    // or <td><h2>みさ（同人モデル） （みさ / Misa）</h2></td>
    // A reading the site doesn't have is left empty: （みさ / ） or （ / ）.
    [GeneratedRegex(@"<td><h2>(?<kanji>[^<]+?)\s*[（(](?<kana>[^\s/()（）<]*)\s*/\s*(?<romaji>[^()（）<]*)[)）]</h2></td>", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex DetailHeaderRegex();

    [GeneratedRegex(@"<span>別名</span><p>(?<name>[^<]+?)(?:\s*[（(][^<()（）/]*/[^<()（）]*[)）])?\s*(?=<|$)", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex AliasRegex();

    [GeneratedRegex(@"<span>生年月日</span><p>(?<y>\d{4})年(?<m>\d{1,2})月(?<d>\d{1,2})日", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex BirthDateRegex();

    [GeneratedRegex(@"<span>サイズ</span><p>(?<content>.*?)</p>", RegexOptions.Singleline, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex SizeLineRegex();

    [GeneratedRegex(@"T(?<height>\d+)", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex HeightRegex();

    [GeneratedRegex(@"B(?<bust>\d+)(?:\([^)]*?(?<cup>[A-Za-z])カップ[^)]*\))?", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex BustCupRegex();

    [GeneratedRegex(@"W(?<waist>\d+)", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex WaistRegex();

    [GeneratedRegex(@"H(?<hips>\d+)", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex HipsRegex();

    // The actress's own applied tags (distinct from the "AV女優 人気のタグ" sidebar widget, which
    // lists the site's globally popular tags — including "引退" — identically on every actress
    // page regardless of that actress's own status, and isn't a per-actress signal at all). A
    // "引退" chip inside THIS scoped block is the most reliable retirement signal on this site —
    // the AV出演期間 (active years) line doesn't always get an end year filled in even for a
    // retired performer.
    [GeneratedRegex(@"<span>タグ</span>\s*<div class=""tagarea"">(?<tags>.*?)</div>", RegexOptions.Singleline, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex ProfileTagsRegex();

    [GeneratedRegex(@"<meta property=""og:image"" content=""(?<img>[^""]+)""", RegexOptions.None, ScraperDefaults.RegexTimeoutMilliseconds)]
    private static partial Regex OgImageRegex();

    public static IReadOnlyList<MinnanoAvSearchResult> ParseSearchResults(string html, string baseUrl = DefaultBaseUrl)
    {
        var results = new List<MinnanoAvSearchResult>();
        var matches = SearchResultRowRegex().Matches(html);

        foreach (Match match in matches)
        {
            var path = match.Groups["path"].Value;
            var content = match.Groups["content"].Value;

            var nameMatch = SearchResultNameRegex().Match(content);
            if (!nameMatch.Success) continue;

            var name = HtmlTextHelper.CleanText(nameMatch.Groups["name"].Value);
            if (string.IsNullOrWhiteSpace(name)) continue;

            string? kana = null;
            string? romaji = null;
            var aliases = new List<string>();

            foreach (Match furiMatch in FuriLineRegex().Matches(content))
            {
                var line = HtmlTextHelper.CleanText(furiMatch.Groups["line"].Value);
                if (string.IsNullOrWhiteSpace(line)) continue;

                if ((line.StartsWith('（') || line.StartsWith('(')) && (line.EndsWith('）') || line.EndsWith(')')))
                {
                    var alias = line[1..^1].Trim();
                    if (!string.IsNullOrWhiteSpace(alias)) aliases.Add(alias);
                }
                else if (kana is null && line.Contains('/'))
                {
                    var parts = line.Split('/', 2, StringSplitOptions.TrimEntries);
                    kana = parts[0];
                    romaji = parts.Length > 1 ? parts[1] : null;
                }
            }

            var imgSrc = HtmlTextHelper.ResolveUrl(match.Groups["img"].Value, baseUrl);

            results.Add(new MinnanoAvSearchResult(
                Name: name,
                Kana: kana,
                Romaji: romaji,
                PathOrUrl: path,
                ImageUrl: imgSrc,
                DebutInfo: null,
                IsExactMatch: false,
                KnownAliases: aliases));
        }

        return results;
    }

    /// <summary>Whether a page <see cref="ParseSearchResults"/> found nothing on is the site's search page without a hit,
    /// rather than an unknown page or a list of performers in markup it doesn't know. The result count decides, else the
    /// result table (other performers can be linked outside it). A page with neither, as the site had in 2016, only has its
    /// title to go by: <paramref name="byTitleOnly"/> is set then, and any performer link makes it an unknown one.</summary>
    public static bool IsEmptySearchPage(string html, out bool byTitleOnly)
    {
        byTitleOnly = false;
        var count = SearchResultCountRegex().Match(html);
        if (count.Success) return count.Groups["count"].Value.All(c => c is '0' or ',');

        var table = SearchResultTableRegex().Match(html);
        if (table.Success) return !PerformerLinkRegex().IsMatch(table.Groups["rows"].Value);

        return byTitleOnly = html.Contains(SearchPageMarker, StringComparison.Ordinal) && !PerformerLinkRegex().IsMatch(html);
    }

    /// <summary>Null when the page isn't a performer's profile.</summary>
    public static MinnanoAvPerformerDetail? ParsePerformerDetail(string html, string pathOrUrl, string baseUrl = DefaultBaseUrl)
    {
        if (string.IsNullOrWhiteSpace(html)) return null;

        var headerMatch = DetailHeaderRegex().Match(html);
        if (!headerMatch.Success) return null;

        var detail = new MinnanoAvPerformerDetail
        {
            PathOrUrl = pathOrUrl,
            Name = HtmlTextHelper.CleanText(headerMatch.Groups["kanji"].Value),
            Kana = HtmlTextHelper.CleanText(headerMatch.Groups["kana"].Value).TrimToNull(),
            Romaji = HtmlTextHelper.CleanText(headerMatch.Groups["romaji"].Value).TrimToNull(),
            ImageUrl = ParseOgImage(html, baseUrl)
        };

        var sizeMatch = SizeLineRegex().Match(html);
        if (sizeMatch.Success)
        {
            var sizeContent = sizeMatch.Groups["content"].Value;

            var heightMatch = HeightRegex().Match(sizeContent);
            if (heightMatch.Success && int.TryParse(heightMatch.Groups["height"].Value, out var height))
            {
                detail.HeightCm = height;
            }

            var bustCupMatch = BustCupRegex().Match(sizeContent);
            if (bustCupMatch.Success)
            {
                if (int.TryParse(bustCupMatch.Groups["bust"].Value, out var bust)) detail.Bust = bust;
                if (bustCupMatch.Groups["cup"].Success) detail.CupSize = ActorPhysicalAttributesHelper.StandardCupSizeOrNull(bustCupMatch.Groups["cup"].Value);
            }

            var waistMatch = WaistRegex().Match(sizeContent);
            if (waistMatch.Success && int.TryParse(waistMatch.Groups["waist"].Value, out var waist))
            {
                detail.Waist = waist;
            }

            var hipsMatch = HipsRegex().Match(sizeContent);
            if (hipsMatch.Success && int.TryParse(hipsMatch.Groups["hips"].Value, out var hips))
            {
                detail.Hips = hips;
            }
        }

        var birthMatch = BirthDateRegex().Match(html);
        if (birthMatch.Success)
        {
            // The site has impossible dates (February 31, year 0): only the date is left out then.
            var date = $"{birthMatch.Groups["y"].Value}-{birthMatch.Groups["m"].Value}-{birthMatch.Groups["d"].Value}";
            if (DateTime.TryParseExact(date, "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out var birthDate))
            {
                detail.BirthDate = birthDate;
            }
        }

        var tagsMatch = ProfileTagsRegex().Match(html);
        // Without the tag block nothing is known either way.
        detail.IsRetired = tagsMatch.Success ? tagsMatch.Groups["tags"].Value.Contains("引退") : null;

        foreach (Match aliasMatch in AliasRegex().Matches(html))
        {
            var alias = HtmlTextHelper.CleanText(aliasMatch.Groups["name"].Value);
            if (string.IsNullOrWhiteSpace(alias)) continue;
            if (string.Equals(alias, detail.Name, StringComparison.OrdinalIgnoreCase)) continue;
            if (!detail.Aliases.Contains(alias, StringComparer.OrdinalIgnoreCase))
            {
                detail.Aliases.Add(alias);
            }
        }

        return detail;
    }

    /// <summary>Extracts the OGP thumbnail so an already-fetched exact-match detail page can
    /// still surface an image on its synthesized search result card.</summary>
    public static string? ParseOgImage(string html, string baseUrl = DefaultBaseUrl)
    {
        var match = OgImageRegex().Match(html);
        return match.Success ? HtmlTextHelper.ResolveUrl(match.Groups["img"].Value, baseUrl) : null;
    }

}
