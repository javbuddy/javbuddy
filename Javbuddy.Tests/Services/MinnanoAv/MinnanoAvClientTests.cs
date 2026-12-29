using System.Net;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.MinnanoAv;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Logging;

namespace Javbuddy.Tests.Services.MinnanoAv;

public class MinnanoAvClientTests
{
    private const string SampleListHtml = """
        <table class="tbllist actress">
            <tr>
                <td><a href="actress148426.html?澤口美帆"><img src="p_actress_125_125/006/148426.jpg" alt="澤口美帆" /></a></td>
                <td class="details">
                    <h2 class="ttl"><a href="actress148426.html?澤口美帆">澤口美帆</a></h2>
                    <p class="furi">さわぐちみほ / sawaguchi miho</p>
                </td>
                <td>1</td>
            </tr>
        </table>
        """;

    private const string SampleDetailHtml = """
        <div class="act-profile">
        <table>
            <tr><td><h2>通野未帆 （とおのみほ / Tohno Miho）</h2></td></tr>
            <tr><td><span>サイズ</span><p>T160 / B84(<a href="x">Eカップ</a>) / W59 / H85</p></td></tr>
        </table>
        </div>
        <meta property="og:image" content="https://www.minnano-av.com/p_actress_125_125/006/148426.jpg?new">
        """;

    [Fact]
    public async Task SearchPerformersAsync_WhenAmbiguous_ParsesTheListingPage()
    {
        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.OK, SampleListHtml);
        var clientFactory = new FakeHttpClientFactory(handler);
        using var dbFactory = new TestDbContextFactory();
        var client = TestServices.MinnanoAvClient(clientFactory, dbFactory);

        var results = await client.SearchPerformersAsync("美帆");

