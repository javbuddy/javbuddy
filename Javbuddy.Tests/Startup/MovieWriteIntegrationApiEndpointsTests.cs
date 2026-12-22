using System.Net;
using System.Text;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

/// <summary>The /api/v1 movie writes that go through javinizer-go or the bulk .nfo push, with both substituted
/// (<see cref="FakeIntegrationsApiAppFactory"/>): the fetch → apply handoff, its 410s, the 502 and 503, and the push's
/// 409 while one is running.</summary>
public sealed class MovieWriteIntegrationApiEndpointsTests(FakeIntegrationsApiAppFactory factory) : IClassFixture<FakeIntegrationsApiAppFactory>
{
    private HttpClient Client()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiAppFactory.Key);
        return client;
    }

    private static HttpContent Body(object value) => new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {body}");
        using var document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {body}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(body);
        return problem.RootElement.Clone();
    }

    private async Task<Movie> SeedMovieAsync(Movie movie)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        return movie;
    }

    private void ConfigureJavinizer(string code, JavinizerScrapeResult result)
    {
        factory.Javinizer.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://javinizer.test");
        factory.Javinizer.ScrapeAsync(code, Arg.Any<CancellationToken>()).Returns(result);
    }

    [Fact]
    public async Task JavinizerFetchThenApply_AppliesOnlyTheChosenFields()
    {
        var movie = await SeedMovieAsync(new Movie { Code = "APIJF-1", MetaTitle = "APIJF-1 Old Title", MetaStudio = "Old Studio" });
        ConfigureJavinizer("APIJF-1", new JavinizerScrapeResult(true, new MovieViewDto { Id = "APIJF-1", Title = "New Title", Maker = "New Studio" }, null));
        var client = Client();

        var fetch = await JsonAsync(await client.PostAsync($"/api/v1/movies/{movie.Id}/metadata/javinizer/fetch", null));
        var fetchId = fetch.GetProperty("fetchId").GetString();
        var diff = fetch.GetProperty("diff").EnumerateArray().ToDictionary(d => d.GetProperty("field").GetString()!);

        Assert.Matches("^[0-9a-f]{32}$", fetchId);
        Assert.EndsWith("Z", fetch.GetProperty("expiresAt").GetString());
        Assert.Equal("APIJF-1 Old Title", diff["title"].GetProperty("current").GetString());
        Assert.Equal("APIJF-1 New Title", diff["title"].GetProperty("incoming").GetString());
        Assert.True(diff["title"].GetProperty("changed").GetBoolean());
        Assert.True(diff["studio"].GetProperty("changed").GetBoolean());
        Assert.False(diff["label"].GetProperty("changed").GetBoolean());

        var applied = await JsonAsync(await client.PostAsync($"/api/v1/movies/{movie.Id}/metadata/javinizer/apply", Body(new { fetchId, fields = new[] { "title" } })));

        Assert.Equal("APIJF-1 New Title", applied.GetProperty("title").GetString());
        Assert.Equal("Old Studio", applied.GetProperty("studio").GetString());
    }

    [Fact]
    public async Task JavinizerApply_AnotherMoviesFetch_Is410()
    {
        var fetched = await SeedMovieAsync(new Movie { Code = "APIJF-2" });
        var other = await SeedMovieAsync(new Movie { Code = "APIJF-3", MetaTitle = "Untouched" });
        ConfigureJavinizer("APIJF-2", new JavinizerScrapeResult(true, new MovieViewDto { Id = "APIJF-2", Title = "Scraped" }, null));
        var client = Client();

        var fetchId = (await JsonAsync(await client.PostAsync($"/api/v1/movies/{fetched.Id}/metadata/javinizer/fetch", null))).GetProperty("fetchId").GetString();
        await ProblemAsync(await client.PostAsync($"/api/v1/movies/{other.Id}/metadata/javinizer/apply", Body(new { fetchId, fields = new[] { "title" } })), HttpStatusCode.Gone);

        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.Equal("Untouched", (await db.Movies.SingleAsync(m => m.Id == other.Id)).MetaTitle);
    }

    [Fact]
    public async Task JavinizerFetch_ScrapeFails_Is502_WithoutServerPaths()
    {
        var movie = await SeedMovieAsync(new Movie { Code = "APIJF-4" });
        ConfigureJavinizer("APIJF-4", new JavinizerScrapeResult(false, null, "Couldn't read /srv/javinizer/cache/APIJF-4.json"));

        var problem = await ProblemAsync(await Client().PostAsync($"/api/v1/movies/{movie.Id}/metadata/javinizer/fetch", null), HttpStatusCode.BadGateway);

        Assert.Equal("Couldn't read …", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task JavinizerFetch_NoSettings_Is503()
    {
        var movie = await SeedMovieAsync(new Movie { Code = "APIJF-5" });
        factory.Javinizer.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);
        try
        {
            await ProblemAsync(await Client().PostAsync($"/api/v1/movies/{movie.Id}/metadata/javinizer/fetch", null), HttpStatusCode.ServiceUnavailable);
        }
        finally
        {
            factory.Javinizer.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns("http://javinizer.test");
        }
    }

    [Fact]
    public async Task NfoPush_WhileOneIsRunning_Is409()
    {
        var movie = await SeedMovieAsync(new Movie { Code = "APIPUSH-9" });
        var release = new TaskCompletionSource<NfoDriftPushResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        factory.NfoSync.PushNfoDriftAsync(Arg.Any<IReadOnlyList<int>>(), Arg.Any<bool>(), Arg.Any<IProgress<TaskProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(release.Task);
        var launcher = factory.Services.GetRequiredService<NfoDriftPushLauncher>();
        var client = Client();

        try
        {
            await JsonAsync(await client.PostAsync("/api/v1/nfo/push", Body(new { movieIds = new[] { movie.Id }, includeExternal = true })), HttpStatusCode.Accepted);
            await ProblemAsync(await client.PostAsync("/api/v1/nfo/push", Body(new { movieIds = new[] { movie.Id } })), HttpStatusCode.Conflict);
        }
        finally
        {
            release.SetResult(new NfoDriftPushResult(0, 0, 0, 0));
        }
        for (var i = 0; i < 200 && launcher.IsRunning; i++) await Task.Delay(50);
        Assert.False(launcher.IsRunning);
        await factory.NfoSync.Received(1).PushNfoDriftAsync(
            Arg.Is<IReadOnlyList<int>>(ids => ids.SequenceEqual(new[] { movie.Id })), true, Arg.Any<IProgress<TaskProgress>?>(), Arg.Any<CancellationToken>());
    }
}
