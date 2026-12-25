using System.Net;
using Javbuddy.Data;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using NSubstitute;

namespace Javbuddy.Tests.Services.Infrastructure;

file sealed class TestSettings : IHasConnectionUrls
{
    public string? BaseUrl { get; set; }
    public string? ExternalUrl { get; set; }
}

/// <summary>Minimal concrete client exposing ApiClientBase's protected members for direct testing,
/// independent of any real integration's DTOs/auth.</summary>
file sealed class TestApiClient(IHttpClientFactory httpClientFactory, TestSettings? settings) : ApiClientBase<TestSettings>(httpClientFactory, Substitute.For<IDbContextFactory<AppDbContext>>(), Substitute.For<IConfiguration>(), new EnvFieldSet<TestSettings>(), _ => true)
{
    private readonly TestSettings? settings = settings;

    protected override string ServiceName => "TestService";

    protected override Task<TestSettings?> GetSettingsAsync(CancellationToken ct) => Task.FromResult(settings);

    public static string CombineUrlPublic(string baseUrl, string path) => CombineUrl(baseUrl, path);

    public Task<string> ExecuteTestAsync(
        TimeSpan timeout,
        Func<HttpClient, CancellationToken, Task<string>> action,
        Func<string, string> onFailure,
        CancellationToken ct = default) =>
        ExecuteAsync(timeout, ct, action, onFailure);

    public Task<ConnectionTestResult> TestConnectionAsync(Func<TestSettings, HttpClient, CancellationToken, Task<ConnectionTestResult>> test) =>
        RunConnectionTestAsync("Not configured.", test, message => new ConnectionTestResult(false, message), CancellationToken.None);

    public static Task<string> ReadJsonErrorPublic(HttpResponseMessage response, CancellationToken ct) =>
        ReadJsonErrorAsync<TestError>(response, e => e.Message, ct);
}

file sealed record TestError(string? Message);

public class ApiClientBaseTests
{
    [Theory]
    [InlineData("http://example.test", "/api/v1/x", "http://example.test/api/v1/x")]
    [InlineData("http://example.test/", "/api/v1/x", "http://example.test/api/v1/x")]
    [InlineData("http://example.test///", "/api/v1/x", "http://example.test/api/v1/x")]
    public void CombineUrl_JoinsBaseAndPath(string baseUrl, string path, string expected)
    {
        Assert.Equal(expected, TestApiClient.CombineUrlPublic(baseUrl, path));
    }

    [Theory]
    [InlineData("192.168.1.5:9696")]
    [InlineData("localhost:9696")]
    [InlineData("ftp://example.test")]
    public async Task ExecuteAsync_ReportsAnInvalidBaseUrl_WhenCombineUrlRejectsIt(string baseUrl)
    {
        var client = new TestApiClient(Substitute.For<IHttpClientFactory>(), null);

        var result = await client.ExecuteTestAsync(TimeSpan.FromSeconds(5),
            (_, _) => Task.FromResult(TestApiClient.CombineUrlPublic(baseUrl, "/x")),
            message => message);

        Assert.Equal("Invalid base URL for TestService.", result);
    }

    [Fact]
    public async Task ExecuteAsync_DoesNotReportOtherInvalidOperationExceptions_AsAnInvalidBaseUrl()
    {
        var client = new TestApiClient(Substitute.For<IHttpClientFactory>(), null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.ExecuteTestAsync(TimeSpan.FromSeconds(5),
            (_, _) => throw new InvalidOperationException("a bug"),
            message => message));
    }

    [Fact]
    public async Task GetBaseUrlAsync_TrimsTrailingSlash()
    {
        var client = new TestApiClient(Substitute.For<IHttpClientFactory>(), new TestSettings { BaseUrl = "http://example.test/" });

        Assert.Equal("http://example.test", await client.GetBaseUrlAsync());
    }

