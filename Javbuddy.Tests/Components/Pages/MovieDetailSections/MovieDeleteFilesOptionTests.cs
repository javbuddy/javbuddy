using Bunit;
using Javbuddy.Components.Pages.MovieDetailSections;
using Javbuddy.Services.Movies;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages.MovieDetailSections;

/// <summary>The Delete dialog's "Delete files from disk" toggle only appears when there is something to delete.</summary>
public class MovieDeleteFilesOptionTests : BunitContext
{
    private readonly IMovieService movieService = Substitute.For<IMovieService>();

    public MovieDeleteFilesOptionTests() => Services.AddSingleton(movieService);

    private IRenderedComponent<MovieDeleteFilesOption> RenderWith(MovieFolderDeletePreview preview)
    {
        movieService.GetFolderDeletePreviewAsync(7, Arg.Any<CancellationToken>()).Returns(preview);
        return Render<MovieDeleteFilesOption>(p => p.Add(x => x.MovieId, 7));
    }

    [Fact]
    public void NoFolder_HidesTheOption()
    {
        var cut = RenderWith(new MovieFolderDeletePreview(null, [], 0));

        Assert.DoesNotContain("Delete files from disk", cut.Markup);
    }

    [Fact]
    public void EmptyFolder_HidesTheOption()
    {
        var cut = RenderWith(new MovieFolderDeletePreview("/media/ABC-123", [], 0));

        Assert.DoesNotContain("Delete files from disk", cut.Markup);
    }

    [Fact]
    public void FolderWithFiles_ShowsTheOption()
    {
        var cut = RenderWith(new MovieFolderDeletePreview("/media/ABC-123", [new MovieFolderFile("ABC-123.mp4", 10)], 10));

        Assert.Contains("Delete files from disk", cut.Markup);
    }

    [Fact]
    public async Task ListingThatThrows_ShowsTheError_InsteadOfTheFiles()
    {
        var cut = RenderWith(new MovieFolderDeletePreview("/media/ABC-123", [new MovieFolderFile("ABC-123.mp4", 10)], 10));
        movieService.GetFolderDeletePreviewAsync(7, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));

        await cut.Find("input[type=checkbox]").ChangeAsync(true);
        cut.Render(p => p.Add(x => x.Checked, true));

        Assert.Equal("Could not list the movie's files: database is locked", cut.Find(".movie-delete-files-error").TextContent);
    }

    [Fact]
    public async Task OpeningThatThrows_ShowsTheError_AndTickingTheOptionTriesAgain()
    {
        movieService.GetFolderDeletePreviewAsync(7, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        var cut = Render<MovieDeleteFilesOption>(p => p.Add(x => x.MovieId, 7));

        Assert.Equal("Could not list the movie's files: database is locked", cut.Find(".movie-delete-files-error").TextContent);
        Assert.False(cut.Find("input[type=checkbox]").HasAttribute("checked"));

        movieService.GetFolderDeletePreviewAsync(7, Arg.Any<CancellationToken>())
            .Returns(new MovieFolderDeletePreview("/media/ABC-123", [new MovieFolderFile("ABC-123.mp4", 10)], 10));
        await cut.Find("input[type=checkbox]").ChangeAsync(true);
        cut.Render(p => p.Add(x => x.Checked, true));

        Assert.Empty(cut.FindAll(".movie-delete-files-error"));
        Assert.Contains("ABC-123.mp4", cut.Find(".movie-delete-files-list").TextContent);
    }
}
