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

/// <summary>The /api/v1 movie lookup, and the movie writes that go through javinizer-go or the bulk .nfo push, with both substituted
/// (<see cref="FakeIntegrationsApiAppFactory"/>): the fetch → apply handoff, its 410s, the 422, 502 and 503, and the push's
/// 409 while one is running.</summary>
public sealed class MovieWriteIntegrationApiEndpointsTests(FakeIntegrationsApiAppFactory factory) : IClassFixture<FakeIntegrationsApiAppFactory>
{
    private static HttpContent Body(object value) => new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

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
        var client = factory.CreateApiClient();

        var fetch = await (await client.PostAsync($"/api/v1/movies/{movie.Id}/metadata/javinizer/fetch", null)).JsonAsync();
        var fetchId = fetch.GetProperty("fetchId").GetString();
        var diff = fetch.GetProperty("diff").EnumerateArray().ToDictionary(d => d.GetProperty("field").GetString()!);

        Assert.Matches("^[0-9a-f]{32}$", fetchId);
        Assert.EndsWith("Z", fetch.GetProperty("expiresAt").GetString());
        Assert.Equal("APIJF-1 Old Title", diff["title"].GetProperty("current").GetString());
        Assert.Equal("APIJF-1 New Title", diff["title"].GetProperty("incoming").GetString());
        Assert.True(diff["title"].GetProperty("changed").GetBoolean());
        Assert.True(diff["studio"].GetProperty("changed").GetBoolean());
        Assert.False(diff["label"].GetProperty("changed").GetBoolean());

        var applied = await (await client.PostAsync($"/api/v1/movies/{movie.Id}/metadata/javinizer/apply", Body(new { fetchId, fields = new[] { "title" } }))).JsonAsync();

