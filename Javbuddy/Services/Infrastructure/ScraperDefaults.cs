namespace Javbuddy.Services.Infrastructure;

/// <summary>Request defaults shared by the HTML-scraping clients.</summary>
public static class ScraperDefaults
{
    public const string BrowserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    /// <summary>Cap for one scraped page. Real ones are 50 KB to a few hundred KB.</summary>
    public const long MaxPageBytes = 5 * 1024 * 1024;

    /// <summary>How long one regex match over a scraped page may take. Real pages match in milliseconds; this only stops
    /// markup that sends a pattern into runaway backtracking.</summary>
    public const int RegexTimeoutMilliseconds = 5000;
}
