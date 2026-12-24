using System.Net;
using System.Text;
using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.Services.Movies;

/// <summary>When a rescan clears a movie's Jellyfin link and when it keeps it (#424), with the real
/// <see cref="JellyfinClient"/> against a fake server.</summary>
public sealed class MovieRescanJellyfinLinkTests : IDisposable
{
    private const string LinkedId = "0123456789abcdef0123456789abcdef";
    private const string OtherId = "fedcba9876543210fedcba9876543210";
    private const string ServerId = "server-1";
    private const string Idle = """[{"Key":"Other","State":"Running"},{"Key":"RefreshLibrary","State":"Idle"}]""";
    private const string None = """{"Items":[],"TotalRecordCount":0,"StartIndex":0}""";
    private static readonly DateTime CheckedAt = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly TestDbContextFactory factory = new();
    private readonly FakeJellyfin server = new();
    private List<string> offlineRoots = [];

    public void Dispose() => factory.Dispose();

    /// <summary>A Jellyfin that has the linked item, which is ABP-1234, and answers the search with nothing.</summary>
    private sealed class FakeJellyfin
    {
        public (HttpStatusCode Status, string Body) Search = (HttpStatusCode.OK, None);
        public (HttpStatusCode Status, string Body) Info = (HttpStatusCode.OK, $$"""{"Id":"{{ServerId}}","Version":"10.11.5"}""");
        public (HttpStatusCode Status, string Body) Tasks = (HttpStatusCode.OK, Idle);
        public (HttpStatusCode Status, string Body) Linked = (HttpStatusCode.OK, Item(LinkedId, "/media/ABP-1234/ABP-1234.mkv", "ABP-1234 Title"));
        public (HttpStatusCode Status, string Body) Ancestors = (HttpStatusCode.OK, "[]");
        public (HttpStatusCode Status, string Body) User = (HttpStatusCode.BadRequest, ""); // an API key has no user
        public string ContentType = "application/json";
        public Func<string, Task>? OnRequest;
        public List<string> Requests { get; } = [];