        Assert.Equal("APIJF-1 New Title", applied.GetProperty("title").GetString());
        Assert.Equal("Old Studio", applied.GetProperty("studio").GetString());
    }

    [Fact]
    public async Task JavinizerApply_AnotherMoviesFetch_Is410()
    {
        var fetched = await SeedMovieAsync(new Movie { Code = "APIJF-2" });
        var other = await SeedMovieAsync(new Movie { Code = "APIJF-3", MetaTitle = "Untouched" });
        ConfigureJavinizer("APIJF-2", new JavinizerScrapeResult(true, new MovieViewDto { Id = "APIJF-2", Title = "Scraped" }, null));
        var client = factory.CreateApiClient();

        var fetchId = (await (await client.PostAsync($"/api/v1/movies/{fetched.Id}/metadata/javinizer/fetch", null)).JsonAsync()).GetProperty("fetchId").GetString();
        await (await client.PostAsync($"/api/v1/movies/{other.Id}/metadata/javinizer/apply", Body(new { fetchId, fields = new[] { "title" } }))).ProblemAsync(HttpStatusCode.Gone);

        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.Equal("Untouched", (await db.Movies.SingleAsync(m => m.Id == other.Id)).MetaTitle);
    }

    [Fact]
    public async Task JavinizerFetch_ScrapeFails_Is502_WithoutServerPaths()
    {
        var movie = await SeedMovieAsync(new Movie { Code = "APIJF-4" });
        ConfigureJavinizer("APIJF-4", new JavinizerScrapeResult(false, null, "Couldn't read /srv/javinizer/cache/APIJF-4.json"));

        var problem = await (await factory.CreateApiClient().PostAsync($"/api/v1/movies/{movie.Id}/metadata/javinizer/fetch", null)).ProblemAsync(HttpStatusCode.BadGateway);

        Assert.Equal("Couldn't read …", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task JavinizerFetch_UnknownRelease_Is422()
    {
        var movie = await SeedMovieAsync(new Movie { Code = "APIJF-6" });
        ConfigureJavinizer("APIJF-6", new JavinizerScrapeResult(false, null, "javinizer-go returned 404: Movie not found", JavinizerScrapeFailure.NotFound));

        await (await factory.CreateApiClient().PostAsync($"/api/v1/movies/{movie.Id}/metadata/javinizer/fetch", null)).ProblemAsync(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Lookup_JavinizerFails_Is502_WithoutServerPaths()
    {
        ConfigureJavinizer("APILK-502", new JavinizerScrapeResult(false, null, "Couldn't read /srv/javinizer/cache/APILK-502.json"));

        var problem = await (await factory.CreateApiClient().GetAsync("/api/v1/movies/lookup?code=APILK-502")).ProblemAsync(HttpStatusCode.BadGateway);

        Assert.DoesNotContain("/srv", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Lookup_JavinizerKnowsNoSuchRelease_Is404()
    {
        ConfigureJavinizer("APILK-404", new JavinizerScrapeResult(false, null, "javinizer-go returned 404: Movie not found", JavinizerScrapeFailure.NotFound));

        await (await factory.CreateApiClient().GetAsync("/api/v1/movies/lookup?code=APILK-404")).ProblemAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task JavinizerFetch_NoSettings_Is503()
    {
        var movie = await SeedMovieAsync(new Movie { Code = "APIJF-5" });
        factory.Javinizer.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);
        try
        {
            await (await factory.CreateApiClient().PostAsync($"/api/v1/movies/{movie.Id}/metadata/javinizer/fetch", null)).ProblemAsync(HttpStatusCode.ServiceUnavailable);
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
        var client = factory.CreateApiClient();

        try
        {
            await (await client.PostAsync("/api/v1/nfo/push", Body(new { movieIds = new[] { movie.Id }, includeExternal = true }))).JsonAsync(HttpStatusCode.Accepted);
            await (await client.PostAsync("/api/v1/nfo/push", Body(new { movieIds = new[] { movie.Id } }))).ProblemAsync(HttpStatusCode.Conflict);
        }
        finally
        {
            release.SetResult(new NfoDriftPushResult(0, 0, 0, 0));
        }
        await Poll.UntilAsync(() => !launcher.IsRunning, intervalMs: 50);
        Assert.False(launcher.IsRunning);
        await factory.NfoSync.Received(1).PushNfoDriftAsync(
            Arg.Is<IReadOnlyList<int>>(ids => ids.SequenceEqual(new[] { movie.Id })), true, Arg.Any<IProgress<TaskProgress>?>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("2024-05-01", null, false, "B,C,E")]
    [InlineData(null, "2024-05-02", false, "A,B,C")]
    [InlineData("2024-05-01", "2024-05-02", false, "B,C")]
    [InlineData("2024-05-01", "2024-05-02", true, "B,C,D")]
    [InlineData(null, null, false, "A,B,C,E,F")]
    public async Task NfoPush_ByReleaseDate_TakesOnlyTheDriftingMoviesInTheRange(string? from, string? to, bool includeExternal, string expected)
    {
        var prefix = $"APIPD{Guid.NewGuid():N}-";
        Movie Drifting(string name, DateTime? date, NfoDriftKind drift = NfoDriftKind.JavbuddyChanged) => new() { Code = prefix + name, MetaReleaseDate = date, NfoDriftKind = drift };
        var names = new Dictionary<int, string>();
        foreach (var movie in new[]
        {
            Drifting("A", new(2024, 4, 30)), Drifting("B", new(2024, 5, 1)), Drifting("C", new(2024, 5, 2, 23, 59, 0)),
            Drifting("D", new(2024, 5, 2), NfoDriftKind.ExternalEdit), Drifting("E", new(2024, 5, 3)), Drifting("F", null),
            Drifting("G", new(2024, 5, 1), NfoDriftKind.None),
        })
        {
            names[(await SeedMovieAsync(movie)).Id] = movie.Code[prefix.Length..];
        }
        IReadOnlyList<int>? pushed = null;
        factory.NfoSync.PushNfoDriftAsync(Arg.Do<IReadOnlyList<int>>(ids => pushed = ids), includeExternal, Arg.Any<IProgress<TaskProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(new NfoDriftPushResult(0, 0, 0, 0));
        var launcher = factory.Services.GetRequiredService<NfoDriftPushLauncher>();

        var accepted = await (await factory.CreateApiClient().PostAsync("/api/v1/nfo/push",
            Body(new { filter = new { codePrefix = prefix, releasedFrom = from, releasedTo = to }, includeExternal }))).JsonAsync(HttpStatusCode.Accepted);
        await Poll.UntilAsync(() => !launcher.IsRunning, intervalMs: 50);

        Assert.NotNull(pushed);
        Assert.Equal(expected, string.Join(",", pushed.Select(id => names[id]).Order(StringComparer.Ordinal)));
        Assert.Equal(pushed.Count, accepted.GetProperty("movieCount").GetInt32());
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("2024-05-01", "")]
    [InlineData(" ", null)]
    public async Task NfoPush_WithABlankReleaseDate_Is400_AndStartsNothing(string? from, string? to)
    {
        await SeedMovieAsync(new Movie { Code = $"APIPB{Guid.NewGuid():N}-1", NfoDriftKind = NfoDriftKind.ExternalEdit });
        var launcher = factory.Services.GetRequiredService<NfoDriftPushLauncher>();
        factory.NfoSync.ClearReceivedCalls();

        await (await factory.CreateApiClient().PostAsync("/api/v1/nfo/push",
            Body(new { filter = new { releasedFrom = from, releasedTo = to }, includeExternal = true }))).ProblemAsync(HttpStatusCode.BadRequest);

        Assert.False(launcher.IsRunning);
        await factory.NfoSync.DidNotReceive().PushNfoDriftAsync(
            Arg.Any<IReadOnlyList<int>>(), Arg.Any<bool>(), Arg.Any<IProgress<TaskProgress>?>(), Arg.Any<CancellationToken>());
    }
}
