using System.Net.Http.Headers;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.MovieDiscovery.Sources;

/// <summary>Reads a studio site's pages for one scan of an <see cref="IStudioDiscoverySource"/>. A page that can't be
/// read is logged and comes back null, so one bad page doesn't lose the rest of the scan.</summary>
internal sealed class StudioPageFetcher
{
    private readonly HttpClient client;
    private readonly string sourceName;
    private readonly ILogger logger;

    /// <param name="cookie">A cookie to send with every request, as <c>name=value</c>; null sends none.</param>
    public StudioPageFetcher(IHttpClientFactory httpClientFactory, string sourceName, ILogger logger, string? cookie = null)
    {
        this.sourceName = sourceName;
        this.logger = logger;

        client = httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(15);
        // GetAsync buffers the whole body, and throws an HttpRequestException past this.
        client.MaxResponseContentBufferSize = ScraperDefaults.MaxPageBytes;
        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.ParseAdd(ScraperDefaults.BrowserUserAgent);
        client.DefaultRequestHeaders.Accept.Clear();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
        client.DefaultRequestHeaders.AcceptLanguage.Clear();
        client.DefaultRequestHeaders.AcceptLanguage.Add(new StringWithQualityHeaderValue("ja"));
        if (cookie is not null)
        {
            client.DefaultRequestHeaders.Add("Cookie", cookie);
        }
    }

    public async Task<string?> FetchAsync(string url, CancellationToken ct)
    {
        try
        {
            using var response = await client.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("{SourceName} discovery request to {Url} returned {StatusCode}", sourceName, url, response.StatusCode);
                return null;
            }
            return await response.Content.ReadAsStringAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "{SourceName} discovery request to {Url} failed", sourceName, url);
            return null;
        }
    }
}
