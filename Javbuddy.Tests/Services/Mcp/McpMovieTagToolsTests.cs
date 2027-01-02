using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Mcp;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol.Protocol;
using NSubstitute;

namespace Javbuddy.Tests.Services.Mcp;

/// <summary>What tag_movie and untag_movie say when another edit of the same tag is saved after they read the movie and
/// before they save it.</summary>
public sealed class McpMovieTagToolsTests : IDisposable
{
    private readonly BeforeNextSave otherWriter = new();
    private readonly TestDbContextFactory factory;

    public McpMovieTagToolsTests() => factory = new TestDbContextFactory(otherWriter);

    public void Dispose() => factory.Dispose();

    [Fact]
    public async Task TagMovie_GivenTheTagMeanwhile_ChangedNothing()
    {
        var (movie, tag) = await SeedAsync(null);
        EditMeanwhile(movie, db => db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = tag.Id }));

        var result = await Tools().TagMovie(movie.Id, tag.Id);

        Assert.True(otherWriter.Ran);
        Assert.Equal($"Changed nothing: ABC-1 (id {movie.Id}) already had the tag Drama (id {tag.Id}).", Text(result));
        Assert.Equal($"Changed nothing: ABC-1 (id {movie.Id}) already had the tag Drama (id {tag.Id}).", Text(await Tools().TagMovie(movie.Id, tag.Id)));
    }

    [Fact]
    public async Task TagMovie_LosingTheTagMeanwhile_GaveIt()
    {
        var (movie, tag) = await SeedAsync(new MovieTag { IsExplicit = false, FromClips = true });
        EditMeanwhile(movie, db => db.MovieTags.RemoveRange(db.MovieTags));

        var result = await Tools().TagMovie(movie.Id, tag.Id);

        Assert.True(otherWriter.Ran);
        Assert.Equal($"Gave ABC-1 (id {movie.Id}) the tag Drama (id {tag.Id}).", Text(result));
        await using var db = await factory.CreateDbContextAsync();
        Assert.True((await db.MovieTags.SingleAsync()).IsExplicit);
    }

    [Theory]
    [InlineData(false, "Changed nothing: ABC-1 (id {0}) didn't have the tag Drama (id {1}).")]
    [InlineData(true, "Changed nothing: ABC-1 (id {0}) has the tag Drama (id {1}) only from its clips, which still carry it.")]
    public async Task UntagMovie_WithTheTagTakenOffMeanwhile_ChangedNothing(bool fromClips, string expected)
    {
        var (movie, tag) = await SeedAsync(new MovieTag { FromClips = fromClips });
        EditMeanwhile(movie, db =>
        {
            var link = db.MovieTags.Single();
            if (fromClips) link.IsExplicit = false;
            else db.MovieTags.Remove(link);
        });

        var result = await Tools().UntagMovie(movie.Id, tag.Id);

        Assert.True(otherWriter.Ran);
        Assert.NotEqual(true, result.IsError);
        Assert.Equal(string.Format(System.Globalization.CultureInfo.InvariantCulture, expected, movie.Id, tag.Id), Text(result));
    }

    /// <summary>Saves another edit of the movie, which raises its version, just before the next save.</summary>
    private void EditMeanwhile(Movie movie, Action<AppDbContext> edit) => otherWriter.Do(async () =>
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.Movies.FindAsync(movie.Id);
        edit(db);
        await db.SaveChangesAsync();
    });

    private async Task<(Movie Movie, Tag Tag)> SeedAsync(MovieTag? link)
    {
        var (movie, tag) = (new Movie { Code = "ABC-1" }, new Tag { Name = "Drama" });
        await factory.AddRangeAsync(movie, tag);
        if (link is not null)
        {
            (link.MovieId, link.TagId) = (movie.Id, tag.Id);
            await factory.AddAsync(link);
        }
        return (movie, tag);
    }

    private McpMovieWriteTools Tools() => new(
        Substitute.For<IMovieAddService>(), Substitute.For<ILibraryCodeMatcher>(), Substitute.For<IMovieService>(), TestServices.MovieDetailQueryService(factory),
        Substitute.For<IMovieCleanupService>(), Substitute.For<IMovieRescanService>(), Substitute.For<IMovieBulkEditService>(),
        TestServices.TagService(factory, Substitute.For<INfoSyncService>()), Substitute.For<IActorService>(), new ApiHandoffCache(TimeProvider.System));

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(result.Content[0]).Text;
}
