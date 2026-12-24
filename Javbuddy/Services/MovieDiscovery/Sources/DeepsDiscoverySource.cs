namespace Javbuddy.Services.MovieDiscovery.Sources;

/// <summary>Deeps' own site, deeps.net. The works list shows the last few weeks of titles without a date or cast, so each
/// title's own page is read too; one whose page can't be read is left for the next scan.</summary>
public sealed class DeepsDiscoverySource(
    IHttpClientFactory httpClientFactory,
    TimeProvider timeProvider,
    ILogger<DeepsDiscoverySource> logger) : IStudioDiscoverySource
{
    private const int DetailFetchConcurrency = 4;

    public string SourceName => "Deeps";

    public StudioLogo? Logo { get; } = new("/studio-logos/deeps.png", 400, 85);

    public async Task<IReadOnlyList<DiscoveredMovieItem>> ScanAsync(CancellationToken ct = default)
    {
        var fetcher = new StudioPageFetcher(httpClientFactory, SourceName, logger);
        if (await fetcher.FetchAsync(DeepsHtmlParser.ItemsUrl, ct) is not { } listingHtml) return [];

        var today = JapanDate.Today(timeProvider);
        var slugs = DeepsHtmlParser.ParseListing(listingHtml);
        var items = new DiscoveredMovieItem?[slugs.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, slugs.Count),
            new ParallelOptions { MaxDegreeOfParallelism = DetailFetchConcurrency, CancellationToken = ct },
            async (index, token) =>
            {
                if (await fetcher.FetchAsync($"{DeepsHtmlParser.ItemsUrl}detail.php?{slugs[index]}", token) is { } detailHtml)
                {
                    items[index] = DeepsHtmlParser.ParseDetail(slugs[index], detailHtml, today);
                }
            });

        return items.OfType<DiscoveredMovieItem>().ToList();
    }
}
