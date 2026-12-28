using Bunit;
using Javbuddy.Components.Pages.MovieDetailSections;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages.MovieDetailSections;

public class MovieDeleteDialogTests : BunitContext
{
    private readonly IMovieService movieService = Substitute.For<IMovieService>();
    private readonly Movie movie = new() { Id = 7, Code = "ABC-123", MetaTitle = "A Title" };

    public MovieDeleteDialogTests()
    {
        JSInterop.AllowModalShell();
        Services.AddSingleton(movieService);
        movieService.GetFolderDeletePreviewAsync(7, Arg.Any<CancellationToken>()).Returns(new MovieFolderDeletePreview(null, [], 0));
    }

    private IRenderedComponent<MovieDeleteDialog> RenderDialog(bool show = true, Func<Task>? onClose = null) =>
        Render<MovieDeleteDialog>(p => p
            .Add(x => x.Movie, movie)
            .Add(x => x.Show, show)
            .Add(x => x.OnClose, () => onClose?.Invoke() ?? Task.CompletedTask));

    [Fact]
    public void WhileClosed_RendersNothing()
    {
        var cut = RenderDialog(show: false);

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void WhenOpened_AsksToConfirmAndLeavesTheFilesAloneByDefault()
    {
        var cut = RenderDialog();

        Assert.Contains("Video files on disk are left alone.", cut.Find(".delete-confirm-backdrop").TextContent);
        Assert.Contains("ABC-123", cut.Find(".modal-shell-title").TextContent);
    }

    [Fact]
    public void AMovieWithDownloads_WarnsThatTheyAreDeletedToo()
    {
        movieService.CountDownloadsAsync(7, Arg.Any<CancellationToken>()).Returns(new MovieDownloadCount(1, 1));

        Assert.Contains("record of its download is deleted too", RenderDialog().Find(".movie-delete-downloads-warning").TextContent);
    }

    [Fact]
    public async Task Confirming_DeletesTheMovieWithoutItsFolder_ClosesAndGoesToTheMoviesPage()
    {
        movieService.DeleteAsync(7, false, Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        var closed = 0;
        var cut = RenderDialog(onClose: () => { closed++; return Task.CompletedTask; });
        Services.GetRequiredService<NavigationManager>().NavigateTo("/movies/ABC-123");

        await cut.InvokeAsync(() => cut.Find(".delete-confirm-confirm-btn").Click());

        await movieService.Received(1).DeleteAsync(7, false, Arg.Any<CancellationToken>());
        Assert.Equal(1, closed);
        Assert.EndsWith("/", Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Fact]
    public async Task AFailedDelete_KeepsTheDialogOpenWithTheReason_AndStaysOnThePage()
    {
        movieService.DeleteAsync(7, false, Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("Refusing to delete."));
        var closed = 0;
        var cut = RenderDialog(onClose: () => { closed++; return Task.CompletedTask; });
        Services.GetRequiredService<NavigationManager>().NavigateTo("/movies/ABC-123");

        await cut.InvokeAsync(() => cut.Find(".delete-confirm-confirm-btn").Click());

        Assert.Contains("Refusing to delete.", cut.Find(".delete-confirm-backdrop .alert-danger").TextContent);
        Assert.Equal(0, closed);
        Assert.EndsWith("/movies/ABC-123", Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Fact]
    public async Task Cancelling_AsksTheParentToClose_WithoutDeleting()
    {
        var closed = 0;
        var cut = RenderDialog(onClose: () => { closed++; return Task.CompletedTask; });

        await cut.InvokeAsync(() => cut.Find(".delete-confirm-cancel-btn").Click());

        Assert.Equal(1, closed);
        await movieService.DidNotReceiveWithAnyArgs().DeleteAsync(default, default, default);
    }

    [Fact]
    public async Task ReopeningForgetsTheLastFailure()
    {
        movieService.DeleteAsync(7, false, Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("Refusing to delete."));
        var cut = RenderDialog();
        await cut.InvokeAsync(() => cut.Find(".delete-confirm-confirm-btn").Click());
        Assert.NotEmpty(cut.FindAll(".alert-danger"));

        cut.Render(p => p.Add(x => x.Show, false));
        cut.Render(p => p.Add(x => x.Show, true));

        Assert.Empty(cut.FindAll(".alert-danger"));
    }

    [Fact]
    public async Task ADeleteThatThrows_KeepsTheDialogOpenWithTheError()
    {
        movieService.DeleteAsync(7, false, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        var closed = 0;
        var cut = RenderDialog(onClose: () => { closed++; return Task.CompletedTask; });

        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();

        Assert.Equal("Could not delete the movie: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.False(cut.Find(".delete-confirm-confirm-btn").HasAttribute("disabled"));
        Assert.Equal(0, closed);
    }

    private static readonly MovieFolderDeletePreview OneFile = new("/media/ABC-123", [new MovieFolderFile("ABC-123.mp4", 10)], 10);

    private async Task<IRenderedComponent<MovieDeleteDialog>> RenderWithFilesTickedAsync()
    {
        movieService.GetFolderDeletePreviewAsync(7, Arg.Any<CancellationToken>()).Returns(OneFile);
        var cut = RenderDialog();
        await cut.Find(".movie-delete-files-toggle input").ChangeAsync(true);
        Assert.Contains("ABC-123.mp4", cut.Find(".movie-delete-files-list").TextContent);
        return cut;
    }

    [Fact]
    public async Task ADeleteWithFilesThatThrows_SaysTheFilesMayBeGone_ListsThemAgain_AndCanBeRetried()
    {
        var cut = await RenderWithFilesTickedAsync();
        // The folder was deleted, then saving failed.
        movieService.GetFolderDeletePreviewAsync(7, Arg.Any<CancellationToken>()).Returns(new MovieFolderDeletePreview(null, [], 0));
        movieService.DeleteAsync(7, true, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<OperationResult>(new InvalidOperationException("database is locked")), Task.FromResult(OperationResult.Ok()));

        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();

        Assert.Equal("The movie is still listed, but its files may already have been deleted: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.Empty(cut.FindAll(".movie-delete-files-list"));
        Assert.Equal("There are no files on disk.", cut.Find(".movie-delete-files-note").TextContent);

        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();
        Assert.EndsWith("/", Services.GetRequiredService<NavigationManager>().Uri);
        await movieService.Received(2).DeleteAsync(7, true, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AFailedDeleteWithFiles_WhenListingThemAgainThrowsToo_ShowsBothErrors()
    {
        var cut = await RenderWithFilesTickedAsync();
        movieService.GetFolderDeletePreviewAsync(7, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        movieService.DeleteAsync(7, true, Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("Could not delete the movie's folder: in use"));

        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();

        Assert.Equal("Could not delete the movie's folder: in use", cut.Find(".alert-danger").TextContent);
        Assert.Equal("Could not list the movie's files: database is locked", cut.Find(".movie-delete-files-error").TextContent);
        Assert.False(cut.Find(".delete-confirm-confirm-btn").HasAttribute("disabled"));
    }
}
