using System.Net;
using Javbuddy.Services.MovieDiscovery.Sources;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.Services.MovieDiscovery.Sources;

public class DeepsDiscoverySourceTests
{
    private static readonly DateTime Today = new(2026, 12, 24);

    // Real markup of deeps.net, trimmed.
    private const string Listing = """
        <ul class="list_box">
        <li class="shinsaku"><a href="detail.php?dvmm-476"><figure><img src="img/dvmm/dvmm-476.jpg" alt="dvmm-476：ジャケット"></figure></a></li>
        <li class="junshinsaku"><a href="detail.php?dsuvr-011"><figure><img src="img/dsuvr/dsuvr-011.jpg" alt="dsuvr-011：ジャケット"></figure></a></li>
        <li class="junshinsaku"><a href="detail.php?dvmm-476"><figure></figure></a></li>
        </ul>
        """;

    private const string Detail = """
        <figure class="jacket">
            <img class="pc pc222" src="img/dvmm/dvmm-476.jpg" alt="dvmm-476:BEST">
        </figure>
        <figure class="smajacket"><img class="sma01" src="img/dvmm/dvmm-476-s.jpg" alt=""></figure>
        <h1 class="shinsaku">６th BEST 人妻６名収録!! &amp; ２枚組10時間!!</h1>
        <table class="t1"><tbody>
          <tr>
            <th>発売日</th>
            <td>2026.12.1</td>
          </tr>
        </tbody></table>
        <table class="t3"><tbody>
          <tr>
            <th>出演</th>
            <td>
        <a href="index.php?w_森沢かな">森沢かな</a>　<a href="index.php?w_葉山さゆり">葉山さゆり</a>　<a href="index.php?w_人妻３名">人妻３名</a>　<a href="index.php?w_"></a>　                </td>
          </tr>
          <tr>
            <th>シリーズ</th>
            <td><a href="index.php?s_BEST">BEST</a>　<a href="index.php?s_"></a></td>
          </tr>
        </tbody></table>
        <ul class="sample_img">
        <li><a href="img.php?dvmm-476_0001" target="_blank"><img src="sample/dvmm/dvmm-476-0001.jpg" alt="dvmm-476：サムネイル0001"></a></li><li><a href="img.php?dvmm-476_0002" target="_blank"><img src="sample/dvmm/dvmm-476-0002.jpg" alt="dvmm-476：サムネイル0002"></a></li>
        </ul>
        """;

    [Fact]
    public void ParseListing_NamesEachTitleOnce() =>
        Assert.Equal(["dvmm-476", "dsuvr-011"], DeepsHtmlParser.ParseListing(Listing));

    [Fact]
    public void ParseDetail_ReadsTheTitle()
    {
        var item = DeepsHtmlParser.ParseDetail("dvmm-476", Detail, Today)!;

        Assert.Equal("DVMM-476", item.Code);
        Assert.Equal("６th BEST 人妻６名収録!! & ２枚組10時間!!", item.Title);
        Assert.Equal("Deeps", item.Studio);
        Assert.Equal("https://deeps.net/item/img/dvmm/dvmm-476.jpg", item.CoverImageUrl);
        Assert.Equal(["https://deeps.net/item/sample/dvmm/dvmm-476-0001.jpg", "https://deeps.net/item/sample/dvmm/dvmm-476-0002.jpg"], item.GalleryImageUrls);
        Assert.Equal((new DateTime(2026, 12, 1), false), (item.ReleaseDate, item.IsUpcoming));
    }

    [Theory]
    [InlineData("人妻３名")]
    [InlineData("仲良し夫婦３組")]
    [InlineData("女子大生３組12人")]
    public void ParseDetail_Cast_LeavesOutAHeadcountAndTheSeries(string headcount) =>
        Assert.Equal(["森沢かな", "葉山さゆり"], DeepsHtmlParser.ParseDetail("dvmm-476", Detail.Replace("人妻３名<", headcount + "<"), Today)!.ActressNames);

    [Fact]
    public void ParseDetail_DateStillToCome_IsUpcoming() =>
        Assert.True(DeepsHtmlParser.ParseDetail("dvmm-476", Detail, new DateTime(2026, 11, 30))!.IsUpcoming);

    [Fact]
    public void ParseDetail_PageWithoutATitle_IsNull() =>
        Assert.Null(DeepsHtmlParser.ParseDetail("dvmm-476", "<html></html>", Today));

    [Fact]
    public async Task ScanAsync_ReadsEachListedTitlesPage_AndSkipsOneThatFails()
    {
        var handler = new FakeHttpMessageHandler((request, _) => Task.FromResult(request.RequestUri!.PathAndQuery switch
        {
            "/item/" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Listing) },
            "/item/detail.php?dvmm-476" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Detail) },
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        }));
        var source = new DeepsDiscoverySource(new FakeHttpClientFactory(handler), new FakeTimeProvider(), NullLogger<DeepsDiscoverySource>.Instance);

        Assert.Equal("DVMM-476", Assert.Single(await source.ScanAsync()).Code);
    }
}
