using System.Net;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Startup;

/// <summary>The /api/v1/discover add and dismiss routes against the real app (in-memory TestServer, every integration
/// blank, so an added release gets its metadata from the candidate). Each test seeds its own codes, since the class
/// shares one app and database.</summary>
public sealed class DiscoverWriteApiEndpointsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    private HttpClient Client()
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiAppFactory.Key);
        return client;
    }

    private static async Task<JsonElement> ProblemAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {body}");
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var problem = JsonDocument.Parse(body);
        return problem.RootElement.Clone();
    }

    private async Task<T> SeedAsync<T>(T entity) where T : class
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.Add(entity);
            await db.SaveChangesAsync();
        }
        factory.Services.GetRequiredService<R18DevLibrarySnapshotCache>().Invalidate();
        return entity;
    }

    private static DiscoveredMovieCandidate Candidate(string code, DiscoveredMovieStatus status = DiscoveredMovieStatus.New) => new()
    {
        Code = code,
        Title = $"{code} studio title",
        Studio = "S1",
        SourceName = "S1",
        Status = status,
    };

    private async Task<DiscoveredMovieStatus> StatusOfAsync(int candidateId)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        return (await db.DiscoveredMovieCandidates.AsNoTracking().SingleAsync(c => c.Id == candidateId)).Status;
    }

    [Fact]
    public async Task Add_Is201_WithLocationAndTheMovie_AndTheReleaseLeavesTheList()
    {
        var candidate = await SeedAsync(Candidate("DISCADD-101"));

        var response = await Client().PostAsync($"/api/v1/discover/{candidate.Id}/add", null);

        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, body);
        using var json = JsonDocument.Parse(body);
        var id = json.RootElement.GetProperty("id").GetInt32();
        Assert.Equal($"/api/v1/movies/{id}", response.Headers.Location?.OriginalString);
        Assert.Equal("DISCADD-101", json.RootElement.GetProperty("code").GetString());
        Assert.Equal("Missing", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("DISCADD-101 studio title", json.RootElement.GetProperty("title").GetString());
        Assert.Equal(DiscoveredMovieStatus.Added, await StatusOfAsync(candidate.Id));
    }

    [Fact]
    public async Task Add_ACodeTheLibraryTracks_Is409_NamingTheMovie_AndTheReleaseLeavesTheList()
    {
        var movie = await SeedAsync(new Movie { Code = "DISCDUP-7", Status = MovieStatus.Got });
        var candidate = await SeedAsync(Candidate("DISCDUP-007"));

        var problem = await ProblemAsync(await Client().PostAsync($"/api/v1/discover/{candidate.Id}/add", null), HttpStatusCode.Conflict);

        Assert.Equal(movie.Id, problem.GetProperty("movieId").GetInt32());
        Assert.Equal("DISCDUP-7", problem.GetProperty("matchedCode").GetString());
        Assert.Equal(DiscoveredMovieStatus.Added, await StatusOfAsync(candidate.Id));
    }

    [Fact]
    public async Task Dismiss_Is204_AndDismissingAgainIsTheSame()
    {
        var candidate = await SeedAsync(Candidate("DISCDISMISS-1"));
        var client = Client();

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/discover/{candidate.Id}/dismiss", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/v1/discover/{candidate.Id}/dismiss", null)).StatusCode);
        Assert.Equal(DiscoveredMovieStatus.Dismissed, await StatusOfAsync(candidate.Id));
    }

    [Fact]
    public async Task Dismiss_AReleaseAlreadyAdded_Is409()
    {
        var candidate = await SeedAsync(Candidate("DISCADDED-1", DiscoveredMovieStatus.Added));

        await ProblemAsync(await Client().PostAsync($"/api/v1/discover/{candidate.Id}/dismiss", null), HttpStatusCode.Conflict);
        Assert.Equal(DiscoveredMovieStatus.Added, await StatusOfAsync(candidate.Id));
    }

    [Theory]
    [InlineData("add")]
    [InlineData("dismiss")]
    public async Task UnknownCandidate_Is404(string action)
    {
        await ProblemAsync(await Client().PostAsync($"/api/v1/discover/999999/{action}", null), HttpStatusCode.NotFound);
    }
}
