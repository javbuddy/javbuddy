namespace Javbuddy.Services.MovieDiscovery.Sources;

/// <summary>One <see cref="IStudioDiscoverySource"/> for any studio site built on the
/// up-timely.com site template/vendor. s1s1s1.com, moodyz.com, madonna-av.com and
/// the other registered sites all share this exact scraping shape (release/reserve listing pages, detail-page
/// gallery/actress enrichment, unhyphenated product codes) — verified against each live site
/// — so one class handles all of them, each registered in
/// ServiceRegistration with its own domain/name/logo/studio. No age-gate cookie is needed on any of
/// them — verified live that both listing pages return the real page directly, with no prior
/// visit to an age-check interstitial required.</summary>
public sealed class UpTimelyDiscoverySource(
    string baseUrl,
    string sourceName,
    StudioLogo? logo,
    string studio,
    IHttpClientFactory httpClientFactory,
    ILogger<UpTimelyDiscoverySource> logger) : IStudioDiscoverySource
{
    private const int GalleryFetchConcurrency = 6;

    private readonly UpTimelyHtmlParser parser = new(baseUrl, studio);

    public string SourceName => sourceName;

    public StudioLogo? Logo => logo;

    public async Task<IReadOnlyList<DiscoveredMovieItem>> ScanAsync(CancellationToken ct = default)
    {
        var fetcher = new StudioPageFetcher(httpClientFactory, sourceName, logger);
        var items = new List<DiscoveredMovieItem>();

        var releaseHtml = await fetcher.FetchAsync($"{baseUrl}/works/list/release", ct);
        if (releaseHtml is not null)
        {
            items.AddRange(parser.ParseReleaseListing(releaseHtml));
        }

        var reserveHtml = await fetcher.FetchAsync($"{baseUrl}/works/list/reserve", ct);
        if (reserveHtml is not null)
        {
            items.AddRange(parser.ParseReserveListing(reserveHtml));
        }

        var enrichedItems = new DiscoveredMovieItem[items.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, items.Count),
            new ParallelOptions { MaxDegreeOfParallelism = GalleryFetchConcurrency, CancellationToken = ct },
            async (index, token) =>
            {
                var item = items[index];
                var detailHtml = await fetcher.FetchAsync($"{baseUrl}/works/detail/{item.Code.Replace("-", string.Empty, StringComparison.Ordinal)}", token);
                enrichedItems[index] = detailHtml is null
                    ? item
                    : item with
                    {
                        GalleryImageUrls = parser.ParseGalleryImageUrls(detailHtml),
                        ActressNames = parser.ParseActressNames(detailHtml),
                    };
            });

        return enrichedItems;
    }
}
