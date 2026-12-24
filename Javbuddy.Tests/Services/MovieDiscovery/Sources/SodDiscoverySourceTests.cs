using System.Net;
using Javbuddy.Services.MovieDiscovery.Sources;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.Services.MovieDiscovery.Sources;

public class SodDiscoverySourceTests
{
    private static readonly DateTime Today = new(2026, 12, 24);

    // Real markup of www.sod.co.jp, trimmed.
    private const string ReleasePage = """
        <nav class="mainMenu"><ul><li><a href="/newreleases">新作情報</a></li></ul></nav>
        <div id="contents">
            <div class="Box">
                <div class="pageTitle">
                  <h1>2026年12月22日 新作AV配信情報</h1>
                </div>
                <hr>
                    <div class="data_list" id="SDJS-394">
                        <img src="/django-media/media/images/newrelease/1sdjs00394vjp-1.webp" alt="人事部の休日 in 南房総 与田ひかげ">
                        <div class="text_base">
                            <h2>SDJS-394</h2>
                                <h1>与田ひかげ</h1>
                            <h3>人事部の休日 in 南房総 &amp; 与田ひかげ</h3>
                                <p>動画配信はコチラから</p>
                        </div>
                    </div>
                    <hr>
                    <div class="data_list" id="START-693">
                        <img src="/django-media/media/images/newrelease/1start00693jp-1.webp" alt="4CORNER 渚恋生">
                        <div class="text_base">
                            <h2>START-693</h2>
                                <h1>渚恋生 唯井まひろ　MINAMO</h1>
                            <h3>4CORNER 渚恋生</h3>
                                <p class="comment">12月29日配信開始</p>
                        </div>
                    </div>
                    <hr>
                    <div class="data_list" id="SDMM-248">
                        <div class="text_base">
                            <h2>SDMM-248</h2>
                            <h3>マジックミラー号</h3>
                        </div>
                    </div>
                    <hr>
              <div class="btn_base_footer"><ul><li><a href="?page=2">PREV</a></li></ul></div>
              <h3>SODグループ</h3>
            </div>
        </div>
        """;

    private const string VrPage = """
        <div class="pageTitle">
          <h1>
              2026年12月 新作アダルトVR動画配信情報
          </h1>
          <p>2026年12月21日更新</p>
        </div>
        <div class="data_list" id="3DSVR-2036">
            <img src="/django-media/media/images/vr-newrelease/13dsvr02036jp-1.webp" alt="主演：松永あかり">
            <div class="text_base">
                <h2>3DSVR-2036</h2>
                <h1>松永あかり</h1>
                <h3>主演：松永あかり</h3>
            </div>
        </div>
        """;

    [Fact]
    public void ParseListing_ReadsEachTitle()
    {
        var items = SodHtmlParser.ParseListing(ReleasePage, Today);

        Assert.Equal(["SDJS-394", "START-693", "SDMM-248"], items.Select(i => i.Code));
        var first = items[0];
        Assert.Equal("人事部の休日 in 南房総 & 与田ひかげ", first.Title);
        Assert.Equal("SOD Create", first.Studio);
        Assert.Equal("https://www.sod.co.jp/django-media/media/images/newrelease/1sdjs00394vjp-1.webp", first.CoverImageUrl);
        Assert.Equal(["与田ひかげ"], first.ActressNames);
        Assert.Equal((new DateTime(2026, 12, 22), false), (first.ReleaseDate, first.IsUpcoming));
        Assert.Empty(first.GalleryImageUrls);
    }

    [Fact]
    public void ParseListing_TitleWithItsOwnDate_UsesItAndIsUpcomingUntilThen()
    {
        var item = SodHtmlParser.ParseListing(ReleasePage, Today)[1];

        Assert.Equal((new DateTime(2026, 12, 29), true), (item.ReleaseDate, item.IsUpcoming));
        Assert.False(SodHtmlParser.ParseListing(ReleasePage, new DateTime(2026, 12, 29))[1].IsUpcoming);
    }

    [Fact]
    public void ParseListing_OwnDateInJanuaryOnADecemberPage_IsInTheNextYear()
    {
        var html = ReleasePage.Replace("12月29日配信開始", "1月5日配信開始");

        Assert.Equal(new DateTime(2027, 1, 5), SodHtmlParser.ParseListing(html, Today)[1].ReleaseDate);
    }

    [Fact]
    public void ParseListing_SplitsTheCastOnAnyWhiteSpace() =>
        Assert.Equal(["渚恋生", "唯井まひろ", "MINAMO"], SodHtmlParser.ParseListing(ReleasePage, Today)[1].ActressNames);

    [Fact]
    public void ParseListing_TitleWithoutCastOrCover_DoesNotTakeAnotherOnes()
    {
        var item = SodHtmlParser.ParseListing(ReleasePage, Today)[2];

        Assert.Empty(item.ActressNames);
        Assert.Null(item.CoverImageUrl);
        Assert.Equal("マジックミラー号", item.Title);
    }

    [Fact]
    public void ParseListing_VrPage_KnowsOnlyTheMonth_SoLeavesTheDateOut()
    {
        var item = Assert.Single(SodHtmlParser.ParseListing(VrPage, Today));

        Assert.Equal("3DSVR-2036", item.Code);
        Assert.Null(item.ReleaseDate);
        Assert.False(item.IsUpcoming);
    }

    [Fact]
    public async Task ScanAsync_ReadsBothListings_WithTheAgeCheckCookie_PastAPageThatFails()
    {
        var requests = new List<(string PathAndQuery, string Cookie)>();
        var handler = new FakeHttpMessageHandler((request, _) =>
        {
            var path = request.RequestUri!.PathAndQuery;
            requests.Add((path, string.Join(";", request.Headers.GetValues("Cookie"))));
            return Task.FromResult(path switch
            {
                "/newreleases/?page=2" => new HttpResponseMessage(HttpStatusCode.InternalServerError),
                "/newreleases/?page=1" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleasePage) },
                "/vr-newreleases/?page=1" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(VrPage) },
                _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") },
            });
        });
        // Still the 28th in UTC, already the 29th in Japan.
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 16, 0, 0, TimeSpan.Zero));
        var source = new SodDiscoverySource(new FakeHttpClientFactory(handler), time, NullLogger<SodDiscoverySource>.Instance);

        var items = await source.ScanAsync();

        Assert.Equal(["SDJS-394", "START-693", "SDMM-248", "3DSVR-2036"], items.Select(i => i.Code));
        Assert.False(items[1].IsUpcoming);
        Assert.Equal(
            ["/newreleases/?page=1", "/newreleases/?page=2", "/newreleases/?page=3", "/newreleases/?page=4", "/vr-newreleases/?page=1", "/vr-newreleases/?page=2"],
            requests.Select(r => r.PathAndQuery));
        Assert.All(requests, r => Assert.Equal("age_check=true", r.Cookie));
    }
}