        public async Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.PathAndQuery;
            Requests.Add(url);
            if (OnRequest is { } hook) await hook(url);
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("MediaBrowser Token=\"testkey\"", request.Headers.GetValues("Authorization").Single());
            var (status, body) = url switch
            {
                "/System/Info" => Info,
                "/ScheduledTasks" => Tasks,
                "/Users/Me" => User,
                $"/Items/{LinkedId}/Ancestors" => Ancestors,
                _ when url.StartsWith($"/Items?ids={LinkedId}&", StringComparison.Ordinal) => Linked,
                _ when url.Contains("searchTerm=", StringComparison.Ordinal) => Search,
                _ => throw new InvalidOperationException($"Unexpected request: {url}"),
            };
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, ContentType) };
        }
    }

    private static string Item(string id, string? path, string name) =>
        System.Text.Json.JsonSerializer.Serialize(new { Items = new[] { new { Id = id, ServerId, Name = name, Path = path } } });

    private async Task<int> SeedAsync(string itemId = LinkedId, string? serverId = ServerId, bool enabled = true, string? apiKey = "testkey")
    {
        await using var db = await factory.CreateDbContextAsync();
        db.JellyfinSettings.Add(new JellyfinSettings { BaseUrl = "http://jellyfin.test", ApiKey = apiKey, Enabled = enabled });
        var movie = new Movie
        {
            Code = "ABP-123",
            Status = MovieStatus.Got,
            JellyfinItemId = itemId,
            JellyfinServerId = serverId,
            JellyfinCheckedAt = CheckedAt,
        };
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        return movie.Id;
    }

    private async Task<(MovieRescanResult Result, Movie Movie)> RescanAsync(int movieId)
    {
        var library = Substitute.For<ITestLocalLibrary>();
        library.TryGetMetadataAsync(Arg.Any<string>(), Arg.Any<CancellationToken>(), false).Returns(new LocalLookupResult(false, null, null, null));
        library.AnyRootReachableAsync(Arg.Any<CancellationToken>()).Returns(false);
        library.GetUnreachableRootPathsAsync(Arg.Any<CancellationToken>()).Returns(_ => offlineRoots);
        var jellyfin = new JellyfinClient(new FakeHttpClientFactory(new FakeHttpMessageHandler(server.RespondAsync)), factory, new ConfigurationBuilder().Build());
        var service = new MovieRescanService(factory, library, library, library, library, Substitute.For<IJavinizerClient>(), jellyfin,
            Substitute.For<INfoSyncService>(), Substitute.For<ITrickplayTrigger>(), TestServices.MovieChangeNotifier(),
            NullLogger<MovieRescanService>.Instance, TestServices.TaskActivityTracker());

        var result = await service.RescanAsync(movieId);
        Assert.True(result.Success);
        await using var db = await factory.CreateDbContextAsync();
        return (result, await db.Movies.AsNoTracking().SingleAsync(m => m.Id == movieId));
    }

    private static void AssertCleared((MovieRescanResult Result, Movie Movie) outcome)
    {
        Assert.Null(outcome.Movie.JellyfinItemId);
        Assert.Null(outcome.Movie.JellyfinServerId);
        Assert.Null(outcome.Movie.JellyfinRetryAt);
        Assert.True(outcome.Movie.JellyfinCheckedAt > CheckedAt);
        Assert.True(outcome.Result.JellyfinLinkCleared);
        Assert.Contains("Removed the Jellyfin link", outcome.Result.Message);
    }

    private static void AssertKept((MovieRescanResult Result, Movie Movie) outcome, string itemId = LinkedId)
    {
        Assert.Equal(itemId, outcome.Movie.JellyfinItemId);
        Assert.False(outcome.Result.JellyfinLinkCleared);
        Assert.StartsWith("Rescan completed.", outcome.Result.Message);
        Assert.DoesNotContain("Jellyfin", outcome.Result.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheLinkedItemIsASimilarCode_Clears(bool searchReturnsIt)
    {
        if (searchReturnsIt) server.Search = server.Linked;

        AssertCleared(await RescanAsync(await SeedAsync()));
    }

    [Fact]
    public async Task TheLinkedItemIsGone_Clears()
    {
        server.Linked = (HttpStatusCode.OK, None);
        server.Ancestors = (HttpStatusCode.NotFound, "");

        AssertCleared(await RescanAsync(await SeedAsync()));
    }

    /// <summary>The page of a proxy that lets only some paths through.</summary>
    [Theory]
    [InlineData("text/html")]
    [InlineData("text/plain")]
    public async Task TheNotFoundIsNotJellyfins_Keeps(string contentType)
    {
        server.Linked = (HttpStatusCode.OK, None);
        server.Ancestors = (HttpStatusCode.NotFound, "404 page not found");
        server.OnRequest = url =>
        {
            server.ContentType = url.EndsWith("/Ancestors", StringComparison.Ordinal) ? contentType : "application/json";
            return Task.CompletedTask;
        };

        AssertKept(await RescanAsync(await SeedAsync()));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task TheKeyIsAUsersToken_WhoMayNotSeeTheItem_Keeps(HttpStatusCode status)
    {
        server.Linked = (HttpStatusCode.OK, None);
        server.Ancestors = (HttpStatusCode.NotFound, "");
        server.User = (status, "{}");

        AssertKept(await RescanAsync(await SeedAsync()));
    }

    [Fact]
    public async Task TheLinkedItemIsGone_WhileALibraryRootIsOffline_Keeps()
    {
        server.Linked = (HttpStatusCode.OK, None);
        server.Ancestors = (HttpStatusCode.NotFound, "");
        offlineRoots = ["/media"];

        AssertKept(await RescanAsync(await SeedAsync()));
    }

    [Theory]
    [InlineData("XABP-123", MovieStatus.Got, true)]
    [InlineData("xabp-123", MovieStatus.Got, true)]
    [InlineData("XABP-123", MovieStatus.Missing, false)]
    [InlineData("YABP-123", MovieStatus.Got, false)]
    [InlineData(null, MovieStatus.Got, false)]
    public async Task LettersInFrontOfTheCode_ClearOnlyWhenThatIsAnotherMovieInTheLibrary(string? otherCode, MovieStatus status, bool cleared)
    {
        server.Linked = (HttpStatusCode.OK, Item(LinkedId, "/media/XABP-123.mkv", "XABP-123"));
        var movieId = await SeedAsync();
        if (otherCode is not null)
        {
            await using var db = await factory.CreateDbContextAsync();
            db.Movies.Add(new Movie { Code = otherCode, Status = status });
            await db.SaveChangesAsync();
        }

        var outcome = await RescanAsync(movieId);
        if (cleared) AssertCleared(outcome);
        else AssertKept(outcome);
    }

    [Theory]
    [InlineData(false, "testkey")]
    [InlineData(true, null)]
    public async Task JellyfinDisabledOrNotConfigured_Keeps_AndAsksNothing(bool enabled, string? apiKey)
    {
        AssertKept(await RescanAsync(await SeedAsync(enabled: enabled, apiKey: apiKey)));
        Assert.Empty(server.Requests);
    }

    public enum Request { Search, Info, Tasks, Linked, Ancestors }

    public static TheoryData<Request, HttpStatusCode, string> BadAnswers()
    {
        var data = new TheoryData<Request, HttpStatusCode, string>();
        foreach (var request in Enum.GetValues<Request>())
        {
            data.Add(request, HttpStatusCode.Unauthorized, "");
            data.Add(request, HttpStatusCode.InternalServerError, "");
            data.Add(request, HttpStatusCode.ServiceUnavailable, "");
            // For the ancestors, 404 is the answer that the item is gone.
            if (request != Request.Ancestors) data.Add(request, HttpStatusCode.NotFound, "");
            data.Add(request, HttpStatusCode.OK, "<html>Sign in</html>");
            data.Add(request, HttpStatusCode.OK, "");
            // An empty search doesn't decide anything, so these two only matter for the others.
            if (request != Request.Search) data.Add(request, HttpStatusCode.OK, "null");
            if (request is not (Request.Tasks or Request.Search)) data.Add(request, HttpStatusCode.OK, "{}");
            if (request is Request.Tasks) data.Add(request, HttpStatusCode.OK, "[]");
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(BadAnswers))]
    public async Task ARequestFailsOrItsAnswerIsIncomplete_Keeps(Request request, HttpStatusCode status, string body)
    {
        // Without the bad answer this is the "gone" case, which clears.
        server.Linked = (HttpStatusCode.OK, None);
        server.Ancestors = (HttpStatusCode.NotFound, "");
        switch (request)
        {
            case Request.Search: server.Search = (status, body); break;
            case Request.Info: server.Info = (status, body); break;
            case Request.Tasks: server.Tasks = (status, body); break;
            case Request.Linked: server.Linked = (status, body); break;
            case Request.Ancestors: server.Ancestors = (status, body); break;
        }

        AssertKept(await RescanAsync(await SeedAsync()));
    }

    [Theory]
    [InlineData("searchTerm=")]
    [InlineData("/System/Info")]
    [InlineData("/ScheduledTasks")]
    [InlineData("/Items?ids=")]
    public async Task ATimeoutOrLostConnection_Keeps(string failing)
    {
        var movieId = await SeedAsync();
        foreach (var failure in new Exception[] { new TaskCanceledException(), new HttpRequestException("refused") })
        {
            server.OnRequest = url => url.Contains(failing, StringComparison.Ordinal) ? throw failure : Task.CompletedTask;
            AssertKept(await RescanAsync(movieId));
        }
    }

    [Theory]
    [InlineData("Running")]
    [InlineData("Cancelling")]
    public async Task ALibraryScanIsRunning_Keeps(string state)
    {
        server.Linked = (HttpStatusCode.OK, None);
        server.Ancestors = (HttpStatusCode.NotFound, "");
        server.Tasks = (HttpStatusCode.OK, Idle.Replace("\"Idle\"", $"\"{state}\""));

        AssertKept(await RescanAsync(await SeedAsync()));
    }

    [Theory]
    [InlineData("/media/ABP-123/ABP-123.mkv", "A title without the code")] // the search can't find this one
    [InlineData("/media/118abp00123.mp4", "A title")]
    [InlineData("/media/ABP-123A.mkv", "ABP-123A")]
    [InlineData("/media/A title.mkv", "A title")]
    [InlineData(null, "ABP-1234")]
    public async Task TheLinkedItemMayBeTheMovie_Keeps(string? path, string name)
    {
        server.Linked = (HttpStatusCode.OK, Item(LinkedId, path, name));

        AssertKept(await RescanAsync(await SeedAsync()));
    }

    [Fact]
    public async Task TheListHidesTheItem_ButItExists_Keeps()
    {
        server.Linked = (HttpStatusCode.OK, None);

        AssertKept(await RescanAsync(await SeedAsync()));
        Assert.Contains($"/Items/{LinkedId}/Ancestors", server.Requests);
    }

    [Fact]
    public async Task AnotherItemIsReturnedThanAskedFor_Keeps()
    {
        server.Linked = (HttpStatusCode.OK, Item(OtherId, "/media/ABP-1234.mkv", "ABP-1234"));

        AssertKept(await RescanAsync(await SeedAsync()));
    }

    [Theory]
    [InlineData("server-2")]
    [InlineData(null)]
    public async Task TheLinkIsFromAnotherOrAnUnknownServer_Keeps(string? linkServerId)
    {
        AssertKept(await RescanAsync(await SeedAsync(serverId: linkServerId)));
    }

    [Fact]
    public async Task TheLinkedIdIsNotAJellyfinId_Keeps_AndIsNeverSent()
    {
        AssertKept(await RescanAsync(await SeedAsync(itemId: "not-an-id")), "not-an-id");
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task SeveralItemsMatch_LinksOne_WithoutCheckingTheOldLink()
    {
        server.Search = (HttpStatusCode.OK, $$"""{"Items":[{"Id":"{{OtherId}}","ServerId":"{{ServerId}}","Name":"ABP-123"},{"Id":"x","ServerId":"{{ServerId}}","Name":"ABP-123 4K"}]}""");

        AssertKept(await RescanAsync(await SeedAsync()), OtherId);
        Assert.Single(server.Requests);
    }

    [Theory]
    [InlineData(OtherId)] // the sync, or another rescan, linked the right item
    [InlineData(LinkedId)] // another rescan found the linked item to match after all
    public async Task TheLinkIsStoredAgainMeanwhile_Keeps(string newItemId)
    {
        var movieId = await SeedAsync();
        server.OnRequest = async url =>
        {
            if (!url.StartsWith("/Items?ids=", StringComparison.Ordinal)) return;
            await using var db = await factory.CreateDbContextAsync();
            var movie = await db.Movies.SingleAsync(m => m.Id == movieId);
            JellyfinMetadataMapper.ApplyMatch(movie, new JellyfinItemDto { Id = newItemId, ServerId = ServerId });
            await db.SaveChangesAsync();
        };

        AssertKept(await RescanAsync(movieId), newItemId);
    }

    [Fact]
    public async Task Clearing_IsNoEditOfTheMovie_AndKeepsOneMadeMeanwhile()
    {
        var movieId = await SeedAsync();
        await using var editing = await factory.CreateDbContextAsync();
        var edited = await editing.Movies.SingleAsync(m => m.Id == movieId);

        AssertCleared(await RescanAsync(movieId));
        edited.Title = "Edited";
        await editing.SaveChangesAsync();

        await using var db = await factory.CreateDbContextAsync();
        var movie = await db.Movies.AsNoTracking().SingleAsync(m => m.Id == movieId);
        Assert.Equal("Edited", movie.Title);
        Assert.Null(movie.JellyfinItemId);
    }
}
