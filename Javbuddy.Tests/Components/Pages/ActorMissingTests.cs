using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>Smoke coverage for ActorMissing.razor post-Phase 3 (StatusFilterButtonGroup/
/// DropdownMenuButton extraction). Doesn't exercise the full r18.dev-filmography-loaded branch
/// (would need seeding R18DevDumpStore's sidecar data) — sticks to the branches reachable with a
/// plain DB seed, which already covers the extracted components' wiring.</summary>
public class ActorMissingTests : InteractiveBunitContext
{
    public ActorMissingTests()
    {
        JSInterop.AllowEscapeKeys();
        JSInterop.SetupModule("./Components/Shared/VirtualizedGrid.razor.js").Mode = JSRuntimeMode.Loose;
    }

    private TestDbContextFactory SetUpServices(IR18DevDumpStore? dumpStore = null)
    {
        var factory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        Services.AddSingleton<IActorService>(TestServices.ActorService(factory));
        Services.AddSingleton<IR18DevSettingsService>(new R18DevSettingsService(factory, TestConfig.Empty, TimeProvider.System));
        Services.AddSingleton(dumpStore ?? Substitute.For<IR18DevDumpStore>());
        Services.AddSingleton(Substitute.For<IProwlarrClient>());
        Services.AddSingleton<IReleaseSearchService, ReleaseSearchService>();
        Services.AddSingleton(Substitute.For<ITorrentGrabService>());
        Services.AddSingleton(Substitute.For<IMovieAddService>());
        Services.AddSingleton(TestServices.R18DevLibrarySnapshotCache(factory, TimeProvider.System));
        Services.AddSingleton<IActorFilmographyService, ActorFilmographyService>();
        return factory;
    }

    [Fact]
    public void UnknownActor_ShowsNotFoundMessage()
    {
        using var factory = SetUpServices();

        var cut = Render<ActorMissing>(p => p.Add(x => x.RouteName, "Nobody"));

        Assert.Contains("Actor not found", cut.Markup);
    }

    [Fact]
    public void UntilTheActorLoads_ShowsThePagesFrame_NotTheDisabledMessage()
    {
        using var factory = SetUpServices();
        var pending = new TaskCompletionSource<Actor?>();
        var actorService = Substitute.For<IActorService>();
        actorService.GetByRouteNameAsync("Yui Hatano", Arg.Any<CancellationToken>()).Returns(pending.Task);
        Services.AddSingleton(actorService);

        var cut = Render<ActorMissing>(p => p.Add(x => x.RouteName, "Yui Hatano"));

        Assert.Equal("/actors/Yui%20Hatano", cut.Find(".page-toolbar a").GetAttribute("href"));
        Assert.NotNull(cut.Find("h1.missing-title"));
        Assert.NotEmpty(cut.FindAll(".missing-loading-state .skeleton-card"));
        Assert.DoesNotContain("r18.dev metadata source is disabled", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);

        pending.SetResult(new Actor { Id = 1, FirstName = "Hatano", LastName = "Yui" });

        cut.WaitForAssertion(() => Assert.Contains("r18.dev metadata source is disabled", cut.Markup));
        Assert.Empty(cut.FindAll(".missing-loading-state"));
    }

    [Fact]
    public void KnownActor_R18DevDisabled_ShowsDisabledMessage()
    {
        using var factory = SetUpServices();
        factory.Add(new Actor { FirstName = "Hatano", LastName = "Yui" });

        var cut = Render<ActorMissing>(p => p.Add(x => x.RouteName, "Yui Hatano"));

        Assert.Contains("Yui Hatano", cut.Markup);
        Assert.Contains("r18.dev metadata source is disabled", cut.Markup);
    }

    [Fact]
    public void KnownActor_R18DevEnabledButNotImported_ShowsImportPrompt()
    {
        var dumpStore = Substitute.For<IR18DevDumpStore>();
        dumpStore.GetFilmographyForActorAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<R18DevActorNames>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new R18DevFilmographyResult(false, []));
        using var factory = SetUpServices(dumpStore);
        factory.AddRange(new Actor { FirstName = "Hatano", LastName = "Yui" }, new R18DevSettings { Enabled = true });

        var cut = Render<ActorMissing>(p => p.Add(x => x.RouteName, "Yui Hatano"));

        Assert.Contains("hasn't been imported yet", cut.Find("p.text-muted").TextContent);
    }

    [Fact]
    public void Filmography_ShowsProwlarrSearchOnlyForUntrackedCards()
    {
        var dumpStore = Substitute.For<IR18DevDumpStore>();
        dumpStore.GetFilmographyForActorAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<R18DevActorNames>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new R18DevFilmographyResult(true,
            [
                new R18DevFilmographyEntry("ABC-123", "Tracked", null, null, null),
                new R18DevFilmographyEntry("DEF-456", "Untracked", null, null, null),
            ]));
        using var factory = SetUpServices(dumpStore);
        factory.AddRange(
            new Actor { FirstName = "Hatano", LastName = "Yui" },
            new Movie { Code = "ABC-123", Status = MovieStatus.Missing },
            new R18DevSettings { Enabled = true });

        var cut = Render<ActorMissing>(p => p.Add(x => x.RouteName, "Yui Hatano"));

        var searchButton = Assert.Single(cut.FindAll("button.missing-poster-search"));
        Assert.Equal("Search Prowlarr for DEF-456", searchButton.GetAttribute("aria-label"));
    }

    [Fact]
    public void Prerendering_ShowsTheSkeletonImmediately()
    {
        var dumpStore = Substitute.For<IR18DevDumpStore>();
        using var factory = SetUpServices(dumpStore);
        factory.AddRange(new Actor { FirstName = "Hatano", LastName = "Yui" }, new R18DevSettings { Enabled = true });

        Interactive = false;
        var cut = Render<ActorMissing>(p => p.Add(x => x.RouteName, "Yui Hatano"));

        Assert.Contains("Yui Hatano", cut.Markup);
        Assert.Contains("missing-loading-state", cut.Markup);
        Assert.NotNull(cut.Find(".skeleton-wrapper"));
        Assert.Equal(24, cut.FindAll(".skeleton-card").Count);
        dumpStore.DidNotReceive().GetFilmographyForActorAsync(
            Arg.Any<IReadOnlyCollection<string>>(),
            Arg.Any<R18DevActorNames>(),
            Arg.Any<string?>(),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void LoadingFilmography_ShowsSkeletonShimmerLoadingAnimation()
    {
        var tcs = new TaskCompletionSource<R18DevFilmographyResult>();
        var dumpStore = Substitute.For<IR18DevDumpStore>();
        dumpStore.GetFilmographyForActorAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<R18DevActorNames>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(tcs.Task);

        using var factory = SetUpServices(dumpStore);
        factory.AddRange(new Actor { FirstName = "Hatano", LastName = "Yui" }, new R18DevSettings { Enabled = true });

        var cut = Render<ActorMissing>(p => p.Add(x => x.RouteName, "Yui Hatano"));

        Assert.Contains("missing-loading-state", cut.Markup);
        Assert.NotNull(cut.Find(".skeleton-wrapper"));
        Assert.Equal(24, cut.FindAll(".skeleton-card").Count);

        tcs.SetResult(new R18DevFilmographyResult(false, []));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".missing-loading-state")));
    }

    [Fact]
    public void ShowingDuplicateReleases_RendersEveryCard_WithoutKeyCollisions()
    {
        // Two dump rows for the same release share a canonical key; with "Hide duplicates" off both
        // are shown, and the cards' @key must stay unique among siblings or Blazor throws.
        var dumpStore = Substitute.For<IR18DevDumpStore>();
        dumpStore.GetFilmographyForActorAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<R18DevActorNames>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new R18DevFilmographyResult(true,
            [
                new R18DevFilmographyEntry("ABC-123", "First Edition", null, new DateOnly(2024, 1, 1), null),
                new R18DevFilmographyEntry("ABC-123", "Second Edition", null, new DateOnly(2024, 1, 2), null),
                new R18DevFilmographyEntry("XYZ-001", "Other", null, new DateOnly(2024, 2, 1), null),
            ]));
        using var factory = SetUpServices(dumpStore);
        factory.AddRange(new Actor { FirstName = "Hatano", LastName = "Yui" }, new R18DevSettings { Enabled = true });

        var cut = Render<ActorMissing>(p => p.Add(x => x.RouteName, "Yui Hatano"));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".missing-poster-card").Count));

        cut.FindAll("button").Single(b => b.TextContent.Contains("Filter")).Click();
        cut.FindAll("button.sort-dropdown-item").Single(b => b.TextContent.Contains("Hide duplicates")).Click();

        Assert.Equal(3, cut.FindAll(".missing-poster-card").Count);
    }

    [Fact]
    public void TheHandedOverHeader_RoundTripsThroughJson_WithTheActorsAliasesAndCupSizes()
    {
        var header = new ActorMissing.ActorMissingHeader("Mikami Yua", HandoverJson.LinkedActor(), true);

        var back = HandoverJson.RoundTrip(header);

        HandoverJson.AssertActorSurvived(back.Actor);
        Assert.Equal(header with { Actor = back.Actor }, back);
    }

    [Fact]
    public async Task SavingTheR18DevName_WhileTheFilmographyLoads_KeepsLoading_InsteadOfAskingForTheDump()
    {
        using var factory = SetUpServices();
        await factory.AddRangeAsync(new Actor { Id = 1, FirstName = "Hana", LastName = "Example" }, new R18DevSettings { Enabled = true });
        var second = new TaskCompletionSource<ActorFilmographyResult>();
        var filmography = Substitute.For<IActorFilmographyService>();
        filmography.GetFilmographyAsync(1, Arg.Any<string>(), Arg.Is<string?>(n => n == null), Arg.Any<CancellationToken>())
            .Returns(async ci =>
            {
                await Task.Delay(Timeout.Infinite, ci.Arg<CancellationToken>());
                return new ActorFilmographyResult(false, 0, []);
            });
        filmography.GetFilmographyAsync(1, Arg.Any<string>(), Arg.Is<string?>(n => n == "Hana E"), Arg.Any<CancellationToken>()).Returns(second.Task);
        Services.AddSingleton(filmography);
        var cut = Render<ActorMissing>(p => p.Add(x => x.RouteName, "Example Hana"));
        cut.WaitForElement("#r18dev-name-input").Input("Hana E");

        cut.Find(".r18dev-name-override button").Click();
        cut.WaitForAssertion(() => _ = filmography.Received(1).GetFilmographyAsync(1, Arg.Any<string>(), Arg.Is<string?>(n => n == "Hana E"), Arg.Any<CancellationToken>()));
        // Lets the first load's cancellation run to its end.
        await Task.Delay(100);
        cut.Render();

        Assert.NotEmpty(cut.FindAll(".missing-loading-state"));
        Assert.DoesNotContain("hasn't been imported yet", cut.Markup);

        await cut.InvokeAsync(() => second.SetResult(new ActorFilmographyResult(false, 0, [])));
        cut.WaitForAssertion(() => Assert.Contains("hasn't been imported yet", cut.Markup));
    }

    private static readonly InvalidOperationException Locked = new("database is locked");

    private IActorFilmographyService SetUpFilmography(TestDbContextFactory factory)
    {
        factory.AddRange(new Actor { FirstName = "Hatano", LastName = "Yui" }, new R18DevSettings { Enabled = true });
        var filmography = Substitute.For<IActorFilmographyService>();
        filmography.GetFilmographyAsync(default, default!, default).ReturnsForAnyArgs(new ActorFilmographyResult(true, 1, []));
        Services.AddSingleton(filmography);
        return filmography;
    }

    [Fact]
    public void AFilmographyThatCantBeLoaded_SaysWhy_NotThatTheDumpIsMissing()
    {
        using var factory = SetUpServices();
        SetUpFilmography(factory).GetFilmographyAsync(default, default!, default).ThrowsAsyncForAnyArgs(Locked);

        var cut = Render<ActorMissing>(p => p.Add(x => x.RouteName, "Yui Hatano"));

        cut.WaitForAssertion(() => Assert.Equal("Could not load the missing movies: database is locked", cut.Find(".alert-danger").TextContent));
        Assert.DoesNotContain("hasn't been imported yet", cut.Markup);
        Assert.Empty(cut.FindAll(".missing-loading-state"));
    }

    [Fact]
    public void ANameThatCantBeSaved_SaysWhy_AndReleasesTheButton()
    {
        using var factory = SetUpServices();
        var filmography = SetUpFilmography(factory);
        var actors = Substitute.For<IActorService>();
        actors.GetByRouteNameAsync(default!, default).ReturnsForAnyArgs(new Actor { Id = 1, FirstName = "Hatano", LastName = "Yui" });
        actors.PreviewR18DevNameAsync(default, default, default).ReturnsForAnyArgs(new R18DevNamePreview(null, 0));
        actors.SetR18DevNameAsync(default, default, default).ThrowsAsyncForAnyArgs(Locked);
        Services.AddSingleton(actors);
        var cut = Render<ActorMissing>(p => p.Add(x => x.RouteName, "Yui Hatano"));

        cut.WaitForElement(".r18dev-name-override button").Click();

        cut.WaitForAssertion(() => Assert.Equal("Could not save the name: database is locked", cut.Find(".alert-danger").TextContent));
        Assert.False(cut.Find(".r18dev-name-override button").HasAttribute("disabled"));
        filmography.ReceivedWithAnyArgs(1).GetFilmographyAsync(default, default!, default);
    }

    // The save starts the load over; the failure of the load it replaced must not show over the new one's result.
    [Fact]
    public async Task AnOvertakenLoadThatFailsLate_ShowsNothing()
    {
        using var factory = SetUpServices();
        var filmography = SetUpFilmography(factory);
        var first = new TaskCompletionSource<ActorFilmographyResult>();
        filmography.GetFilmographyAsync(default, default!, default).ReturnsForAnyArgs(first.Task, Task.FromResult(new ActorFilmographyResult(true, 1, [])));
        var cut = Render<ActorMissing>(p => p.Add(x => x.RouteName, "Yui Hatano"));
        cut.WaitForElement(".r18dev-name-override button").Click();
        cut.WaitForAssertion(() => Assert.Contains("No filmography found", cut.Markup));

        await cut.InvokeAsync(() => first.SetException(Locked));

        Assert.False(Renderer.UnhandledException.IsCompleted);
        Assert.Empty(cut.FindAll(".alert-danger"));
        Assert.Contains("No filmography found", cut.Markup);
    }

    private static IR18DevDumpStore GuessingStore(params string[] guessedFrom)
    {
        var store = Substitute.For<IR18DevDumpStore>();
        store.GetFilmographyForActorAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<R18DevActorNames>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new R18DevFilmographyResult(true, [new R18DevFilmographyEntry("DEF-456", "Title", null, null, null)]) { GuessedFrom = guessedFrom });
        return store;
    }

    [Fact]
    public void AGuessedFilmography_SaysSo_AndWhoseReleasesItShows()
    {
        using var factory = SetUpServices(GuessingStore("One", "Two", "Three", "Four", "Five", "Six", "Seven"));
        factory.AddRange(new Actor { FirstName = "Hana", LastName = "Example" }, new R18DevSettings { Enabled = true });

        var cut = Render<ActorMissing>(p => p.Add(x => x.RouteName, "Example Hana"));

        Assert.Contains("the releases of One, Two, Three, Four, Five and 2 more.", cut.WaitForElement(".missing-guess").TextContent);
    }

    [Fact]
    public void ACertainFilmography_ShowsNoGuessHint()
    {
        using var factory = SetUpServices(GuessingStore());
        factory.AddRange(new Actor { FirstName = "Hana", LastName = "Example" }, new R18DevSettings { Enabled = true });

        var cut = Render<ActorMissing>(p => p.Add(x => x.RouteName, "Example Hana"));

        cut.WaitForElement(".missing-summary");
        Assert.Empty(cut.FindAll(".missing-guess"));
    }

    [Fact]
    public void SavingAnR18DevNameAnotherActorHas_ShowsWhy()
    {
        using var factory = SetUpServices(GuessingStore());
        factory.AddRange(new Actor { FirstName = "Hana", LastName = "Example" }, new Actor { FirstName = "Mei", LastName = "Other" }, new R18DevSettings { Enabled = true });
        var cut = Render<ActorMissing>(p => p.Add(x => x.RouteName, "Example Hana"));
        cut.WaitForElement(".missing-summary");

        cut.Find("#r18dev-name-input").Input("Mei Other");
        cut.Find(".r18dev-name-override button").Click();

        Assert.Contains("already a name of actor \"Other Mei\"", cut.WaitForElement(".alert-danger").TextContent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SavingAnR18DevNameThatMoviesCredit_AsksFirst(bool confirm)
    {
        JSInterop.AllowModalShell();
        using var factory = SetUpServices(GuessingStore());
        factory.AddRange(
            new Actor { FirstName = "Hana", LastName = "Example" },
            new Movie { Code = "ABC-001", MetaActresses = "Costar Wrong" },
            new R18DevSettings { Enabled = true });
        var cut = Render<ActorMissing>(p => p.Add(x => x.RouteName, "Example Hana"));
        cut.WaitForElement(".missing-summary");

        cut.Find("#r18dev-name-input").Input("Costar Wrong");
        cut.Find(".r18dev-name-override button").Click();

        var dialog = cut.WaitForElement(".modal-shell-backdrop");
        Assert.Contains("1 movie credits Costar Wrong", dialog.TextContent);
        Assert.Null(StoredName());

        cut.FindAll(".modal-shell-backdrop button").Single(b => b.TextContent == (confirm ? "Save name" : "Cancel")).Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".modal-shell-backdrop")));
        Assert.Equal(confirm ? "Costar Wrong" : null, StoredName());

        string? StoredName()
        {
            using var db = factory.CreateDbContext();
            return db.Actors.Single().R18DevName;
        }
    }
}