    [Fact]
    public async Task GetExternalUrlAsync_FallsBackToBaseUrl_WhenExternalNotSet()
    {
        var client = new TestApiClient(Substitute.For<IHttpClientFactory>(), new TestSettings { BaseUrl = "http://internal.test" });

        Assert.Equal("http://internal.test", await client.GetExternalUrlAsync());
    }

    [Fact]
    public async Task GetExternalUrlAsync_PrefersExternalUrl_WhenSet()
    {
        var client = new TestApiClient(Substitute.For<IHttpClientFactory>(),
            new TestSettings { BaseUrl = "http://internal.test", ExternalUrl = "http://external.test/" });

        Assert.Equal("http://external.test", await client.GetExternalUrlAsync());
    }

    [Fact]
    public async Task ExecuteAsync_ReturnsActionResult_OnSuccess()
    {
        var handler = FakeHttpMessageHandler.ReturningStatus(HttpStatusCode.OK, "ok");
        var client = new TestApiClient(new FakeHttpClientFactory(handler), settings: null);

        var result = await client.ExecuteTestAsync(
            TimeSpan.FromSeconds(5),
            async (http, ct) =>
            {
                using var response = await http.GetAsync("http://example.test/", ct);
                return await response.Content.ReadAsStringAsync(ct);
            },
            failure => $"FAIL: {failure}");

        Assert.Equal("ok", result);
    }

    [Fact]
    public async Task ExecuteAsync_MapsHttpRequestException_ToCouldNotReachMessage()
    {
        var handler = FakeHttpMessageHandler.Throwing(new HttpRequestException("connection refused"));
        var client = new TestApiClient(new FakeHttpClientFactory(handler), settings: null);

        var result = await client.ExecuteTestAsync(
            TimeSpan.FromSeconds(5),
            async (http, ct) => await http.GetStringAsync("http://example.test/", ct),
            failure => failure);

        Assert.Equal("Could not reach TestService: connection refused", result);
    }

