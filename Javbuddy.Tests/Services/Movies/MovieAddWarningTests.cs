using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Mcp;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.R18Dev;
using Javbuddy.Startup.Api;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Http.HttpResults;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace Javbuddy.Tests.Services.Movies;

/// <summary>What the API and MCP answer for an add whose wait for another one's lookup ran out, and for one that had nothing to
/// wait for.</summary>
public sealed class MovieAddWarningTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();
    private readonly IMovieAddService adds = Substitute.For<IMovieAddService>();
    private readonly LibraryCodeMatcher matcher;

    public MovieAddWarningTests() => matcher = new LibraryCodeMatcher(new R18DevLibrarySnapshotCache(factory, TimeProvider.System, TestServices.MovieChangeNotifier()));

    public void Dispose() => factory.Dispose();

    private async Task<int> ExistingAsync(string? warning)
    {
        var movie = await factory.AddAsync(new Movie { Code = "ABC-123" });
        adds.AddIfNotTrackedAsync("ABC-123", Arg.Any<CancellationToken>())
            .Returns(new MovieAddOutcome(null, new Movie { Id = movie.Id, Code = movie.Code, Status = movie.Status }) { Warning = warning });
        return movie.Id;
    }

    [Theory]
    [InlineData(null)]
    [InlineData(MovieAddService.StillLookedUp)]
    public async Task AddMovie_Tool(string? warning)
    {
        var id = await ExistingAsync(warning);
        var tools = new McpMovieWriteTools(
            adds, matcher, Substitute.For<IMovieService>(), TestServices.MovieDetailQueryService(factory),
            Substitute.For<IMovieCleanupService>(), Substitute.For<IMovieRescanService>(), Substitute.For<IMovieBulkEditService>(),
            TestServices.TagService(factory, Substitute.For<INfoSyncService>()), Substitute.For<IActorService>(), new ApiHandoffCache(TimeProvider.System));

        var result = await tools.AddMovie("ABC-123");

        Assert.Equal(
            $"Already in the library: ABC-123 (id {id}), wanted.{(warning is null ? "" : $" Warning: {warning}")}",
            Assert.IsType<TextContentBlock>(result.Content[0]).Text);
        var json = Assert.IsType<JsonElement>(result.StructuredContent);
        Assert.Equal(warning, json.TryGetProperty("warning", out var value) ? value.GetString() : null);
        Assert.Equal(warning is not null, value.ValueKind == JsonValueKind.String);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(MovieAddService.StillLookedUp)]
    public async Task AddMovie_Route(string? warning)
    {
        var id = await ExistingAsync(warning);

        var result = await MovieWriteApiEndpoints.AddAsync(new MovieAddRequest("ABC-123"), adds, matcher, TestServices.MovieDetailQueryService(factory), default);

        var problem = Assert.IsType<ProblemHttpResult>(result);
        Assert.Equal(409, problem.StatusCode);
        Assert.Equal(id, problem.ProblemDetails.Extensions["movieId"]);
        Assert.Equal(warning is not null, problem.ProblemDetails.Extensions.TryGetValue("warning", out var value));
        Assert.Equal(warning, value);
    }
}
