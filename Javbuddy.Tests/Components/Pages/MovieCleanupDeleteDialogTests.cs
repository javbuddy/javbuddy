using Bunit;
using Javbuddy.Components.Pages.MovieCleanupSections;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

public class MovieCleanupDeleteDialogTests : BunitContext
{
    private readonly IMovieService movieService = Substitute.For<IMovieService>();
    private int confirmed;
    private int cancelled;

    public MovieCleanupDeleteDialogTests()
    {
        JSInterop.AllowModalShell();
        Services.AddSingleton(movieService);
        SetPreview(new MovieFolderDeletePreview("/media/ABC-123",
            [new MovieFolderFile("ABC-123.mp4", 1024), new MovieFolderFile(".actors/a.jpg", 1024)], 2048));
    }

    private void SetPreview(MovieFolderDeletePreview preview) =>
        movieService.GetFolderDeletePreviewAsync(7, Arg.Any<CancellationToken>()).Returns(preview);

    private IRenderedComponent<MovieCleanupDeleteDialog> RenderDialog(bool busy = false) =>
        Render<MovieCleanupDeleteDialog>(p => p
            .Add(x => x.Movie, new Movie { Id = 7, Code = "ABC-123", MetaTitle = "A Title" })
            .Add(x => x.Busy, busy)
            .Add(x => x.OnConfirm, () => confirmed++)
            .Add(x => x.OnCancel, () => cancelled++));

    [Fact]
    public void ListsTheFolderAndEveryFileInIt_BeforeAnythingIsConfirmed()
    {
        var cut = RenderDialog();

        Assert.NotNull(cut.Find(".modal-shell-themed [role=dialog]"));
        Assert.Equal("Delete movie?", cut.Find(".modal-shell-title").TextContent);
        Assert.Contains("ABC-123", cut.Find(".cleanup-delete-message strong").TextContent);
        Assert.Equal("/media/ABC-123", cut.Find(".movie-delete-files-folder").TextContent);
        Assert.Equal(["ABC-123.mp4", ".actors/a.jpg"], cut.FindAll(".movie-delete-files-name").Select(n => n.TextContent));
        Assert.Contains("2 files", cut.Find(".movie-delete-files-total").TextContent);
        Assert.Empty(cut.FindAll("input[type=checkbox]"));
        Assert.Equal(0, confirmed);
    }

    [Fact]
    public void NoFolderOnDisk_SaysNoFilesAreDeleted()
    {
        SetPreview(new MovieFolderDeletePreview(null, [], 0));

        var cut = RenderDialog();

        Assert.Contains("so no files are deleted", cut.Find(".cleanup-delete-no-folder").TextContent);
        Assert.Empty(cut.FindAll(".movie-delete-files-warning"));
    }

    [Fact]
    public void AFolderThatIsRefused_ShowsWhy()
    {
        SetPreview(new MovieFolderDeletePreview(null, [], 0, "Refusing to delete it."));

        Assert.Equal("Refusing to delete it.", RenderDialog().Find(".movie-delete-files-error").TextContent);
    }

    [Fact]
    public void AFailedListing_ShowsTheReasonInsteadOfThrowing()
    {
        movieService.GetFolderDeletePreviewAsync(7, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<MovieFolderDeletePreview>(new InvalidOperationException("database is locked")));

        Assert.Contains("database is locked", RenderDialog().Find(".movie-delete-files-error").TextContent);
    }

    [Fact]
    public void AMovieWithDownloads_WarnsThatTheyAreDeletedToo()
    {
        movieService.CountDownloadsAsync(7, Arg.Any<CancellationToken>()).Returns(new MovieDownloadCount(1, 1));

        Assert.Contains("record of its download is deleted too", RenderDialog().Find(".movie-delete-downloads-warning").TextContent);
    }

    [Fact]
    public async Task DeleteConfirms_AndCancelAndEscapeCancel()
    {
        var cut = RenderDialog();

        await cut.InvokeAsync(() => cut.Find(".delete-confirm-confirm-btn").Click());
        Assert.Equal((1, 0), (confirmed, cancelled));

        await cut.InvokeAsync(() => cut.Find(".delete-confirm-cancel-btn").Click());
        await cut.PressEscapeInModalAsync();
        Assert.Equal((1, 2), (confirmed, cancelled));
    }

    [Fact]
    public async Task WhileBusy_TheButtonsAreDisabled_AndEscapeDoesNotClose()
    {
        var cut = RenderDialog(busy: true);

        Assert.True(cut.Find(".delete-confirm-confirm-btn").HasAttribute("disabled"));
        Assert.True(cut.Find(".delete-confirm-cancel-btn").HasAttribute("disabled"));
        await cut.PressEscapeInModalAsync();
        Assert.Equal((0, 0), (confirmed, cancelled));
    }
}