    [Fact]
    public async Task ExecuteAsync_MapsNonJsonBody_ToUnexpectedResponseMessage()
    {
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>login</html>", System.Text.Encoding.UTF8, "application/json")
        }));
        var client = new TestApiClient(new FakeHttpClientFactory(handler), settings: null);

        var result = await client.ExecuteTestAsync(
            TimeSpan.FromSeconds(5),
            async (http, ct) =>
            {
                using var response = await http.GetAsync("http://example.test/", ct);
                var body = await response.Content.ReadFromJsonAsync<List<string>>(cancellationToken: ct);
                return string.Join(",", body!);
            },
            failure => failure);

        Assert.Equal("Unexpected response from TestService.", result);
    }

    [Fact]
    public async Task ExecuteAsync_MapsNotSupportedException_ToUnexpectedResponseMessage()
    {
        var client = new TestApiClient(Substitute.For<IHttpClientFactory>(), settings: null);

        var result = await client.ExecuteTestAsync(
            TimeSpan.FromSeconds(5),
            (_, _) => throw new NotSupportedException("content type"),
            failure => failure);

        Assert.Equal("Unexpected response from TestService.", result);
    }

    [Fact]
    public async Task ExecuteAsync_MapsTimeoutToTimedOutMessage_WithoutCancellingCallersToken()
    {
        var client = new TestApiClient(Substitute.For<IHttpClientFactory>(), settings: null);
        using var callerCts = new CancellationTokenSource();

        var result = await client.ExecuteTestAsync(
            TimeSpan.FromMilliseconds(10),
            async (http, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return "should not get here";
            },
            failure => failure,
            callerCts.Token);

        Assert.Equal("Request to TestService timed out.", result);
        Assert.False(callerCts.IsCancellationRequested);
    }

    private static HttpResponseMessage ErrorResponse(HttpContent content) =>
        new(HttpStatusCode.BadRequest) { ReasonPhrase = "Bad Request", Content = content };

    [Fact]
    public async Task ReadJsonErrorAsync_ReturnsMessageFromJsonBody()
    {
        using var response = ErrorResponse(new StringContent("""{"message":"token expired"}""", System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal("token expired", await TestApiClient.ReadJsonErrorPublic(response, CancellationToken.None));
    }

    [Fact]
    public async Task ReadJsonErrorAsync_MalformedJson_FallsBackToReasonPhrase()
    {
        using var response = ErrorResponse(new StringContent("<html>oops</html>", System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal("Bad Request", await TestApiClient.ReadJsonErrorPublic(response, CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_OrdinaryHttpFailure_ReturnsErrorBodyMessage()
    {
        var handler = new FakeHttpMessageHandler((_, _) => Task.FromResult(ErrorResponse(
            new StringContent("""{"message":"not found"}""", System.Text.Encoding.UTF8, "application/json"))));
        var client = new TestApiClient(new FakeHttpClientFactory(handler), settings: null);

        var result = await client.ExecuteTestAsync(
            TimeSpan.FromSeconds(5),
            async (http, ct) =>
            {
                using var response = await http.GetAsync("http://example.test/", ct);
                return await TestApiClient.ReadJsonErrorPublic(response, ct);
            },
            failure => $"FAIL: {failure}");

        Assert.Equal("not found", result);
    }

    [Fact]
    public async Task ExecuteAsync_TimeoutDuringErrorBodyRead_ReportsTimedOut()
    {
        var client = new TestApiClient(Substitute.For<IHttpClientFactory>(), settings: null);

        var result = await client.ExecuteTestAsync(
            TimeSpan.FromMilliseconds(50),
            async (_, ct) =>
            {
                using var response = ErrorResponse(new StreamContent(ControlledStream.Blocking()));
                return await TestApiClient.ReadJsonErrorPublic(response, ct);
            },
            failure => failure);

        Assert.Equal("Request to TestService timed out.", result);
    }

    [Fact]
    public async Task ExecuteAsync_CallerCancelledDuringErrorBodyRead_Propagates()
    {
        var client = new TestApiClient(Substitute.For<IHttpClientFactory>(), settings: null);
        using var callerCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.ExecuteTestAsync(
            TimeSpan.FromSeconds(30),
            async (_, ct) =>
            {
                using var response = ErrorResponse(new StreamContent(ControlledStream.Blocking()));
                return await TestApiClient.ReadJsonErrorPublic(response, ct);
            },
            failure => failure,
            callerCts.Token));
    }

    [Fact]
    public async Task RunConnectionTestAsync_WithoutSettings_ReportsNotConfigured_WithoutRunningTheTest()
    {
        var client = new TestApiClient(Substitute.For<IHttpClientFactory>(), settings: null);

        var result = await client.TestConnectionAsync((_, _, _) => throw new InvalidOperationException("ran"));

        Assert.Equal(new ConnectionTestResult(false, "Not configured."), result);
    }

    [Fact]
    public async Task RunConnectionTestAsync_PassesTheSettingsToTheTest_AndReturnsItsResult()
    {
        var client = new TestApiClient(Substitute.For<IHttpClientFactory>(), new TestSettings { BaseUrl = "http://example.test" });

        var result = await client.TestConnectionAsync((settings, _, _) => Task.FromResult(new ConnectionTestResult(true, settings.BaseUrl!, "1.0")));

        Assert.Equal(new ConnectionTestResult(true, "http://example.test", "1.0"), result);
    }

    [Fact]
    public async Task RunConnectionTestAsync_WhenTheServerIsUnreachable_ReportsItAsAFailure()
    {
        var client = new TestApiClient(Substitute.For<IHttpClientFactory>(), new TestSettings());

        var result = await client.TestConnectionAsync((_, _, _) => throw new HttpRequestException("refused"));

        Assert.Equal(new ConnectionTestResult(false, "Could not reach TestService: refused"), result);
    }
}
