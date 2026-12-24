namespace Javbuddy.Services.MovieDiscovery.Sources;

/// <summary>SOD Create's own site, www.sod.co.jp. Its listing pages hold everything but a gallery, so no title's own page
/// is read. The newest page comes first: a page is one release date (weekly), or one month for VR.</summary>
public sealed class SodDiscoverySource(
    IHttpClientFactory httpClientFactory,
    TimeProvider timeProvider,
    ILogger<SodDiscoverySource> logger) : IStudioDiscoverySource
{
    // About a month back, so a weekly scan that was missed doesn't lose a release.
    private const int ReleasePages = 4;
    private const int VrPages = 2;

    // What the site's own "I'm 18 or older" button sets. Without it every page redirects to the age check.
    private const string AgeCheckCookie = "age_check=true";

    public string SourceName => "SOD";

    public StudioLogo? Logo { get; } = new("/studio-logos/sod.png", 273, 66);

    public async Task<IReadOnlyList<DiscoveredMovieItem>> ScanAsync(CancellationToken ct = default)
    {
        var fetcher = new StudioPageFetcher(httpClientFactory, SourceName, logger, AgeCheckCookie);
        var today = JapanDate.Today(timeProvider);
        var urls = Enumerable.Range(1, ReleasePages).Select(page => $"{SodHtmlParser.BaseUrl}/newreleases/?page={page}")
            .Concat(Enumerable.Range(1, VrPages).Select(page => $"{SodHtmlParser.BaseUrl}/vr-newreleases/?page={page}"));

        var items = new List<DiscoveredMovieItem>();
        foreach (var url in urls)
        {
            if (await fetcher.FetchAsync(url, ct) is { } html)
            {
                items.AddRange(SodHtmlParser.ParseListing(html, today));
            }
        }
        return items;
    }
}
