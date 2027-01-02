using Bunit;
using Javbuddy.Components.Pages.MovieDetailSections;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

public class MetadataEditorModalTests : BunitContext
{
    public MetadataEditorModalTests()
    {
        JSInterop.AllowModalShell();
        Services.AddSingleton(TimeProvider.System);
    }

    private IMovieService SetUpMovieService()
    {
        var movieService = Substitute.For<IMovieService>();
        Services.AddSingleton(movieService);
        return movieService;
    }

    [Fact]
    public void ModalClosedByDefault()
    {
        SetUpMovieService();
        var movie = new Movie { Id = 1, Code = "ABC-123" };

        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, movie));

        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
    }

    [Fact]
    public async Task Show_PrefillsFieldsFromMovie()
    {
        SetUpMovieService();
        var movie = new Movie
        {
            Id = 1,
            Code = "ABC-123",
            MetaTitle = "Display Title",
            MetaStudio = "Studio Name",
            MetaRuntimeMinutes = 115,
        };

        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, movie));
        cut.Render(p => p.Add(x => x.Show, true));

        Assert.NotEmpty(cut.FindAll(".modal-shell-backdrop"));
        Assert.Equal("Display Title", cut.Find("#metadata-meta-title").GetAttribute("value"));
        Assert.Equal("Studio Name", cut.Find("#metadata-studio").GetAttribute("value"));
        Assert.Empty(cut.FindAll("#metadata-runtime"));
    }

    [Fact]
    public async Task Show_HasNoPersonalNotesField()
    {
        SetUpMovieService();
        var movie = new Movie { Id = 1, Code = "ABC-123", Notes = "Some notes" };

        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, movie));
        cut.Render(p => p.Add(x => x.Show, true));

        Assert.Empty(cut.FindAll("#metadata-notes"));
        Assert.DoesNotContain("Personal Notes", cut.Markup);
    }

    [Fact]
    public async Task Cancel_ClosesWithoutSaving()
    {
        var movieService = SetUpMovieService();
        var movie = new Movie { Id = 1, Code = "ABC-123" };

        var closeRequests = 0;
        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, movie).Add(x => x.OnClose, () => closeRequests++));
        cut.Render(p => p.Add(x => x.Show, true));

        var cancelBtn = cut.FindAll("button").First(b => b.TextContent.Trim() == "Cancel");
        await cut.InvokeAsync(() => cancelBtn.Click());

        Assert.Equal(1, closeRequests);
        cut.Render(p => p.Add(x => x.Show, false));
        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
        await movieService.DidNotReceive().UpdateMetadataAsync(Arg.Any<int>(), Arg.Any<MovieMetadataUpdate>(), Arg.Any<bool>(), Arg.Any<MovieMetadataUpdate?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ReopeningStartsFromTheMoviesValuesAgain_ButARenderWhileOpenKeepsTheEdits()
    {
        SetUpMovieService();
        var movie = new Movie { Id = 1, Code = "ABC-123", MetaTitle = "Original" };
        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, movie).Add(x => x.Show, true));
        cut.Find("#metadata-meta-title").Change("Edited");

        // The page reloads the movie after a save; that must not wipe what is on screen.
        cut.Render(p => p.Add(x => x.Movie, movie));
        Assert.Equal("Edited", cut.Find("#metadata-meta-title").GetAttribute("value"));

        cut.Render(p => p.Add(x => x.Show, false));
        cut.Render(p => p.Add(x => x.Show, true));
        Assert.Equal("Original", cut.Find("#metadata-meta-title").GetAttribute("value"));
    }

    [Fact]
    public async Task Submit_CallsUpdateMetadataAsync_ThenClosesAndRaisesOnSaved()
    {
        var movieService = SetUpMovieService();
        movieService.UpdateMetadataAsync(Arg.Any<int>(), Arg.Any<MovieMetadataUpdate>(), Arg.Any<bool>(), Arg.Any<MovieMetadataUpdate?>(), Arg.Any<CancellationToken>())
            .Returns(OperationResult.Ok());
        var movie = new Movie { Id = 42, Code = "ABC-123", MetaTitle = "Opened with" };
        var saved = false;
        var closeRequests = 0;

        var cut = Render<MetadataEditorModal>(p => p
            .Add(x => x.Movie, movie)
            .Add(x => x.OnSaved, () => saved = true)
            .Add(x => x.OnClose, () => closeRequests++));
        cut.Render(p => p.Add(x => x.Show, true));

        cut.Find("#metadata-meta-title").Change("Updated Title");
        // A rescan finishes and the page reloads the movie: the save still says what the form was filled with.
        cut.Render(p => p.Add(x => x.Movie, new Movie { Id = 42, Code = "ABC-123", MetaTitle = "Rescanned" }));
        await cut.InvokeAsync(() => cut.Find("form").Submit());

        await movieService.Received(1).UpdateMetadataAsync(
            42,
            Arg.Is<MovieMetadataUpdate>(u => u.MetaTitle == "Updated Title"),
            Arg.Any<bool>(), Arg.Is<MovieMetadataUpdate?>(u => u!.MetaTitle == "Opened with"), Arg.Any<CancellationToken>());
        Assert.True(saved);
        Assert.Equal(1, closeRequests);
        cut.Render(p => p.Add(x => x.Show, false));
        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
    }

    [Fact]
    public async Task Show_PrefillsTheContentType_AndSaveSendsTheChoice()
    {
        var movieService = SetUpMovieService();
        movieService.UpdateMetadataAsync(Arg.Any<int>(), Arg.Any<MovieMetadataUpdate>(), Arg.Any<bool>(), Arg.Any<MovieMetadataUpdate?>(), Arg.Any<CancellationToken>())
            .Returns(OperationResult.Ok());
        var movie = new Movie { Id = 5, Code = "ABC-123", ContentType = MovieContentType.Uncensored };

        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, movie));
        cut.Render(p => p.Add(x => x.Show, true));

        Assert.Equal("Uncensored", cut.Find("#metadata-content-type").GetAttribute("value"));
        Assert.Equal(["Censored", "Uncensored", "Decensored"], cut.FindAll("#metadata-content-type option").Select(o => o.TextContent));

        cut.Find("#metadata-content-type").Change(MovieContentType.Decensored.ToString());
        await cut.InvokeAsync(() => cut.Find("form").Submit());

        await movieService.Received(1).UpdateMetadataAsync(
            5,
            Arg.Is<MovieMetadataUpdate>(u => u.ContentType == MovieContentType.Decensored),
            Arg.Any<bool>(), Arg.Any<MovieMetadataUpdate?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Cleanup_ShowsAndUndoesTheBlacklistAndSnooze_OnlyOnSave()
    {
        using var factory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IMovieService>(TestServices.MovieService(factory));
        var until = DateTime.UtcNow.AddDays(30);
        var movie = await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Got, CleanupBlacklisted = true, CleanupSnoozedUntil = until });
        async Task<(bool, bool)> StoredAsync()
        {
            await using var db = await factory.CreateDbContextAsync();
            var stored = await db.Movies.SingleAsync();
            return (stored.CleanupBlacklisted, stored.CleanupSnoozedUntil is not null);
        }
        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, movie).Add(x => x.Show, true));

        Assert.True(cut.Find("#metadata-cleanup-blacklisted").HasAttribute("checked"));
        Assert.True(cut.Find("#metadata-cleanup-snoozed").HasAttribute("checked"));
        Assert.Equal($"Snoozed until {DateTimeText.LocalDate(until)}", cut.Find("label[for=metadata-cleanup-snoozed]").TextContent);

        cut.Find("#metadata-cleanup-blacklisted").Change(false);
        cut.Find("#metadata-cleanup-snoozed").Change(false);
        Assert.Equal((true, true), await StoredAsync());

        await cut.InvokeAsync(() => cut.Find("form").Submit());
        await cut.WaitForAssertionAsync(() => Assert.Contains(">Save<", cut.Markup));
        Assert.Equal((false, false), await StoredAsync());
    }

    [Fact]
    public void Cleanup_IsNotOfferedForAnUnmarkedWantedMovie_AndALapsedSnoozeIsOff()
    {
        SetUpMovieService();
        var lapsed = new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got, CleanupSnoozedUntil = DateTime.UtcNow.AddDays(-1) };

        var owned = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, lapsed).Add(x => x.Show, true));
        Assert.False(owned.Find("#metadata-cleanup-snoozed").HasAttribute("checked"));
        Assert.Equal("Snoozed for 90 days", owned.Find("label[for=metadata-cleanup-snoozed]").TextContent);

        var wanted = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, new Movie { Id = 2, Code = "ABC-124", Status = MovieStatus.Missing }).Add(x => x.Show, true));
        Assert.Empty(wanted.FindAll("#metadata-cleanup-blacklisted, #metadata-cleanup-snoozed"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cleanup_AMarkedMovieThatIsWantedAgain_CanBeUnmarked(bool blacklisted)
    {
        using var factory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IMovieService>(TestServices.MovieService(factory));
        var movie = await factory.AddAsync(new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Missing,
            CleanupBlacklisted = blacklisted,
            CleanupSnoozedUntil = blacklisted ? null : DateTime.UtcNow.AddDays(30),
        });
        var closeRequests = 0;
        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, movie).Add(x => x.Show, true).Add(x => x.OnClose, () => closeRequests++));

        cut.Find(blacklisted ? "#metadata-cleanup-blacklisted" : "#metadata-cleanup-snoozed").Change(false);
        await cut.InvokeAsync(() => cut.Find("form").Submit());

        await cut.WaitForAssertionAsync(() => Assert.Equal(1, closeRequests));
        await using var db = await factory.CreateDbContextAsync();
        var stored = await db.Movies.SingleAsync();
        Assert.Equal((false, null), (stored.CleanupBlacklisted, stored.CleanupSnoozedUntil));
    }

    [Fact]
    public async Task Cleanup_CancelDiscardsTheChoices()
    {
        var movieService = SetUpMovieService();
        var movie = new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got, CleanupBlacklisted = true };
        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, movie).Add(x => x.Show, true));
        cut.Find("#metadata-cleanup-blacklisted").Change(false);
        cut.Find("#metadata-cleanup-snoozed").Change(true);

        await cut.InvokeAsync(() => cut.FindAll("button").Single(b => b.TextContent == "Cancel").Click());
        cut.Render(p => p.Add(x => x.Show, false));
        cut.Render(p => p.Add(x => x.Show, true));

        Assert.True(cut.Find("#metadata-cleanup-blacklisted").HasAttribute("checked"));
        Assert.False(cut.Find("#metadata-cleanup-snoozed").HasAttribute("checked"));
        await movieService.DidNotReceiveWithAnyArgs().UpdateMetadataAsync(default, default!);
    }

    [Fact]
    public async Task AResumedCircuit_KeepsAnEditedSnoozeAndBlacklist()
    {
        static Movie Snoozed() => new() { Id = 5, Code = "ABC-123", Status = MovieStatus.Got, CleanupSnoozedUntil = DateTime.UtcNow.AddDays(30) };
        CircuitSnapshot snapshot;
        await using (var before = new BunitContext())
        {
            before.JSInterop.AllowModalShell();
            before.Services.AddSingleton(Substitute.For<IMovieService>());
            before.Services.AddSingleton(TimeProvider.System);
            var pause = new CircuitSnapshot().Start(before, resumed: false);
            var editor = before.Render<MetadataEditorModal>(p => p.Add(x => x.Movie, Snoozed()).Add(x => x.Show, true));
            editor.Find("#metadata-cleanup-blacklisted").Change(true);
            editor.Find("#metadata-cleanup-snoozed").Change(false);
            snapshot = await pause();
        }
        snapshot.Start(this);
        var movieService = SetUpMovieService();
        movieService.UpdateMetadataAsync(default, default!).ReturnsForAnyArgs(OperationResult.Ok());

        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, Snoozed()).Add(x => x.Show, true));
        await cut.InvokeAsync(() => cut.Find("form").Submit());

        var call = movieService.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IMovieService.UpdateMetadataAsync)).GetArguments();
        var (update, loaded) = ((MovieMetadataUpdate)call[1]!, (MovieMetadataUpdate)call[3]!);
        Assert.Equal((true, false), (update.CleanupBlacklisted, update.CleanupSnoozed));
        Assert.Equal((false, true), (loaded.CleanupBlacklisted, loaded.CleanupSnoozed));
    }

    [Fact]
    public async Task Submit_SavedButNfoNotCreated_ShowsWarningStaysOpenAndRefreshesThePage()
    {
        var movieService = SetUpMovieService();
        movieService.UpdateMetadataAsync(Arg.Any<int>(), Arg.Any<MovieMetadataUpdate>(), Arg.Any<bool>(), Arg.Any<MovieMetadataUpdate?>(), Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, "the folder isn't writable"));
        var saved = 0;
        var closeRequests = 0;

        var cut = Render<MetadataEditorModal>(p => p
            .Add(x => x.Movie, new Movie { Id = 42, Code = "ABC-123" })
            .Add(x => x.OnSaved, () => saved++)
            .Add(x => x.OnClose, () => closeRequests++));
        cut.Render(p => p.Add(x => x.Show, true));
        await cut.InvokeAsync(() => cut.Find("form").Submit());

        Assert.Contains("Your changes were saved, but the .nfo wasn't created: the folder isn't writable", cut.Find(".alert-warning").TextContent);
        Assert.NotEmpty(cut.FindAll(".modal-shell-backdrop"));
        Assert.Equal(1, saved);
        Assert.Equal(0, closeRequests);
    }

    [Fact]
    public async Task Submit_Failure_ShowsErrorAndStaysOpen()
    {
        var movieService = SetUpMovieService();
        movieService.UpdateMetadataAsync(Arg.Any<int>(), Arg.Any<MovieMetadataUpdate>(), Arg.Any<bool>(), Arg.Any<MovieMetadataUpdate?>(), Arg.Any<CancellationToken>())
            .Returns(OperationResult.Fail("Save failed."));
        var movie = new Movie { Id = 1, Code = "ABC-123" };

        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, movie));
        cut.Render(p => p.Add(x => x.Show, true));

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        Assert.NotEmpty(cut.FindAll(".modal-shell-backdrop"));
        Assert.Contains("Save failed.", cut.Markup);
    }

    private static Movie VrMovie()
    {
        var movie = new Movie { Id = 7, Code = "SIVR-059", VrType = "VR180 SBS" };
        movie.MovieFiles.Add(new MovieFile { Id = 70, FileName = "SIVR-059.mp4", VersionTag = "Original", IsPrimary = true, VrType = "VR180 SBS" });
        movie.MovieFiles.Add(new MovieFile { Id = 71, FileName = "SIVR-059-2D.mp4", VersionTag = "2D", VrType = null, VrTypePinned = true });
        return movie;
    }

    /// <summary>What <see cref="VrMovie"/>'s pickers show.</summary>
    private static readonly MovieVersionPick[] OpenedWith =
        [new(70, "Original", MovieContentType.Censored, false, null), new(71, "2D", MovieContentType.Censored, true, null)];

    [Fact]
    public async Task APickerWhoseVersionWasChangedElsewhere_IsRefused_AndNothingElseIsSaved()
    {
        using var factory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IMovieService>(TestServices.MovieService(factory));
        var movie = VrMovie();
        await factory.AddAsync(movie);
        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, movie));
        cut.Render(p => p.Add(x => x.Show, true));
        await using (var db = await factory.CreateDbContextAsync())
        {
            var elsewhere = await db.Movies.Include(m => m.MovieFiles).SingleAsync();
            elsewhere.MovieFiles.Single(f => f.Id == 71).ContentType = MovieContentType.Uncensored;
            await db.SaveChangesAsync();
        }

        cut.Find("#metadata-meta-title").Change("Mine");
        cut.Find("#metadata-content-type-71").Change(nameof(MovieContentType.Decensored));
        await cut.InvokeAsync(() => cut.Find("form").Submit());

        cut.WaitForAssertion(() => Assert.Contains("Content type of version \"2D\" is now “Uncensored”", cut.Find(".metadata-editor-conflict").TextContent));
        await using var read = await factory.CreateDbContextAsync();
        var stored = await read.Movies.Include(m => m.MovieFiles).SingleAsync();
        Assert.Null(stored.MetaTitle);
        Assert.Equal(MovieContentType.Uncensored, stored.MovieFiles.Single(f => f.Id == 71).ContentType);
    }

    // The dialog open with "Mine" as the display title, which is "Theirs" by now, as is the studio.
    private async Task<(IRenderedComponent<MetadataEditorModal> Cut, Func<Action<Movie>, Task> Elsewhere, Func<Task<Movie>> Read)> OpenOverANewerTitleAsync(TestDbContextFactory factory)
    {
        Services.AddSingleton<IMovieService>(TestServices.MovieService(factory));
        var movie = new Movie { Code = "ABC-123", MetaTitle = "Old", MetaStudio = "Old" };
        await factory.AddAsync(movie);
        async Task Elsewhere(Action<Movie> edit)
        {
            await using var db = await factory.CreateDbContextAsync();
            edit(await db.Movies.SingleAsync());
            await db.SaveChangesAsync();
        }
        async Task<Movie> Read()
        {
            await using var db = await factory.CreateDbContextAsync();
            return await db.Movies.AsNoTracking().SingleAsync();
        }
        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, movie));
        cut.Render(p => p.Add(x => x.Show, true));
        await Elsewhere(m => (m.MetaTitle, m.MetaStudio) = ("Theirs", "Theirs"));
        cut.Find("#metadata-meta-title").Change("Mine");
        await cut.InvokeAsync(() => cut.Find("form").Submit());
        cut.WaitForAssertion(() => Assert.Contains("Display Title is now “Theirs”", cut.Find(".metadata-editor-conflict").TextContent));
        return (cut, Elsewhere, Read);
    }

    [Fact]
    public async Task AFieldChangedElsewhere_KeepsTheEdits_AndReplacesItOnlyWhenAsked()
    {
        using var factory = TestDbContextFactory.ForComponents();
        var (cut, _, read) = await OpenOverANewerTitleAsync(factory);
        Assert.Equal("Mine", cut.Find("#metadata-meta-title").GetAttribute("value"));
        Assert.DoesNotContain("Studio is now", cut.Find(".metadata-editor-conflict").TextContent);

        // Saving again the normal way is no agreement to replace it.
        await cut.InvokeAsync(() => cut.Find("form").Submit());
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".metadata-editor-conflict")));
        Assert.Equal("Theirs", (await read()).MetaTitle);

        cut.Find(".metadata-editor-conflict button").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".metadata-editor-conflict")));
        var stored = await read();
        Assert.Equal(("Mine", "Theirs"), (stored.MetaTitle, stored.MetaStudio));
    }

    [Fact]
    public async Task ReplacingANewerValue_IsRefusedAgain_WhenItChangedOnceMore()
    {
        using var factory = TestDbContextFactory.ForComponents();
        var (cut, elsewhere, read) = await OpenOverANewerTitleAsync(factory);
        await elsewhere(m => m.MetaTitle = "Theirs again");

        cut.Find(".metadata-editor-conflict button").Click();

        cut.WaitForAssertion(() => Assert.Contains("Display Title is now “Theirs again”", cut.Find(".metadata-editor-conflict").TextContent));
        Assert.Equal("Theirs again", (await read()).MetaTitle);
    }

    [Fact]
    public async Task ReplacingANewerValue_IsNoAgreementToReplaceAnotherOne()
    {
        using var factory = TestDbContextFactory.ForComponents();
        var (cut, _, read) = await OpenOverANewerTitleAsync(factory);
        cut.Find("#metadata-studio").Change("Mine");

        cut.Find(".metadata-editor-conflict button").Click();

        cut.WaitForAssertion(() => Assert.Contains("Studio is now “Theirs”", cut.Find(".metadata-editor-conflict").TextContent));
        var stored = await read();
        Assert.Equal(("Theirs", "Theirs"), (stored.MetaTitle, stored.MetaStudio));
    }

    [Theory]
    [InlineData("Theirs")]
    [InlineData("Old")]
    public async Task EnteringTheNewerValue_OrSettingTheFieldBack_KeepsIt_AndSavesTheRest(string title)
    {
        using var factory = TestDbContextFactory.ForComponents();
        var (cut, _, read) = await OpenOverANewerTitleAsync(factory);
        cut.Find("#metadata-meta-title").Change(title);
        cut.Find("#metadata-director").Change("Mine");

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".metadata-editor-conflict")));
        var stored = await read();
        Assert.Equal(("Theirs", "Mine"), (stored.MetaTitle, stored.MetaDirector));
    }

    [Fact]
    public async Task TextsThatCantBeSaved_AreNamedAsTheFormLabelsThem_AndTheEditsStay()
    {
        var movieService = SetUpMovieService();
        movieService.UpdateMetadataAsync(default, default!, default, default).ReturnsForAnyArgs(new MovieTextsRefused(
            [new(MovieTexts.Title.Name, "can't contain a line break."), new(MovieTexts.Description.Name, "can be at most 20,000 characters.")]));
        var closeRequests = 0;
        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, new Movie { Id = 1, Code = "ABC-123" }).Add(x => x.OnClose, () => closeRequests++));
        cut.Render(p => p.Add(x => x.Show, true));
        cut.Find("#metadata-description").Change("Typed");

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        Assert.Equal("Display Title can't contain a line break. Overview can be at most 20,000 characters.", cut.Find(".alert-danger").TextContent);
        Assert.Equal("Typed", cut.Find("#metadata-description").GetAttribute("value"));
        Assert.Equal(0, closeRequests);
    }

    [Fact]
    public async Task ASaveThatKeptLosing_SaysToSaveAgain_NotToReload()
    {
        var movieService = SetUpMovieService();
        movieService.UpdateMetadataAsync(default, default!, default, default).ReturnsForAnyArgs(OperationResult.ChangedElsewhere());
        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, new Movie { Id = 1, Code = "ABC-123" }));
        cut.Render(p => p.Add(x => x.Show, true));

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        Assert.Contains("save again", cut.Find(".alert-danger").TextContent);
        Assert.DoesNotContain("Reload", cut.Find(".alert-danger").TextContent);
    }

    [Fact]
    public async Task VrFormat_OffersOnePickerPerVersion_ShowingAutoOrThePinnedChoice()
    {
        SetUpMovieService();
        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, VrMovie()));

        cut.Render(p => p.Add(x => x.Show, true));

        Assert.Equal("auto", cut.Find("#metadata-vr-70").GetAttribute("value"));
        Assert.Contains("Auto (VR180 SBS)", cut.Find("#metadata-vr-70").TextContent);
        Assert.Equal("none", cut.Find("#metadata-vr-71").GetAttribute("value"));
        Assert.Contains("Auto (detect again)", cut.Find("#metadata-vr-71").TextContent);
        Assert.Equal(["Original", "2D"], cut.FindAll("label[for^=metadata-vr-]").Select(l => l.TextContent));
    }

    [Fact]
    public async Task ContentType_OffersOnePickerPerVersion_AndSavesOnlyAChangedOne()
    {
        var service = SetUpMovieService();
        service.UpdateMetadataAsync(Arg.Any<int>(), Arg.Any<MovieMetadataUpdate>(), Arg.Any<bool>(), Arg.Any<MovieMetadataUpdate?>(), Arg.Any<CancellationToken>()).Returns(new OperationResult(true));
        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, VrMovie()));
        cut.Render(p => p.Add(x => x.Show, true));

        Assert.Empty(cut.FindAll("#metadata-content-type"));
        cut.Find("#metadata-content-type-71").Change(nameof(MovieContentType.Decensored));
        await cut.InvokeAsync(() => cut.Find("form").Submit());

        await service.Received(1).UpdateMetadataAsync(
            Arg.Any<int>(),
            Arg.Is<MovieMetadataUpdate>(u => u.ContentType == null && u.Versions!.Except(OpenedWith).SequenceEqual(new[] { new MovieVersionPick(71, "2D", MovieContentType.Decensored, true, null) })),
            Arg.Any<bool>(), Arg.Is<MovieMetadataUpdate?>(l => l!.Versions!.SequenceEqual(OpenedWith)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task VrFormat_ChangedVersionsAreSaved_InOneCallWithTheMetadata()
    {
        var movieService = SetUpMovieService();
        movieService.UpdateMetadataAsync(default, default!, default, default).ReturnsForAnyArgs(new OperationResult(true));
        var saved = 0;
        var cut = Render<MetadataEditorModal>(p => p
            .Add(x => x.Movie, VrMovie())
            .Add(x => x.OnSaved, () => saved++));
        cut.Render(p => p.Add(x => x.Show, true));

        cut.Find("#metadata-vr-70").Change("VR180 TB");
        cut.Find("#metadata-vr-71").Change("auto");
        await cut.InvokeAsync(() => cut.Find("form").Submit());

        await movieService.Received(1).UpdateMetadataAsync(
            7,
            Arg.Is<MovieMetadataUpdate>(u => u.Versions!.SequenceEqual(new[]
            {
                new MovieVersionPick(70, "Original", MovieContentType.Censored, true, "VR180 TB"),
                new MovieVersionPick(71, "2D", MovieContentType.Censored, false, null),
            })),
            Arg.Any<bool>(), Arg.Is<MovieMetadataUpdate?>(l => l!.Versions!.SequenceEqual(OpenedWith)), Arg.Any<CancellationToken>());
        Assert.Equal(1, saved);
    }

    [Fact]
    public async Task VrFormat_UnchangedChoices_AreSentAsTheyWereLoaded()
    {
        var movieService = SetUpMovieService();
        movieService.UpdateMetadataAsync(default, default!, default, default).ReturnsForAnyArgs(new OperationResult(true));
        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, VrMovie()));
        cut.Render(p => p.Add(x => x.Show, true));

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        await movieService.Received(1).UpdateMetadataAsync(
            7, Arg.Is<MovieMetadataUpdate>(u => u.Versions!.SequenceEqual(OpenedWith)),
            Arg.Any<bool>(), Arg.Is<MovieMetadataUpdate?>(l => l!.Versions!.SequenceEqual(OpenedWith)), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task VrFormat_AFailedChange_KeepsTheEditorOpenWithTheError()
    {
        var movieService = SetUpMovieService();
        movieService.UpdateMetadataAsync(default, default!, default, default).ReturnsForAnyArgs(new OperationResult(false, "That version no longer exists."));
        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, VrMovie()));
        cut.Render(p => p.Add(x => x.Show, true));

        cut.Find("#metadata-vr-70").Change("VR");
        await cut.InvokeAsync(() => cut.Find("form").Submit());

        Assert.Contains("That version no longer exists.", cut.Find(".alert-danger").TextContent);
    }

    [Fact]
    public async Task VrFormat_IsHidden_ForAMovieWithoutAVideoFile()
    {
        SetUpMovieService();
        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, new Movie { Id = 1, Code = "ABC-123" }));

        cut.Render(p => p.Add(x => x.Show, true));

        Assert.DoesNotContain("VR format", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public async Task VrFormat_WithOneVersion_HasNoVersionLabel()
    {
        SetUpMovieService();
        var movie = new Movie { Id = 1, Code = "SIVR-059" };
        movie.MovieFiles.Add(new MovieFile { Id = 10, FileName = "SIVR-059.mp4", VersionTag = "Original", IsPrimary = true });
        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, movie));

        cut.Render(p => p.Add(x => x.Show, true));

        Assert.Single(cut.FindAll("select[id^=metadata-vr-]"));
        Assert.Empty(cut.FindAll(".metadata-editor-vr-version"));
    }

    [Fact]
    public async Task WhileSaving_BackdropAndCloseButtonDoNotClose()
    {
        var movieService = SetUpMovieService();
        var pending = new TaskCompletionSource<OperationResult>();
        movieService.UpdateMetadataAsync(Arg.Any<int>(), Arg.Any<MovieMetadataUpdate>(), Arg.Any<bool>(), Arg.Any<MovieMetadataUpdate?>(), Arg.Any<CancellationToken>())
            .Returns(pending.Task);

        IRenderedComponent<MetadataEditorModal>? cut = null;
        // The page closes the dialog when it is asked to.
        cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, new Movie { Id = 1, Code = "ABC-123" })
            .Add(x => x.OnClose, () => cut!.Render(q => q.Add(x => x.Show, false))));
        cut.Render(p => p.Add(x => x.Show, true));
        await cut.InvokeAsync(() => cut.Find("form").Submit());

        cut.Find(".modal-shell-backdrop").Click();
        Assert.True(cut.Find(".modal-shell-close-btn").HasAttribute("disabled"));
        Assert.NotEmpty(cut.FindAll(".modal-shell-backdrop"));

        pending.SetResult(OperationResult.Ok());
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".modal-shell-backdrop")));
    }

    [Fact]
    public async Task Submit_WhenTheSaveThrows_ReleasesTheSavingFlag_SoTheDialogCanClose()
    {
        var movieService = SetUpMovieService();
        movieService.UpdateMetadataAsync(Arg.Any<int>(), Arg.Any<MovieMetadataUpdate>(), Arg.Any<bool>(), Arg.Any<MovieMetadataUpdate?>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<OperationResult>(new InvalidOperationException("db locked")));
        IRenderedComponent<MetadataEditorModal>? cut = null;
        // The page closes the dialog when it is asked to.
        cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, new Movie { Id = 42, Code = "ABC-123" })
            .Add(x => x.OnClose, () => cut!.Render(q => q.Add(x => x.Show, false))));
        cut.Render(p => p.Add(x => x.Show, true));

        await Record.ExceptionAsync(() => cut.InvokeAsync(() => cut.Find("form").Submit()));

        var save = cut.FindAll("button").First(b => b.TextContent.Trim() == "Save");
        Assert.False(save.HasAttribute("disabled"));
        var cancel = cut.FindAll("button").First(b => b.TextContent.Trim() == "Cancel");
        await cut.InvokeAsync(() => cancel.Click());
        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
    }

    [Fact]
    public async Task AResumedCircuit_KeepsOnlyTheEdits_AndSavesThemAgainstWhatTheyWereEditedFrom()
    {
        static MovieFile File(int id, MovieContentType type) => new() { Id = id, FileName = $"{id}.mp4", IsPrimary = id == 1, ContentType = type };
        CircuitSnapshot snapshot;
        await using (var before = new BunitContext())
        {
            before.JSInterop.AllowModalShell();
            before.Services.AddSingleton(Substitute.For<IMovieService>());
            before.Services.AddSingleton(TimeProvider.System);
            var pause = new CircuitSnapshot().Start(before, resumed: false);
            var opened = new Movie { Id = 5, Code = "ABC-123", MetaTitle = "Opened", MetaStudio = "Opened", MovieFiles = { File(1, MovieContentType.Censored), File(2, MovieContentType.Censored), File(3, MovieContentType.Censored) } };
            var editor = before.Render<MetadataEditorModal>(p => p.Add(x => x.Movie, opened).Add(x => x.Show, true));
            editor.Find("#metadata-meta-title").Change("Mine");
            editor.Find("#metadata-content-type-2").Change(nameof(MovieContentType.Decensored));
            editor.Find("#metadata-content-type-3").Change(nameof(MovieContentType.Decensored));
            snapshot = await pause();
        }
        snapshot.Start(this);
        var movieService = SetUpMovieService();
        movieService.UpdateMetadataAsync(default, default!).ReturnsForAnyArgs(OperationResult.Ok());

        // Meanwhile the title, the studio and the first version changed, and the third version went.
        var now = new Movie { Id = 5, Code = "ABC-123", MetaTitle = "Newer", MetaStudio = "Newer", MovieFiles = { File(1, MovieContentType.Uncensored), File(2, MovieContentType.Censored) } };
        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, now).Add(x => x.Show, true));

        Assert.Equal("Mine", cut.Find("#metadata-meta-title").GetAttribute("value"));
        Assert.Equal("Newer", cut.Find("#metadata-studio").GetAttribute("value"));
        await cut.InvokeAsync(() => cut.Find("form").Submit());
        var call = movieService.ReceivedCalls().Single(c => c.GetMethodInfo().Name == nameof(IMovieService.UpdateMetadataAsync)).GetArguments();
        var (update, loaded) = ((MovieMetadataUpdate)call[1]!, (MovieMetadataUpdate)call[3]!);
        Assert.Equal(("Mine", "Newer"), (update.MetaTitle, update.MetaStudio));
        Assert.Equal(("Opened", "Newer"), (loaded.MetaTitle, loaded.MetaStudio));
        Assert.Equal([(1, MovieContentType.Uncensored), (2, MovieContentType.Decensored)], update.Versions!.Select(v => (v.FileId, v.ContentType)));
        Assert.Equal([(1, MovieContentType.Uncensored), (2, MovieContentType.Censored)], loaded.Versions!.Select(v => (v.FileId, v.ContentType)));
    }

    [Fact]
    public void AResumedCircuit_OnAnotherMovie_DoesNotGetTheEdits()
    {
        SetUpMovieService();
        CircuitSnapshot.Of(
            ("movie-metadata", new { metaTitle = "Mine" }),
            ("movie-metadata-from", new { movieId = 4, values = new { metaTitle = "Opened" } })).Start(this);

        var cut = Render<MetadataEditorModal>(p => p.Add(x => x.Movie, new Movie { Id = 5, Code = "ABC-123", MetaTitle = "Other" }).Add(x => x.Show, true));

        Assert.Equal("Other", cut.Find("#metadata-meta-title").GetAttribute("value"));
    }
}
