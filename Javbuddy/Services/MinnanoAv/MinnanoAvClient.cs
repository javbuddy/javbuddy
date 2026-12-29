using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Javbuddy.Data;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.MinnanoAv;

/// <summary>Both lookups throw when the site can't be asked: <see cref="ScrapeBlockedException"/> for a bot challenge,
/// <see cref="ScrapeFailedException"/> for an error status, a timeout or an unknown page, and
/// <see cref="HttpRequestException"/> when it can't be reached.</summary>
public interface IMinnanoAvClient
{
    /// <summary>The performers matching a name, ID or profile URL; empty only when the site says it has none.</summary>
    Task<IReadOnlyList<MinnanoAvSearchResult>> SearchPerformersAsync(string query, CancellationToken ct = default);

    /// <summary>A performer's profile; null only when the site has no such page (404).</summary>
    Task<MinnanoAvPerformerDetail?> GetPerformerDetailAsync(string performerPathOrUrl, CancellationToken ct = default);

    Task<bool> TestConnectionAsync(CancellationToken ct = default);
}

/// <summary>Scrapes minnano-av.com: effective settings from the single settings row, the app-wide
/// <see cref="ScrapeThrottle"/> so batch enrichment doesn't hammer the site, and a browser-like
/// <see cref="HttpClient"/> with the challenge solver as the fallback for a bot challenge.</summary>
public sealed partial class MinnanoAvClient(
    IHttpClientFactory httpClientFactory,
    IDbContextFactory<AppDbContext> dbFactory,
    ILogger<MinnanoAvClient> logger,
    IChallengeSolverClient challengeSolver,
    IConfiguration configuration,
    ScrapeThrottle throttle,
    TimeProvider timeProvider) : IMinnanoAvClient
{
    public const string DefaultBaseUrl = "https://www.minnano-av.com";
    private const int DefaultRequestDelayMs = 750;

    /// <summary>The site's name in messages, and its key in the request throttle and the challenge solver.</summary>
    private const string SourceName = "minnano-av.com";

    /// <summary>The Accept-Language values the site is requested with, in preference order.</summary>
    private static readonly StringWithQualityHeaderValue[] AcceptLanguages =
    [
        new("ja"),
        new("en-US", 0.9),
    ];

    // A search that redirects straight to a performer has already fetched and parsed their detail page; the
    // caller's GetPerformerDetailAsync for that same page takes it from here instead of fetching it a second
    // time (and waiting out another request delay). Each entry is handed out once and expires if never claimed.
    private static readonly TimeSpan RedirectedDetailLifetime = TimeSpan.FromMinutes(2);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime StoredAt, MinnanoAvPerformerDetail Detail)> redirectedDetails = new();

    private static string DetailCacheKey(string pathOrUrl) =>
        (Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var uri) ? uri.AbsolutePath : pathOrUrl).Trim().TrimStart('/');

    private void RememberRedirectedDetail(string path, MinnanoAvPerformerDetail detail)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        foreach (var stale in redirectedDetails.Where(e => now - e.Value.StoredAt > RedirectedDetailLifetime).Select(e => e.Key))
        {
            redirectedDetails.TryRemove(stale, out _);
        }
        redirectedDetails[DetailCacheKey(path)] = (now, detail);
    }

    [GeneratedRegex(@"/actress\d+\.html$", RegexOptions.IgnoreCase)]
    private static partial Regex DetailPagePathRegex();

    [GeneratedRegex(@"^/actress(\d+)\.html$", RegexOptions.IgnoreCase)]
    private static partial Regex ActressPathRegex();

    /// <summary>
    /// Extracts the actress ID when <paramref name="query"/> is a bare numeric ID or a minnano-av.com
    /// <c>actress&lt;id&gt;.html</c> URL (query string ignored); null for a name search.
    /// </summary>
    public static string? TryExtractPerformerId(string query)
    {
        var q = query.Trim();
        if (q.Length > 0 && q.All(char.IsAsciiDigit)) return q;

        if (Uri.TryCreate(q, UriKind.Absolute, out var uri)
            && uri.Host.EndsWith("minnano-av.com", StringComparison.OrdinalIgnoreCase)
            && ActressPathRegex().Match(uri.AbsolutePath) is { Success: true } m)
        {
            return m.Groups[1].Value;
        }

        return null;
    }

    public async Task<IReadOnlyList<MinnanoAvSearchResult>> SearchPerformersAsync(string query, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];

        return await ReportFailuresAsync<IReadOnlyList<MinnanoAvSearchResult>>($"performer search for '{query}'", async () =>
        {
            var (baseUrl, delayMs, useSolver) = await GetEffectiveSettingsAsync(ct);
            // An ID or detail URL goes straight to that actress's page, which the detail-page branch
            // below turns into a single exact match — same path as the name search's redirect.
            var performerId = TryExtractPerformerId(query);
            var searchUrl = performerId is not null
                ? $"{baseUrl}/actress{performerId}.html"
                : $"{baseUrl}/search_result.php?search_scope=actress&search_word={Uri.EscapeDataString(query.Trim())}";

            var page = await FetchHtmlAsync(searchUrl, delayMs, useSolver, ct);
            if (page.Html is not { } html)
            {
                if (performerId is not null && page.StatusCode == (int)HttpStatusCode.NotFound) return [];
                throw UnexpectedStatus(page.StatusCode);
            }

            var finalAbsolutePath = Uri.TryCreate(page.FinalUrl, UriKind.Absolute, out var finalUri) ? finalUri.AbsolutePath : string.Empty;

            // A single exact match redirects straight from search_result.php to the actress's own
            // detail page — the response we already have IS the detail page, so parse it as one
            // pre-loaded, exact-match candidate rather than issuing a second request.
            if (DetailPagePathRegex().IsMatch(finalAbsolutePath))
            {
                var finalPath = finalAbsolutePath.TrimStart('/');
                var detail = MinnanoAvHtmlParser.ParsePerformerDetail(html, finalPath, baseUrl) ?? throw PageNotUnderstood();

                RememberRedirectedDetail(finalPath, detail);
                return
                [
                    new MinnanoAvSearchResult(
                        Name: detail.Name,
                        Kana: detail.Kana,
                        Romaji: detail.Romaji,
                        PathOrUrl: finalPath,
                        ImageUrl: MinnanoAvHtmlParser.ParseOgImage(html, baseUrl),
                        DebutInfo: null,
                        IsExactMatch: true,
                        KnownAliases: detail.Aliases)
                ];
            }

            var results = MinnanoAvHtmlParser.ParseSearchResults(html, baseUrl);
            if (results.Count > 0) return results;
            if (!MinnanoAvHtmlParser.IsEmptySearchPage(html, out var byTitleOnly)) throw PageNotUnderstood();
            if (byTitleOnly)
            {
                logger.LogWarning("{Source} search for '{Query}' taken as without a hit by the page's title alone; its markup may have changed", SourceName, query);
            }
            return [];
        }, ct);
    }

    public async Task<MinnanoAvPerformerDetail?> GetPerformerDetailAsync(string performerPathOrUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(performerPathOrUrl)) return null;

        if (redirectedDetails.TryRemove(DetailCacheKey(performerPathOrUrl), out var remembered)
            && timeProvider.GetUtcNow().UtcDateTime - remembered.StoredAt <= RedirectedDetailLifetime)
        {
            return remembered.Detail;
        }

        return await ReportFailuresAsync<MinnanoAvPerformerDetail?>($"performer detail fetch for '{performerPathOrUrl}'", async () =>
        {
            var (baseUrl, delayMs, useSolver) = await GetEffectiveSettingsAsync(ct);
            // The plain HTTP client reaches the local network too (the configured site may be a mirror there), so what a
            // page links to must not decide where it goes.
            var url = HtmlTextHelper.ResolvePageUrl(performerPathOrUrl, baseUrl)
                ?? throw new ScrapeFailedException($"This performer's page isn't on the address set up for {SourceName}, so Javbuddy didn't open it.");

            var page = await FetchHtmlAsync(url, delayMs, useSolver, ct);
            if (page.Html is not { } html)
            {
                return page.StatusCode == (int)HttpStatusCode.NotFound ? null : throw UnexpectedStatus(page.StatusCode);
            }

            return MinnanoAvHtmlParser.ParsePerformerDetail(html, performerPathOrUrl, baseUrl) ?? throw PageNotUnderstood();
        }, ct);
    }

    private static ScrapeFailedException UnexpectedStatus(int statusCode) =>
        new($"{SourceName} answered with an error (HTTP {statusCode}). Try again later.");

    private static ScrapeFailedException PageNotUnderstood(Exception? cause = null) =>
        new($"{SourceName} answered with a page Javbuddy doesn't understand. The site may have changed.", cause);

    /// <summary>Runs a lookup, logs why it failed and lets the caller know: only an answer that says so means "nothing
    /// found". A timeout and a page the parser gave up on become a <see cref="ScrapeFailedException"/>.</summary>
    private async Task<T> ReportFailuresAsync<T>(string operation, Func<Task<T>> lookup, CancellationToken ct)
    {
        try
        {
            return await lookup();
        }
        catch (ScrapeBlockedException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ScrapeFailedException or HttpRequestException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("{Source} {Operation} failed: {Message}", SourceName, operation, ex.Message);
            throw;
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("{Source} {Operation} timed out", SourceName, operation);
            throw new ScrapeFailedException($"{SourceName} didn't answer in time. Try again later.", ex);
        }
        catch (RegexMatchTimeoutException ex)
        {
            logger.LogWarning(ex, "{Source} {Operation} failed: the page took too long to read", SourceName, operation);
            throw PageNotUnderstood(ex);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "{Source} {Operation} failed", SourceName, operation);
            throw;
        }
    }

    private async Task<(string BaseUrl, int RequestDelayMs, bool UseChallengeSolver)> GetEffectiveSettingsAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var settings = await db.MinnanoAvSettings.ReadSingleRowAsync(ct);
        var baseUrl = !string.IsNullOrWhiteSpace(settings?.BaseUrl)
            ? settings.BaseUrl.TrimEnd('/')
            : DefaultBaseUrl;
        // MinnanoAv__UseChallengeSolver overrides the saved checkbox; unset, the solver is used (when one is
        // configured) unless the saved setting says otherwise.
        var useChallengeSolver = ScrapeSourceEnvConfig.GetUseChallengeSolver(configuration, "MinnanoAv") ?? settings?.UseChallengeSolver ?? true;
        return (baseUrl, settings?.RequestDelayMs ?? DefaultRequestDelayMs, useChallengeSolver);
    }

    private HttpClient CreateConfiguredClient()
    {
        var client = httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(15);
        // GetAsync buffers the whole body, and throws an HttpRequestException past this.
        client.MaxResponseContentBufferSize = ScraperDefaults.MaxPageBytes;
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.ParseAdd(ScraperDefaults.BrowserUserAgent);
        client.DefaultRequestHeaders.Accept.Clear();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
        client.DefaultRequestHeaders.AcceptLanguage.Clear();
        foreach (var language in AcceptLanguages)
        {
            client.DefaultRequestHeaders.AcceptLanguage.Add(language);
        }
        return client;
    }

    /// <summary>One page fetched by <see cref="FetchHtmlAsync"/>: <see cref="Html"/> is null when the
    /// site answered with a non-success status (<see cref="StatusCode"/>); <see cref="FinalUrl"/> is the
    /// address after redirects, whichever path fetched it.</summary>
    private sealed record FetchedPage(string? Html, string FinalUrl, int StatusCode);

    /// <summary>GETs a page behind the request throttle. A plain request goes first; only when the
    /// response is a bot challenge, a challenge solver is configured and this source has not switched it off
    /// is the same request repeated through it. A challenge that cannot be passed throws <see cref="ScrapeBlockedException"/> rather than looking like "no results".</summary>
    private async Task<FetchedPage> FetchHtmlAsync(string url, int delayMs, bool useChallengeSolver, CancellationToken ct)
    {
        await throttle.WaitAsync(SourceName, TimeSpan.FromMilliseconds(delayMs), ct);

        var client = CreateConfiguredClient();
        using var response = await client.GetAsync(url, ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        if (!ScrapeChallenge.IsChallenge(response, body))
        {
            return new FetchedPage(response.IsSuccessStatusCode ? body : null, response.RequestMessage?.RequestUri?.ToString() ?? url, (int)response.StatusCode);
        }

        if (!await challengeSolver.IsConfiguredAsync(ct))
        {
            throw new ScrapeBlockedException($"{SourceName} is protected by a bot challenge (Cloudflare). Configure a challenge solver (FlareSolverr or Trawl) under Settings → Connections.");
        }

        if (!useChallengeSolver)
        {
            throw new ScrapeBlockedException($"{SourceName} is protected by a bot challenge (Cloudflare), and the challenge solver is switched off for this source. Turn it on under Settings → Metadata.");
        }

        var uri = new Uri(url);
        var solved = await challengeSolver.GetAsync(uri, SourceName, ct);
        if (solved.Response is { } first && IsStillChallenge(first))
        {
            // A solver's first attempt at a site can come back still challenged (a cold browser or a fresh
            // session); the next one goes through with the clearance it just earned, so try once more.
            logger.LogInformation("{Source}: the challenge solver returned a challenge page; retrying once", SourceName);
            solved = await challengeSolver.GetAsync(uri, SourceName, ct);
        }

        if (solved.Response is not { } page)
        {
            throw new ScrapeBlockedException($"{SourceName} is protected by a bot challenge (Cloudflare) and the challenge solver failed: {solved.Error}");
        }

        if (IsStillChallenge(page))
        {
            throw new ScrapeBlockedException($"{SourceName} is protected by a bot challenge (Cloudflare) that the challenge solver could not pass.");
        }

        var success = page.StatusCode is >= 200 and < 300;
        return new FetchedPage(success ? page.Html : null, string.IsNullOrEmpty(page.FinalUrl) ? url : page.FinalUrl, page.StatusCode);
    }

    private static bool IsStillChallenge(SolvedResponse page) =>
        ScrapeChallenge.IsChallenge((HttpStatusCode)page.StatusCode, false, false, page.Html);

    public async Task<bool> TestConnectionAsync(CancellationToken ct = default)
    {
        try
        {
            var (baseUrl, _, useChallengeSolver) = await GetEffectiveSettingsAsync(ct);
            var page = await FetchHtmlAsync(baseUrl, 0, useChallengeSolver, ct);
            return page.Html is not null;
        }
        catch (HttpRequestException ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Failed to connect to {Source}: {Message}", SourceName, ex.Message);
            return false;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Failed to connect to {Source}", SourceName);
            return false;
        }
    }
}