        Assert.NotNull(handler.LastRequest);
        Assert.Contains("search_result.php", handler.LastRequest.RequestUri?.ToString());
        Assert.Contains("Chrome", handler.LastRequest.Headers.UserAgent.ToString());
        Assert.Single(results);
        Assert.Equal("澤口美帆", results[0].Name);
        Assert.False(results[0].IsExactMatch);
    }

    [Fact]
    public async Task SearchPerformersAsync_WhenRedirectedStraightToDetailPage_ReturnsOneExactMatch()
    {
        var handler = new FakeHttpMessageHandler((request, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(SampleDetailHtml),
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://www.minnano-av.com/actress148426.html")
            };
            return Task.FromResult(response);
        });

        var clientFactory = new FakeHttpClientFactory(handler);
        using var dbFactory = new TestDbContextFactory();
        var client = TestServices.MinnanoAvClient(clientFactory, dbFactory);

        var results = await client.SearchPerformersAsync("通野未帆");

        Assert.Single(results);
        Assert.True(results[0].IsExactMatch);
        Assert.Equal("通野未帆", results[0].Name);
        Assert.Equal("actress148426.html", results[0].PathOrUrl);
        Assert.Contains("148426.jpg", results[0].ImageUrl);
    }

    [Fact]
    public async Task GetPerformerDetailAsync_AfterASearchRedirectedToThatPage_ReusesItInsteadOfFetchingAgain()
    {
        var requests = 0;
        var handler = new FakeHttpMessageHandler((request, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(SampleDetailHtml),
                RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://www.minnano-av.com/actress148426.html")
            });
        });
        using var dbFactory = new TestDbContextFactory();
        var client = TestServices.MinnanoAvClient(new FakeHttpClientFactory(handler), dbFactory);

        var match = Assert.Single(await client.SearchPerformersAsync("通野未帆"));
        var detail = await client.GetPerformerDetailAsync(match.PathOrUrl);

        Assert.Equal(1, requests);
        Assert.Equal("通野未帆", detail?.Name);

        // Handed out once: a later request for the page is a real fetch.
        await client.GetPerformerDetailAsync(match.PathOrUrl);
        Assert.Equal(2, requests);
    }

    [Theory]
    [InlineData("148426")]
    [InlineData(" 148426 ")]
    [InlineData("https://www.minnano-av.com/actress148426.html?%E5%A4%A7%E5%8E%9F")]
    public async Task SearchPerformersAsync_WithIdOrUrl_FetchesDetailPageDirectly(string query)
    {
        var handler = new FakeHttpMessageHandler((request, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(SampleDetailHtml),
                RequestMessage = request
            }));
        using var dbFactory = new TestDbContextFactory();
        var client = TestServices.MinnanoAvClient(new FakeHttpClientFactory(handler), dbFactory);

        var results = await client.SearchPerformersAsync(query);

        Assert.Equal("https://www.minnano-av.com/actress148426.html", handler.LastRequest!.RequestUri!.ToString());
        Assert.Single(results);
        Assert.True(results[0].IsExactMatch);
        Assert.Equal("actress148426.html", results[0].PathOrUrl);
    }

    [Theory]
    [InlineData("148426", "148426")]
    [InlineData("https://www.minnano-av.com/actress141240.html?x", "141240")]
    [InlineData("https://example.com/actress141240.html", null)]
    [InlineData("https://www.minnano-av.com/search_result.php", null)]
    [InlineData("通野未帆", null)]
    [InlineData("abc123", null)]
    public void TryExtractPerformerId_RecognisesIdsAndUrlsOnly(string query, string? expected)
        => Assert.Equal(expected, MinnanoAvClient.TryExtractPerformerId(query));

    [Fact]
    public async Task GetPerformerDetailAsync_FetchesAndParsesPerformer()
    {
        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.OK, SampleDetailHtml);
        var clientFactory = new FakeHttpClientFactory(handler);
        using var dbFactory = new TestDbContextFactory();
        var client = TestServices.MinnanoAvClient(clientFactory, dbFactory);

        var detail = await client.GetPerformerDetailAsync("actress148426.html");

        Assert.NotNull(detail);
        Assert.Equal("通野未帆", detail.Name);
        Assert.Equal(160, detail.HeightCm);
        Assert.Equal("E", detail.CupSize);
    }

    [Fact]
    public async Task SearchPerformersAsync_ThrottlesConsecutiveRequestsPerConfiguredDelay()
    {
        var requestTimestamps = new List<DateTime>();
        var handler = new FakeHttpMessageHandler((_, _) =>
        {
            requestTimestamps.Add(DateTime.UtcNow);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(SampleListHtml)
            });
        });
        var clientFactory = new FakeHttpClientFactory(handler);
        using var dbFactory = new TestDbContextFactory();
        await dbFactory.AddAsync(new MinnanoAvSettings { RequestDelayMs = 150 });

        var client = TestServices.MinnanoAvClient(clientFactory, dbFactory);

        await client.SearchPerformersAsync("美帆");
        await client.SearchPerformersAsync("美帆");

        Assert.Equal(2, requestTimestamps.Count);
        var elapsedMs = (requestTimestamps[1] - requestTimestamps[0]).TotalMilliseconds;
        Assert.True(elapsedMs >= 100, $"Expected the second request to be throttled by ~150ms, but only {elapsedMs}ms elapsed between requests.");
    }

    [Fact]
    public async Task TestConnectionAsync_ReturnsTrueOn200()
    {
        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.OK, "<html><body>minnano-av</body></html>");
        var clientFactory = new FakeHttpClientFactory(handler);
        using var dbFactory = new TestDbContextFactory();
        var client = TestServices.MinnanoAvClient(clientFactory, dbFactory);

        var connected = await client.TestConnectionAsync();
        Assert.True(connected);
    }

    [Fact]
    public async Task GetPerformerDetailAsync_ALinkToAnotherHost_IsNotRequested()
    {
        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.OK, SampleDetailHtml);
        using var dbFactory = new TestDbContextFactory();
        var client = TestServices.MinnanoAvClient(new FakeHttpClientFactory(handler), dbFactory);

        await Assert.ThrowsAsync<ScrapeFailedException>(() => client.GetPerformerDetailAsync("http://192.168.1.1/actress1.html"));

        Assert.Null(handler.LastRequest);
    }

    [Fact]
    public async Task GetPerformerDetailAsync_AMirrorOnAPrivateAddress_Works()
    {
        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.OK, SampleDetailHtml);
        using var dbFactory = new TestDbContextFactory();
        await dbFactory.AddAsync(new MinnanoAvSettings { BaseUrl = "http://192.168.1.5:8080/" });
        var client = TestServices.MinnanoAvClient(new FakeHttpClientFactory(handler), dbFactory);

        var detail = await client.GetPerformerDetailAsync("actress148426.html");

        Assert.Equal("通野未帆", detail?.Name);
        Assert.Equal("http://192.168.1.5:8080/actress148426.html", handler.LastRequest!.RequestUri!.ToString());
    }

    private static FakeHttpMessageHandler HangingUntilCancelled() =>
        new(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("unreachable");
        });

    public static TheoryData<string> Operations => new() { "test", "search", "detail" };

    private static Task InvokeAsync(MinnanoAvClient client, string operation, CancellationToken ct) => operation switch
    {
        "test" => client.TestConnectionAsync(ct),
        "search" => client.SearchPerformersAsync("Yua Mikami", ct),
        _ => client.GetPerformerDetailAsync("/performer/1", ct),
    };

    [Theory]
    [MemberData(nameof(Operations))]
    public async Task CallerCancellationDuringRequest_Propagates(string operation)
    {
        using var dbFactory = new TestDbContextFactory();
        var client = TestServices.MinnanoAvClient(new FakeHttpClientFactory(HangingUntilCancelled()), dbFactory);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => InvokeAsync(client, operation, cts.Token));
    }

    [Fact]
    public async Task AlreadyCancelledToken_PropagatesFromSettingsLookup()
    {
        using var dbFactory = new TestDbContextFactory();
        var client = TestServices.MinnanoAvClient(new FakeHttpClientFactory(FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.OK, "")), dbFactory);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SearchPerformersAsync("Yua Mikami", cts.Token));
    }

    [Fact]
    public async Task HttpRequestException_PropagatesFromSearchAndDetail_AndReturnsFalseOnTestConnection()
    {
        using var dbFactory = new TestDbContextFactory();
        var logger = new ListLogger<MinnanoAvClient>();
        var client = TestServices.MinnanoAvClient(new FakeHttpClientFactory(FakeHttpMessageHandler.Throwing(new HttpRequestException("connection refused"))), dbFactory, logger);

        Assert.False(await client.TestConnectionAsync());
        await Assert.ThrowsAsync<HttpRequestException>(() => client.SearchPerformersAsync("Yua Mikami"));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetPerformerDetailAsync("/performer/1"));

        Assert.Contains(logger.Entries, e => e is { Level: LogLevel.Warning, Exception: null });
    }

    private static MinnanoAvClient ClientAnswering(TestDbContextFactory dbFactory, HttpStatusCode status, string body) =>
        TestServices.MinnanoAvClient(new FakeHttpClientFactory(FakeHttpMessageHandler.ReturningStatus(status, body)), dbFactory);

    [Fact]
    public async Task ASearchWithoutAHit_IsEmpty()
    {
        using var dbFactory = new TestDbContextFactory();
        var client = ClientAnswering(dbFactory, HttpStatusCode.OK, """<h1>「例花」のAV女優検索結果 <span>0 件</span></h1><table class="tbllist actress"></table>""");

        Assert.Empty(await client.SearchPerformersAsync("例花"));
    }

    [Theory]
    [InlineData("search")]
    [InlineData("detail")]
    public async Task AnErrorStatus_IsReported_NotTakenForNoResult(string operation)
    {
        using var dbFactory = new TestDbContextFactory();
        var client = ClientAnswering(dbFactory, HttpStatusCode.InternalServerError, "oops");

        var ex = await Assert.ThrowsAsync<ScrapeFailedException>(() => InvokeAsync(client, operation, default));

        Assert.Contains("HTTP 500", ex.Message);
    }

    [Theory]
    [InlineData("search")]
    [InlineData("detail")]
    public async Task AnUnknownPage_IsReported_NotTakenForNoResult(string operation)
    {
        using var dbFactory = new TestDbContextFactory();
        var client = ClientAnswering(dbFactory, HttpStatusCode.OK, "<html><body>a new layout</body></html>");

        var ex = await Assert.ThrowsAsync<ScrapeFailedException>(() => InvokeAsync(client, operation, default));

        Assert.Contains("doesn't understand", ex.Message);
    }

    [Theory]
    [InlineData("search")]
    [InlineData("detail")]
    public async Task ATimeout_IsReported_NotTakenForNoResult(string operation)
    {
        using var dbFactory = new TestDbContextFactory();
        var client = TestServices.MinnanoAvClient(new FakeHttpClientFactory(FakeHttpMessageHandler.Throwing(new TaskCanceledException("timeout"))), dbFactory);

        var ex = await Assert.ThrowsAsync<ScrapeFailedException>(() => InvokeAsync(client, operation, default));

        Assert.Contains("in time", ex.Message);
    }

    [Fact]
    public async Task AnUnknownId_IsNoResult()
    {
        using var dbFactory = new TestDbContextFactory();
        var client = ClientAnswering(dbFactory, HttpStatusCode.NotFound, "gone");

        Assert.Empty(await client.SearchPerformersAsync("148426"));
        Assert.Null(await client.GetPerformerDetailAsync("actress148426.html"));
    }

    [Theory]
    [InlineData("<title>AV女優の検索結果</title>", 1)]
    [InlineData("<h1>AV女優の検索結果 <span>0 件</span></h1>", 0)]
    public async Task ANoHitOnlyTheTitleTells_IsLogged(string html, int warnings)
    {
        using var dbFactory = new TestDbContextFactory();
        var logger = new ListLogger<MinnanoAvClient>();
        var client = TestServices.MinnanoAvClient(new FakeHttpClientFactory(FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.OK, html)), dbFactory, logger);

        Assert.Empty(await client.SearchPerformersAsync("例花"));

        Assert.Equal(warnings, logger.Entries.Count(e => e.Level == LogLevel.Warning));
    }
}
