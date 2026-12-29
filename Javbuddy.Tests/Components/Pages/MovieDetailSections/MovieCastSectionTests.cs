using Bunit;
using Javbuddy.Components.Pages.MovieDetailSections;
using Javbuddy.Models;
using Javbuddy.Services.Images;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tags;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages.MovieDetailSections;

public class MovieCastSectionTests : InteractiveBunitContext
{
    private readonly IActorTagService actorTags = Substitute.For<IActorTagService>();
    private readonly Javbuddy.Services.Movies.IMovieCoverCropService coverCrop = Substitute.For<Javbuddy.Services.Movies.IMovieCoverCropService>();
    private readonly Javbuddy.Services.Actors.IActorService actorService = Substitute.For<Javbuddy.Services.Actors.IActorService>();
    private readonly Javbuddy.Services.Actors.IActorDiscoveryService discovery = Substitute.For<Javbuddy.Services.Actors.IActorDiscoveryService>();

    public MovieCastSectionTests()
    {
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(ImageUploadSettings.Default);
        JSInterop.Mode = JSRuntimeMode.Loose;
        actorTags.GetActorTagsAsync(Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns([]);
        Services.AddSingleton(actorTags);
        Services.AddSingleton(Substitute.For<IMovieService>());
        Services.AddSingleton(actorService);
        Services.AddSingleton(discovery);
        Services.AddSingleton(Substitute.For<ITagService>());
        coverCrop.GetCropSourcesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new Javbuddy.Services.Movies.MovieCropSources("ABC-123", null, [new Javbuddy.Services.Movies.MovieCropSource("backdrop", "Backdrop", "/full", "/thumb")]));
        coverCrop.GetSourceBytesAsync("ABC-123", "backdrop", Arg.Any<CancellationToken>()).Returns(new byte[] { 0xFF, 0xD8, 0xFF, 0x00 });
        Services.AddSingleton(coverCrop);
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Images.IActorImageCacheService>());
    }

    private IRenderedComponent<MovieCastSection> RenderCast() =>
        Render<MovieCastSection>(p => p
            .Add(x => x.Movie, new Movie { Id = 5 })
            .Add(x => x.Cast, [new MovieCastEntry("Mei", 1, false), new MovieCastEntry("Rio", 2, false)]));

    private static void EditCast(IRenderedComponent<MovieCastSection> cut) => cut.Find(".movie-detail-edit-cast-btn").Click();

    private static IReadOnlyList<string?> Expanded(IRenderedComponent<MovieCastSection> cut) =>
        [.. cut.FindAll(".actor-pill-add").Select(b => b.GetAttribute("aria-expanded"))];

    [Fact]
    public void OpeningAnotherActorsTagSearch_ClosesTheFirst()
    {
        var cut = RenderCast();
        EditCast(cut);

        cut.FindAll(".actor-pill-add")[0].Click();
        Assert.Equal(["true", "false"], Expanded(cut));

        cut.FindAll(".actor-pill-add")[1].Click();
        Assert.Equal(["false", "true"], Expanded(cut));
        Assert.Single(cut.FindAll("input.tag-search-input"));
    }

    [Fact]
    public void ClickingTheOpenActorsTagPillAgain_ClosesIt()
    {
        var cut = RenderCast();
        EditCast(cut);

        cut.FindAll(".actor-pill-add")[0].Click();
        cut.FindAll(".actor-pill-add")[0].Click();

        Assert.Equal(["false", "false"], Expanded(cut));
        Assert.Empty(cut.FindAll("input.tag-search-input"));
    }

    [Fact]
    public void CloseAdding_ClosesTheOpenSearch()
    {
        var cut = RenderCast();
        EditCast(cut);
        cut.FindAll(".actor-pill-add")[0].Click();

        cut.InvokeAsync(() => cut.Instance.CloseAdding());

        Assert.Equal(["false", "false"], Expanded(cut));
    }

    [Fact]
    public void TurningEditCastOff_ClosesTheOpenSearch_SoItIsClosedWhenEditingResumes()
    {
        var cut = RenderCast();
        EditCast(cut);
        cut.FindAll(".actor-pill-add")[0].Click();

        EditCast(cut);
        EditCast(cut);

        Assert.Equal(["false", "false"], Expanded(cut));
    }

    private IRenderedComponent<MovieCastSection> RenderWithPlaceholder() =>
        Render<MovieCastSection>(p => p
            .Add(x => x.Movie, new Movie { Id = 5 })
            .Add(x => x.Cast, [new MovieCastEntry("Mei", 1, false), new MovieCastEntry("Unidentified 1 (ABC-123)", 9, false, IsPlaceholder: true)]));

    [Fact]
    public void AnUnidentifiedPerformer_IsLabelled_AndTakesActorTagsLikeAnyCastMember()
    {
        var cut = RenderWithPlaceholder();
        EditCast(cut);

        Assert.Single(cut.FindAll(".movie-detail-cast-unidentified"));
        Assert.Equal(2, cut.FindAll(".actor-pill-add").Count);
    }

    [Fact]
    public void RemovingAnUnidentifiedPerformer_AsksFirst_ThenDeletesThem_NotJustUnlinksThem()
    {
        var cut = RenderWithPlaceholder();
        EditCast(cut);

        cut.Find("button[aria-label='Remove Unidentified 1 (ABC-123)']").Click();
        actorService.DidNotReceiveWithAnyArgs().DeleteAsync(default, default);
        cut.Find(".delete-confirm-confirm-btn").Click();

        actorService.Received(1).DeleteAsync(9, Arg.Any<CancellationToken>());
        Services.GetRequiredService<IMovieService>().DidNotReceiveWithAnyArgs().RemoveActorFromMovieAsync(default, default(int));
    }

    [Fact]
    public void TheUnidentifiedPerformerButton_AddsOneWithTheTypedLabel()
    {
        actorService.CreatePlaceholderAsync(5, Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(Javbuddy.Services.Actors.ActorOperationResult.Ok(new Actor { Id = 9, FirstName = "Blonde (ABC-123)" }));
        var cut = RenderCast();
        EditCast(cut);

        cut.Find("input.movie-detail-cast-unidentified-label").Change("Blonde");
        cut.Find("form.movie-detail-cast-unidentified-add").Submit();

        actorService.Received(1).CreatePlaceholderAsync(5, "Blonde", Arg.Any<CancellationToken>());
    }

    [Fact]
    public void AnUnidentifiedPerformer_HasAPhotoFromMovieImageButton_OthersDoNot()
    {
        var cut = RenderWithPlaceholder();
        Assert.Empty(cut.FindAll(".movie-detail-cast-photo-btn"));

        EditCast(cut);

        Assert.Single(cut.FindAll(".movie-detail-cast-photo-btn"));
    }

    [Fact]
    public void CancellingTheDeleteConfirmation_KeepsTheUnidentifiedPerformer()
    {
        var cut = RenderWithPlaceholder();
        EditCast(cut);

        cut.Find("button[aria-label='Remove Unidentified 1 (ABC-123)']").Click();
        cut.Find(".delete-confirm-cancel-btn").Click();

        actorService.DidNotReceiveWithAnyArgs().DeleteAsync(default, default);
        Assert.Empty(cut.FindAll(".modal-shell-panel"));
    }

    [Fact]
    public void ThePhotoButton_OpensThePickerOfTheMoviesOwnImages()
    {
        var cut = RenderWithPlaceholder();
        EditCast(cut);

        cut.Find(".movie-detail-cast-photo-btn").Click();

        Assert.Contains("Photo from a movie image", cut.Find(".modal-shell-panel").TextContent);
    }

    [Fact]
    public void TheUnidentifiedPerformerButton_IsOnlyOfferedWhileEditingTheCast()
    {
        var cut = RenderCast();

        Assert.Empty(cut.FindAll("form.movie-detail-cast-unidentified-add"));
    }

    [Fact]
    public void ASecondSubmit_WhileTheFirstIsStillAdding_DoesNothing()
    {
        var pending = new TaskCompletionSource<Javbuddy.Services.Actors.ActorOperationResult>();
        actorService.CreatePlaceholderAsync(5, Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(pending.Task);
        var cut = RenderCast();
        EditCast(cut);

        cut.Find("form.movie-detail-cast-unidentified-add").Submit();
        cut.Find("form.movie-detail-cast-unidentified-add").Submit();
        pending.SetResult(Javbuddy.Services.Actors.ActorOperationResult.Ok(new Actor { Id = 9, FirstName = "Unidentified 1" }));

        actorService.Received(1).CreatePlaceholderAsync(5, Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void AFailedAdd_ShowsItsError_AndKeepsTheTypedLabel()
    {
        actorService.CreatePlaceholderAsync(5, "Blonde", Arg.Any<CancellationToken>())
            .Returns(Javbuddy.Services.Actors.ActorOperationResult.Fail("That name is already in use. Try a different label."));
        var cut = RenderCast();
        EditCast(cut);
        cut.Find("input.movie-detail-cast-unidentified-label").Change("Blonde");

        cut.Find("form.movie-detail-cast-unidentified-add").Submit();

        Assert.Contains("already in use", cut.Find(".movie-detail-cast-error").TextContent);
        Assert.Equal("Blonde", cut.Find("input.movie-detail-cast-unidentified-label").GetAttribute("value"));
    }

    [Fact]
    public async Task ClosingTheCropDialog_GoesBackToTheImages_AndClosingThePickerEndsIt()
    {
        var cut = RenderWithPlaceholder();
        EditCast(cut);
        await cut.Find(".movie-detail-cast-photo-btn").ClickAsync(new());
        await cut.Find(".movie-image-picker-item").ClickAsync(new());

        Assert.Contains("Change Portrait", cut.Find(".modal-shell-panel").TextContent);

        await cut.Find(".modal-shell-close-btn").ClickAsync(new());
        Assert.Contains("Photo from a movie image", cut.Find(".modal-shell-panel").TextContent);

        await cut.Find(".modal-shell-close-btn").ClickAsync(new());
        Assert.Empty(cut.FindAll(".modal-shell-panel"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APhotoSaveThatEndsLate_ReloadsTheCast_AndLeavesTheNextPerformersDialogOpen(bool closedWhileSaving)
    {
        // Either the save itself takes long and its dialog is closed meanwhile, or the reload after it does.
        var save = new TaskCompletionSource<(string?, string?)>();
        var reload = new TaskCompletionSource();
        var reloads = 0;
        Services.GetRequiredService<IActorImageCacheService>().SaveCustomImageAsync(default, default!, default, default).ReturnsForAnyArgs(_ => save.Task);
        var cut = Render<MovieCastSection>(p => p
            .Add(x => x.Movie, new Movie { Id = 5 })
            .Add(x => x.Cast, [new MovieCastEntry("Unidentified 1", 8, false, IsPlaceholder: true), new MovieCastEntry("Unidentified 2", 9, false, IsPlaceholder: true)])
            .Add(x => x.OnChanged, () => { reloads++; return reload.Task; }));
        EditCast(cut);
        await OpenCropDialogAsync(0);

        var saving = cut.FindAll("button").Single(b => b.TextContent.Contains("Upload Full")).ClickAsync(new());
        if (closedWhileSaving)
        {
            await cut.InvokeAsync(() => cut.FindComponent<Javbuddy.Components.Shared.ActorImageUploadModal>().Instance.OnClose.InvokeAsync());
            await cut.Find(".modal-shell-close-btn").ClickAsync(new());
        }
        else
        {
            await cut.InvokeAsync(() => save.SetResult(("thumb.webp", "full.webp")));
        }
        await OpenCropDialogAsync(1);
        await cut.InvokeAsync(() => save.TrySetResult(("thumb.webp", "full.webp")));
        await cut.InvokeAsync(reload.SetResult);
        await saving;

        Assert.Equal(1, reloads);
        Assert.Contains("Change Portrait — Unidentified 2", cut.Find(".modal-shell-panel").TextContent);

        async Task OpenCropDialogAsync(int performer)
        {
            await cut.FindAll(".movie-detail-cast-photo-btn")[performer].ClickAsync(new());
            await cut.Find(".movie-image-picker-item").ClickAsync(new());
        }
    }

    private IRenderedComponent<MovieCastSection> RenderWithUntracked(Action? onChanged = null) =>
        Render<MovieCastSection>(p => p
            .Add(x => x.Movie, new Movie { Id = 5 })
            .Add(x => x.Cast, [new MovieCastEntry("Mei", 1, false), new MovieCastEntry("Araki Noa", null, false)])
            .Add(x => x.OnChanged, () => onChanged?.Invoke()));

    [Fact]
    public void OnlyUntrackedCastMembers_HaveATrackButton_AndOnlyInEditCast()
    {
        var cut = RenderWithUntracked();

        Assert.Empty(cut.FindAll(".movie-detail-cast-track-btn"));

        EditCast(cut);
        var button = Assert.Single(cut.FindAll(".movie-detail-cast-track-btn"));
        Assert.Equal("Track Araki Noa as an actor", button.GetAttribute("aria-label"));
    }

    [Fact]
    public async Task TrackingAnUntrackedCastMember_ImportsThem_AndReloadsTheMovie()
    {
        discovery.ImportCastMemberAsync(5, "Araki Noa", Arg.Any<CancellationToken>())
            .Returns(Javbuddy.Services.Actors.ActorOperationResult.Ok(new Actor { Id = 9, FirstName = "Noa", LastName = "Araki" }));
        var reloads = 0;
        var cut = RenderWithUntracked(() => reloads++);
        EditCast(cut);

        await cut.Find(".movie-detail-cast-track-btn").ClickAsync(new());

        await discovery.Received(1).ImportCastMemberAsync(5, "Araki Noa", Arg.Any<CancellationToken>());
        Assert.Equal(1, reloads);
        Assert.Empty(cut.FindAll(".movie-detail-cast-error"));
    }

    [Fact]
    public async Task TrackingFails_ShowsWhy()
    {
        discovery.ImportCastMemberAsync(5, "Araki Noa", Arg.Any<CancellationToken>())
            .Returns(Javbuddy.Services.Actors.ActorOperationResult.Fail("\"Araki Noa\" already matches the tracked actor Noa."));
        var cut = RenderWithUntracked();
        EditCast(cut);

        await cut.Find(".movie-detail-cast-track-btn").ClickAsync(new());

        Assert.Contains("already matches", cut.Find(".movie-detail-cast-error").TextContent);
    }

    [Fact]
    public void ActorTags_ShowUnderTheirActor_TheClipsOwnOnesBehindThem()
    {
        var cut = Render<MovieCastSection>(p => p
            .Add(x => x.Movie, new Movie { Id = 5 })
            .Add(x => x.Cast, [new MovieCastEntry("Mei", 1, false), new MovieCastEntry("Rio", 2, false)])
            .Add(x => x.ActorTags, new MovieActorTags(
                [new ActorTagRow(ActorTagLevel.Movie, 5, 1, 7), new ActorTagRow(ActorTagLevel.Scene, 30, 1, 8)],
                [new ActorTagListItem(7, "Tall", 1), new ActorTagListItem(8, "Blonde", 0)])));

        var pills = Assert.Single(cut.FindAll(".actor-pills"));
        Assert.Equal("Actor tags of Mei", pills.GetAttribute("aria-label"));
        Assert.Equal(["Tall", "+1"], pills.QuerySelectorAll(".actor-pills-row .actor-pill").Select(p => p.TextContent));
        Assert.Equal("Blonde", pills.QuerySelector(".actor-pill-clip")!.TextContent);
    }

    private static string CastError(IRenderedComponent<MovieCastSection> cut) => cut.Find(".movie-detail-cast-error").TextContent;

    [Fact]
    public async Task ServiceThatThrows_ShowsTheError_WhenAddingRemovingOrTracking()
    {
        var movies = Services.GetRequiredService<IMovieService>();
        movies.AddActorToMovieAsync(5, 3, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        movies.RemoveActorFromMovieAsync(5, 1, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        movies.RemoveActorFromMovieAsync(5, "Araki Noa", Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        discovery.ImportCastMemberAsync(5, "Araki Noa", Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        actorService.SearchActorsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([new Javbuddy.Services.Actors.ActorSearchItem(3, "Rio", false)]);
        var reloads = 0;
        var cut = RenderWithUntracked(() => reloads++);
        EditCast(cut);

        await cut.Find("[aria-label='Remove Mei']").ClickAsync();
        Assert.Equal("Could not remove the actor: database is locked", CastError(cut));

        await cut.Find(".movie-detail-cast-track-btn").ClickAsync();
        Assert.Equal("Could not add the actor: database is locked", CastError(cut));
        Assert.False(cut.Find(".movie-detail-cast-track-btn").HasAttribute("disabled"));

        await cut.Find("[aria-label='Remove Araki Noa']").ClickAsync();
        Assert.Equal("Could not remove the actor: database is locked", CastError(cut));

        await cut.Find(".cast-search-input").InputAsync("rio");
        await cut.Find(".cast-search-candidate").ClickAsync();
        Assert.Equal("Could not add the actor: database is locked", CastError(cut));
        Assert.Equal(0, reloads);
    }

    [Fact]
    public async Task ServiceThatThrows_ShowsTheError_ForAnUnidentifiedPerformer()
    {
        actorService.CreatePlaceholderAsync(5, Arg.Any<string?>(), Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        actorService.DeleteAsync(9, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        var cut = RenderWithPlaceholder();
        EditCast(cut);

        cut.Find("input.movie-detail-cast-unidentified-label").Change("Blonde");
        await cut.Find("form.movie-detail-cast-unidentified-add").SubmitAsync();
        Assert.Equal("Could not add the performer: database is locked", CastError(cut));
        Assert.Equal("Blonde", cut.Find("input.movie-detail-cast-unidentified-label").GetAttribute("value"));
        Assert.False(cut.Find(".movie-detail-cast-unidentified-btn").HasAttribute("disabled"));

        await cut.Find("button[aria-label='Remove Unidentified 1 (ABC-123)']").ClickAsync();
        await cut.Find(".delete-confirm-confirm-btn").ClickAsync();
        Assert.Equal("Could not delete the performer: database is locked", CastError(cut));
        Assert.Empty(cut.FindAll(".delete-confirm-confirm-btn"));
    }

    [Fact]
    public async Task PageThatFailsToReload_ShowsThatError_NotThatTheChangeFailed()
    {
        Services.GetRequiredService<IMovieService>().RemoveActorFromMovieAsync(5, 1, Arg.Any<CancellationToken>()).Returns(Javbuddy.Services.Common.OperationResult.Ok());
        var cut = RenderWithUntracked(() => throw new InvalidOperationException("database is locked"));
        EditCast(cut);

        await cut.Find("[aria-label='Remove Mei']").ClickAsync();

        Assert.Equal("Could not reload the movie: database is locked", CastError(cut));
    }

    [Theory]
    [InlineData("MovieCastSection.razor.js")]
    [InlineData("bindDismiss")]
    public async Task LeavingWhileTheTagSearchStarts_ReleasesWhatArrivesLate(string held)
    {
        var js = new HeldJsRuntime(held);
        Services.AddSingleton<IJSRuntime>(js);
        var cut = RenderCast();
        EditCast(cut);
        cut.FindAll(".actor-pill-add")[0].Click();

        await cut.InvokeAsync(() => cut.Instance.DisposeAsync().AsTask());
        await cut.InvokeAsync(js.Answer);

        Assert.False(Renderer.UnhandledException.IsCompleted);
        Assert.Empty(js.Unreleased);
        Assert.Equal(held == "bindDismiss", js.Calls.Contains("unbind"));
    }

    [Fact]
    public async Task ARenderWhileTheTagSearchBindsItsListeners_DoesNotBindThemAgain()
    {
        var js = new HeldJsRuntime("bindDismiss");
        Services.AddSingleton<IJSRuntime>(js);
        var cut = RenderCast();
        EditCast(cut);
        cut.FindAll(".actor-pill-add")[0].Click();
        cut.FindAll(".actor-pill-add")[1].Click();
        await cut.InvokeAsync(js.Answer);

        Assert.Single(js.Calls, c => c == "bindDismiss");
    }
}
