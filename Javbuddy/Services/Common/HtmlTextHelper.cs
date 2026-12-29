using System.Net;
using System.Text.RegularExpressions;

namespace Javbuddy.Services.Common;

/// <summary>Text helpers shared by the HTML-scraping parsers (MinnanoAv).</summary>
public static partial class HtmlTextHelper
{
    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex StripHtmlRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    /// <summary>Strips tags, decodes entities and collapses whitespace runs to single spaces.</summary>
    public static string CleanText(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var stripped = StripHtmlRegex().Replace(raw, " ");
        var decoded = WebUtility.HtmlDecode(stripped);
        return WhitespaceRegex().Replace(decoded, " ").Trim();
    }

    /// <summary>Returns absolute URLs unchanged and joins relative ones onto <paramref name="baseUrl"/>.</summary>
    public static string? ResolveUrl(string? relativeOrAbsolute, string baseUrl)
    {
        if (string.IsNullOrWhiteSpace(relativeOrAbsolute)) return null;
        if (relativeOrAbsolute.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            relativeOrAbsolute.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return relativeOrAbsolute;
        }

        return $"{baseUrl.TrimEnd('/')}/{relativeOrAbsolute.TrimStart('/')}";
    }

    /// <summary>The address of a page linked from a scraped one, for a request to the configured site: a relative link is
    /// joined onto <paramref name="baseUrl"/>, and an absolute one to the same host keeps only its path, so scheme and port
    /// stay the configured ones. Null for a link to another host, which a scraped page must not make Javbuddy request.</summary>
    public static string? ResolvePageUrl(string pathOrUrl, string baseUrl)
    {
        var url = ResolveUrl(pathOrUrl.Trim(), baseUrl);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var page) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var site)) return null;
        return string.Equals(page.Host, site.Host, StringComparison.OrdinalIgnoreCase)
            ? site.GetLeftPart(UriPartial.Authority) + page.PathAndQuery
            : null;
    }
}
