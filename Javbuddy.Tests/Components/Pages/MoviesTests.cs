using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Components.Pages.MoviesSections;
using Javbuddy.Components.Shared;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>Smoke coverage for Movies.razor post-Phase 3 (PosterGrid/PosterCard/
/// StatusFilterButtonGroup/DropdownMenuButton extraction) — renders correctly and the status
/// filter buttons still drive the underlying EF query.</summary>
public class MoviesTests : InteractiveBunitContext
{
    private TestDbContextFactory SetUpServices()
    {
        var factory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        RegisterCommonServices();
        return factory;
    }

    /// <summary>Same setup as <see cref="SetUpServices"/>, but with the registered
    /// <see cref="IDbContextFactory{TContext}"/> wrapped in a call-counting decorator — for tests
    /// that need to assert *how many times* the grid reloaded (e.g. the text filter's debounce),
    /// not just what it ends up showing. Still backed by the same single <see
    /// cref="TestDbContextFactory"/>, so this isn't a second DB test double, just instrumentation
    /// around the one the project already uses.</summary>
    private (TestDbContextFactory Db, CountingDbContextFactory Counting) SetUpServicesWithCallCounting()
    {
        // Own connection per context: the initial load can still be running when the debounced reload
        // starts, and a shared SQLite connection isn't safe for concurrent queries.
        var factory = TestDbContextFactory.ForComponentsWithConnectionPerContext();
        var counting = new CountingDbContextFactory(factory);
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(counting);
        RegisterCommonServices();
        return (factory, counting);
    }

    private void RegisterCommonServices()
    {
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(StandIns.WatchHistory());
        // Replaced by SetUpReleaseBrowsing for the tests that open "All releases (r18.dev)".
        Services.AddSingleton(Substitute.For<IR18DevReleaseBrowseService>());
        Services.AddSingleton(TestServices.MovieChangeNotifier());
        // The Play all / Shuffle player loads the playing movie's scenes, highlights and apexes for its scrub bar.
        Services.AddSingleton(Substitute.For<IMovieSceneService>());
        Services.AddSingleton(Substitute.For<IMovieHighlightService>());
        Services.AddSingleton(Substitute.For<IMovieApexService>());
        Services.AddSingleton<IMovieService>(sp => TestServices.MovieService(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
            sp.GetRequiredService<MovieChangeNotifier>()));
        Services.AddSingleton<IMovieGridQueryService>(sp => TestServices.MovieGridQueryService(
            sp.GetRequiredService<IDbContextFactory<AppDbContext>>()));
        Services.AddSingleton(TestServices.TorrentChangeNotifier());
        Services.AddSingleton(TestServices.MovieFilterNavigationState());
        Services.AddSingleton(Substitute.For<ILogger<Movies>>());
        Services.AddSingleton(sp => new NfoDriftPushLauncher(
            TestServices.BackgroundJobRunner(sp.GetRequiredService<IServiceScopeFactory>(), Substitute.For<ILogger<BackgroundJobRunner>>()),
            new TaskActivityTracker(TestServices.ScheduledTaskChangeNotifier(), TimeProvider.System),
            sp.GetRequiredService<MovieChangeNotifier>(),
            TimeProvider.System));
        // Movies.razor resolves PersistentComponentState optionally (via IServiceProvider) so it
        // degrades gracefully — normal DB load, no persist/restore — when it's not registered,
        // exactly like here: bUnit's DI container doesn't wire up ASP.NET Core's real hosting
        // registrations, and PersistentComponentState has no accessible public constructor to
        // stand one up manually.
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private sealed class CountingDbContextFactory(IDbContextFactory<AppDbContext> inner) : IDbContextFactory<AppDbContext>
    {
        public int CreateCount { get; private set; }

        public AppDbContext CreateDbContext()
        {
            CreateCount++;
            return inner.CreateDbContext();
        }

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            CreateCount++;
            return inner.CreateDbContextAsync(cancellationToken);
        }
    }

    private NavigationManager Nav => Services.GetRequiredService<NavigationManager>();

    /// <summary>The page once its first load is done: the options cache loads on the thread pool, so rendering returns before.</summary>
    private IRenderedComponent<Movies> RenderLoaded()
    {
        var cut = Render<Movies>();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".skeleton, .skeleton-card")));
        // Let the load's last continuation finish: while it holds the dispatcher, a click would only be queued.
        cut.InvokeAsync(() => { }).GetAwaiter().GetResult();
        return cut;
    }

    [Fact]
    public void BeforeTheFirstLoad_ShowsTheToolbarAndGridFrame_NotTheCountsOrTheEmptyState()
    {
        using var factory = SetUpServices();
        var query = Substitute.For<IMovieGridQueryService>();
        query.GetLibraryOptionsAsync(Arg.Any<CancellationToken>()).Returns(new TaskCompletionSource<MovieLibraryOptions>().Task);
        Services.AddSingleton(query);

        var cut = Render<Movies>();

        Assert.NotEmpty(cut.FindAll("[aria-busy] .skeleton"));
        Assert.NotEmpty(cut.FindAll(".skeleton-card"));
        Assert.DoesNotContain("All (0)", cut.Markup);
        Assert.DoesNotContain("No movies here yet.", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);
    }

    private static MoviesPersistedState StaleState(bool fromCircuit) => new(
        [new MoviesPersistedState.PersistedMovie(1, "OLD-001", MovieStatus.Missing, null, null, null, null, null, null, null)], WindowStart: 60, FilteredCount: 61,
        TotalCount: 61, MissingCount: 61, GotCount: 0, DownloadingCount: 0, FilesCount: 0, TotalFileSizeBytes: 0, LibraryNames: [], DownloadingCodes: [], AvailableCodecs: [], AvailableVrFormats: [],
        ActorAttributeOptions.None, MovieCountOptions.None, new MoviesViewState(SortField: "code", SortDescending: false), RandomSortSeed: 1, MovieRangeOptions.None, WatchedOptions.None,
        FromCircuit: fromCircuit);

    [Fact]
    public void ResumedCircuit_LoadsTheMoviesAndCountsAgain_WhereThePageWas()
    {
        using var factory = SetUpServices();
        factory.AddRange([.. Enumerable.Range(1, 70).Select(i => new Movie { Code = $"NEW-{i:000}", Status = MovieStatus.Missing })]);
        AddBunitPersistentComponentState().Persist(MoviesPersistedState.Key, StaleState(fromCircuit: true).ToBytes());

        var cut = Render<Movies>();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("All (70)", cut.Markup);
            Assert.Equal(10, cut.FindAll(".poster-card").Count);
            Assert.Contains("NEW-061", cut.Markup);
            Assert.DoesNotContain("OLD-001", cut.Markup);
        });
    }

    // The grid may ask for rows before the resumed page has refreshed them: the snapshot's must not be merged into those.
    [Fact]
    public async Task ResumedCircuit_ARangeAskedForMeanwhile_ReusesNoneOfTheSnapshotsMovies()
    {
        using var factory = SetUpServices();
        var query = Substitute.For<IMovieGridQueryService>();
        query.GetLibraryOptionsAsync(Arg.Any<CancellationToken>()).Returns(new TaskCompletionSource<MovieLibraryOptions>().Task);
        query.GetRangeAsync(default!, default!, default, default).ReturnsForAnyArgs(call => Enumerable.Range(call.ArgAt<int>(2) + 1, call.ArgAt<int>(3))
            .Select(i => new Movie { Id = i + 1000, Code = $"NEW-{i:000}" }).ToList());
        Services.AddSingleton(query);
        AddBunitPersistentComponentState().Persist(MoviesPersistedState.Key, StaleState(fromCircuit: true).ToBytes());
        var cut = Render<Movies>();
        Assert.Contains("OLD-001", cut.Markup);

        await cut.InvokeAsync(() => cut.Instance.SetVisibleRange(0, 61, 1));

        Assert.Contains("NEW-061", cut.Markup);
        Assert.DoesNotContain("OLD-001", cut.Markup);
    }

    [Theory]
    [InlineData("AAA", "BBB-001")]
    [InlineData("AAA-0", "AAA-001")]
    public void ResumedCircuit_KeepsTheTypedSearch_UnlessTheAddressAsksForAnother(string addressText, string shown)
    {
        using var factory = SetUpServices();
        factory.AddRange(new Movie { Code = "AAA-001", Status = MovieStatus.Missing }, new Movie { Code = "BBB-001", Status = MovieStatus.Missing });
        // Opened with ?q=AAA, then BBB typed.
        var state = StaleState(fromCircuit: true) with { Filters = new MoviesViewState(TextFilter: "BBB"), WindowStart = 0, AddressText = "AAA" };
        AddBunitPersistentComponentState().Persist(MoviesPersistedState.Key, state.ToBytes());
        Nav.NavigateTo($"/?q={addressText}");

        var cut = Render<Movies>();

        cut.WaitForAssertion(() => Assert.Contains(shown, Assert.Single(cut.FindAll(".poster-card")).TextContent));
    }

    [Fact]
    public async Task PrerenderedState_IsShownWithoutLoadingItAgain()
    {
        using var factory = SetUpServices();
        AddBunitPersistentComponentState().Persist(MoviesPersistedState.Key, StaleState(fromCircuit: false).ToBytes());

        var cut = Render<Movies>();

        cut.WaitForAssertion(() => Assert.Contains("OLD-001", cut.Markup));
        Assert.Contains("All (61)", cut.Markup);
        // The filter lists still load on the thread pool: join that load, as the database can't be closed under it.
        await Services.GetRequiredService<IMovieGridQueryService>().GetLibraryOptionsAsync();
    }

    [Fact]
    public void UnreadableState_LoadsThePageInstead()
    {
        using var factory = SetUpServices();
        factory.AddRange(new Movie { Code = "NEW-001", Status = MovieStatus.Missing });
        AddBunitPersistentComponentState().Persist(MoviesPersistedState.Key, "{\"Visible\":[]}"u8.ToArray());

        var cut = RenderLoaded();

        Assert.Contains("NEW-001", cut.Markup);
    }

    [Fact]
    public void EmptyLibrary_ShowsNoMoviesMessageAndZeroCounts()
    {
        using var factory = SetUpServices();

        var cut = RenderLoaded();

        Assert.Contains("No movies here yet", cut.Markup);
        Assert.Contains("All (0)", cut.Markup);
    }

    [Fact]
    public void MoviesPresent_RendersOnePosterCardPerMovie()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", Status = MovieStatus.Missing },
            new Movie { Code = "AAA-002", Status = MovieStatus.Got });

        var cut = RenderLoaded();

        Assert.Equal(2, cut.FindAll(".poster-card").Count);
        Assert.Contains("All (2)", cut.Markup);
        Assert.Contains("Wanted (1)", cut.Markup);
        Assert.Contains("Got (1)", cut.Markup);
    }

    private static bool IsDisabled(Bunit.IRenderedComponent<Movies> cut, string label) =>
        cut.FindAll("button").Single(b => b.TextContent.Trim() == label).HasAttribute("disabled");

    [Fact]
    public void PlayButtons_AreDisabledForAnEmptyLibrary_AndForTheMissingFilter()
    {
        using var factory = SetUpServices();
        var cut = RenderLoaded();
        Assert.True(IsDisabled(cut, "Play all"));
        Assert.True(IsDisabled(cut, "Shuffle"));

        factory.AddRange(
            new Movie { Code = "AAA-001", Status = MovieStatus.Missing },
            new Movie { Code = "AAA-002", Status = MovieStatus.Got });
        cut = RenderLoaded();
        Assert.False(IsDisabled(cut, "Play all"));
        Assert.False(IsDisabled(cut, "Shuffle"));

        cut.FindAll("button").Single(b => b.TextContent.Contains("Wanted (")).Click();
        cut.WaitForAssertion(() => Assert.True(IsDisabled(cut, "Play all")));
        Assert.True(IsDisabled(cut, "Shuffle"));
    }

    [Fact]
    public async Task PlayAll_PlaysOnlyGotMoviesWithAFile_WithNextAndPreviousKeys()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext())
        {
            var a = new Movie { Code = "AAA-001", Status = MovieStatus.Got };
            var b = new Movie { Code = "AAA-002", Status = MovieStatus.Got };
            var noFile = new Movie { Code = "AAA-003", Status = MovieStatus.Got };
            var missing = new Movie { Code = "AAA-004", Status = MovieStatus.Missing };
            db.Movies.AddRange(a, b, noFile, missing);
            db.SaveChanges();
            db.MovieFiles.AddRange(
                new MovieFile { MovieId = a.Id, FileName = "AAA-001.mp4" },
                new MovieFile { MovieId = b.Id, FileName = "AAA-002.mp4" });
            db.SaveChanges();
        }
        Services.AddSingleton(StreamServiceStubs.AllPlayable());
        Services.AddSingleton(Substitute.For<IMovieSubtitleService>());
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Playback.IPlaybackHistoryService>());
        Services.AddSingleton(Substitute.For<ITrickplayService>());
        Services.AddSingleton(new TrickplayGenerationTracker());
        var cut = RenderLoaded();

        var keys = JSInterop.SetupModule("./Components/Shared/VideoPlayerShell.razor.js");
        keys.Mode = JSRuntimeMode.Loose;

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Play all").Click();
        var first = cut.Find(".video-player-modal-code").TextContent;

        // N / P are picked out in the browser (VideoPlayerShell.razor.js), which calls back into the shell,
        // the latest reference being the one bound to the open player.
        async Task PressAsync(string key)
        {
            var shell = ((Microsoft.JSInterop.DotNetObjectReference<Javbuddy.Components.Shared.VideoPlayerShell>)keys.Invocations.Last(i => i.Identifier == "init").Arguments[1]!).Value;
            await cut.InvokeAsync(() => key == "n" ? shell.NextFromKeyAsync() : shell.PreviousFromKeyAsync());
        }

        await PressAsync("p");
        Assert.Equal(first, cut.Find(".video-player-modal-code").TextContent);

        await PressAsync("n");
        var second = cut.Find(".video-player-modal-code").TextContent;
        Assert.NotEqual(first, second);

        await PressAsync("p");
        Assert.Equal(first, cut.Find(".video-player-modal-code").TextContent);

        await PressAsync("n");
        await PressAsync("n");
        Assert.Empty(cut.FindAll(".video-player-modal-backdrop"));
    }

    /// <summary>Seeds <paramref name="count"/> movies whose "added" sort order (CreatedAt
    /// descending, the page's default) is exactly M000, M001, M002, … so a rendered window can be
    /// asserted against the indices it was asked for.</summary>
    private static void SeedOrderedMovies(TestDbContextFactory factory, int count)
    {
        var newest = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using var db = factory.CreateDbContext();
        for (var i = 0; i < count; i++)
        {
            db.Movies.Add(new Movie { Code = $"M{i:D3}", Status = MovieStatus.Missing, CreatedAt = newest.AddSeconds(-i) });
        }
        db.SaveChanges();
    }

    private static List<string> RenderedCodes(IRenderedComponent<Movies> cut) =>
        cut.FindAll(".poster-title").Select(e => e.TextContent).ToList();

    [Fact]
    public void InitialRender_ShowsOnlyTheFirstWindowNotTheWholeLibrary()
    {
        using var factory = SetUpServices();
        SeedOrderedMovies(factory, 200);

        var cut = RenderLoaded();

        var codes = RenderedCodes(cut);
        Assert.Equal(60, codes.Count);
        Assert.Equal("M000", codes[0]);
        Assert.Equal("M059", codes[^1]);
    }

    [Fact]
    public async Task SetVisibleRange_JumpingClearPastTheLoadedWindow_RendersTheRequestedRange()
    {
        using var factory = SetUpServices();
        SeedOrderedMovies(factory, 200);
        var cut = RenderLoaded();

        // The scrollbar-drag case: a range that shares nothing with what's loaded.
        await cut.InvokeAsync(() => cut.Instance.SetVisibleRange(120, 36, 6));

        var codes = RenderedCodes(cut);
        Assert.Equal(36, codes.Count);
        Assert.Equal("M120", codes[0]);
        Assert.Equal("M155", codes[^1]);
    }

    [Fact]
    public async Task SetVisibleRange_OverlappingTheLoadedWindow_SlidesToTheRequestedRange()
    {
        using var factory = SetUpServices();
        SeedOrderedMovies(factory, 200);
        var cut = RenderLoaded();

        // The ordinary scroll case: the new window shares its first half with the old one. (That
        // the shared half is *reused* rather than re-fetched — which is what keeps the grid from
        // flashing — isn't assertable here: bUnit re-parses its DOM from scratch on every render,
        // so element identity never survives a re-render regardless of what Blazor's diff did.)
        await cut.InvokeAsync(() => cut.Instance.SetVisibleRange(30, 60, 6));

        var codes = RenderedCodes(cut);
        Assert.Equal(60, codes.Count);
        Assert.Equal("M030", codes[0]);
        Assert.Equal("M089", codes[^1]);
    }

    [Fact]
    public async Task SetVisibleRange_PastTheEndOfTheList_ClampsInsteadOfRenderingBlanks()
    {
        using var factory = SetUpServices();
        SeedOrderedMovies(factory, 100);
        var cut = RenderLoaded();

        await cut.InvokeAsync(() => cut.Instance.SetVisibleRange(90, 60, 6));

        var codes = RenderedCodes(cut);
        Assert.Equal("M090", codes[0]);
        Assert.Equal("M099", codes[^1]);
    }

    [Fact]
    public void ClickingStatusSort_OrdersMissingBeforeGot()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", Status = MovieStatus.Got },
            new Movie { Code = "AAA-002", Status = MovieStatus.Missing });

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Sort:")).Click();
        cut.FindAll("button").Single(b => b.TextContent.Contains("Status")).Click();

        Assert.Equal(new[] { "AAA-002", "AAA-001" }, RenderedCodes(cut));
    }

    [Fact]
    public void ClickingReleaseDateSort_OrdersNewestFirstWithUndatedMoviesLast()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", MetaReleaseDate = new DateTime(2025, 1, 1) },
            new Movie { Code = "AAA-002", MetaReleaseDate = null },
            new Movie { Code = "AAA-003", MetaReleaseDate = new DateTime(2026, 1, 1) });

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Sort:")).Click();
        cut.FindAll("button").Single(b => b.TextContent.Contains("Release date")).Click();

        Assert.Equal(new[] { "AAA-003", "AAA-001", "AAA-002" }, RenderedCodes(cut));
    }

    [Fact]
    public void ClickingRuntimeSort_OrdersLongestFirstWithUntimedMoviesLast()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", MetaRuntimeMinutes = 90 },
            new Movie { Code = "AAA-002", MetaRuntimeMinutes = null },
            new Movie { Code = "AAA-003", MetaRuntimeMinutes = 180 });

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Sort:")).Click();
        cut.FindAll("button").Single(b => b.TextContent.Contains("Runtime")).Click();

        Assert.Equal(new[] { "AAA-003", "AAA-001", "AAA-002" }, RenderedCodes(cut));
    }

    [Fact]
    public void ClickingRandomSort_ShowsEveryMovieExactlyOnceWithNoArrow()
    {
        using var factory = SetUpServices();
        SeedOrderedMovies(factory, 30);

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Sort:")).Click();
        cut.FindAll(".sort-dropdown-item").Single(b => b.TextContent.Contains("Random")).Click();

        // Order itself is seed-dependent (not asserted here), but every movie must still appear
        // exactly once, and the direction arrow (meaningless for a shuffle) must be gone.
        var codes = RenderedCodes(cut);
        Assert.Equal(30, codes.Count);
        Assert.Equal(codes.Distinct().Count(), codes.Count);
        Assert.StartsWith("Sort: Random", cut.FindAll("button").Single(b => b.TextContent.StartsWith("Sort:")).TextContent);
        Assert.DoesNotContain("▼", cut.FindAll("button").Single(b => b.TextContent.StartsWith("Sort:")).TextContent);
        Assert.DoesNotContain("▲", cut.FindAll("button").Single(b => b.TextContent.StartsWith("Sort:")).TextContent);
    }

    [Fact]
    public void ClickingRandomSortAgain_ReshufflesInsteadOfTogglingDirection()
    {
        using var factory = SetUpServices();
        SeedOrderedMovies(factory, 30);

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Sort:")).Click();
        cut.FindAll(".sort-dropdown-item").Single(b => b.TextContent.Contains("Random")).Click();
        var firstOrder = RenderedCodes(cut);

        // Re-picking Random a bunch of times should never surface duplicate/missing movies, even
        // though each click regenerates the shuffle seed.
        var sawDifferentOrder = false;
        for (var i = 0; i < 10 && !sawDifferentOrder; i++)
        {
            cut.FindAll("button").Single(b => b.TextContent.StartsWith("Sort:")).Click();
            cut.FindAll(".sort-dropdown-item").Single(b => b.TextContent.Contains("Random")).Click();

            var codes = RenderedCodes(cut);
            Assert.Equal(30, codes.Count);
            Assert.Equal(codes.Distinct().Count(), codes.Count);
            sawDifferentOrder = !codes.SequenceEqual(firstOrder);
        }
        Assert.True(sawDifferentOrder, "Expected at least one reshuffle to change the order across 10 attempts.");
    }

    [Fact]
    public void ClickingMissingFilter_NarrowsTheGridToMissingMoviesOnly()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", Status = MovieStatus.Missing },
            new Movie { Code = "AAA-002", Status = MovieStatus.Got });

        var cut = RenderLoaded();
        var missingButton = cut.FindAll("button").Single(b => b.TextContent.Contains("Wanted ("));
        missingButton.Click();

        var titles = cut.FindAll(".poster-title").Select(e => e.TextContent).ToList();
        Assert.Single(titles);
        Assert.Contains("AAA-001", titles);
    }

    [Fact]
    public void ResetFilters_ClearsTheStatusFilterWithoutChangingSort()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "BBB-002", Status = MovieStatus.Missing },
            new Movie { Code = "AAA-001", Status = MovieStatus.Got });

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Sort:")).Click();
        cut.FindAll(".sort-dropdown-item").Single(b => b.TextContent.Contains("Code")).Click();
        cut.FindAll("button").Single(b => b.TextContent.Contains("Wanted (")).Click();

        Assert.Equal("×", cut.Find(".dropdown-clear-btn").TextContent.Trim());
        cut.Find(".dropdown-clear-btn").Click();

        Assert.Equal(new[] { "AAA-001", "BBB-002" }, RenderedCodes(cut));
        Assert.StartsWith("Sort: Code", cut.FindAll("button").Single(b => b.TextContent.StartsWith("Sort:")).TextContent);
        Assert.Empty(cut.FindAll(".dropdown-clear-btn"));
    }

    [Fact]
    public void ResetFilters_FromEmptyResultRestoresTheGrid()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "AAA-001", Status = MovieStatus.Got });

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.Contains("Wanted (")).Click();

        Assert.Contains("No movies match the active filters.", cut.Markup);
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Reset filters").Click();

        Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut));
        Assert.DoesNotContain("No movies match the active filters.", cut.Markup);
    }

    [Fact]
    public void ResetFilters_ClearsSearchQuery()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", MetaStudio = "Studio A" },
            new Movie { Code = "BBB-002", MetaStudio = "Studio B" });

        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("?q=AAA");
        var cut = RenderLoaded();

        Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut));
        cut.Find(".dropdown-clear-btn").Click();

        Assert.Equal(new[] { "AAA-001", "BBB-002" }, RenderedCodes(cut).OrderBy(code => code));
        Assert.Equal("http://localhost/", nav.Uri);
        Assert.Empty(cut.FindAll(".dropdown-clear-btn"));
    }

    [Fact]
    public void ResetFilters_FromDropdownFilter_ClearsMultiSelectAndCountWithoutChangingSort()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", MediaWidth = 1920, MediaHeight = 1080 },
            new Movie { Code = "BBB-002", MediaWidth = 720, MediaHeight = 480 });

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Video")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Resolution")).Click();
        cut.FindAll(".sort-dropdown-subitem").Single(b => b.TextContent.Contains("HD")).Click();

        Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut));
        Assert.Equal("Filter (1)", cut.Find(".dropdown-main-btn").TextContent.Trim());
        Assert.Equal("×", cut.Find(".dropdown-clear-btn").TextContent.Trim());

        cut.Find(".dropdown-clear-btn").Click();

        Assert.StartsWith("Filter", cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).TextContent);
        Assert.DoesNotContain("Filter (", cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).TextContent);
        Assert.Empty(cut.FindAll(".dropdown-clear-btn"));
    }

    [Fact]
    public void ResolutionFilter_NotActiveByDefault_ShowsAllMovies()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", MediaWidth = 720 },
            new Movie { Code = "AAA-002", MediaWidth = 1920 },
            new Movie { Code = "AAA-003", MediaWidth = null });

        var cut = RenderLoaded();

        Assert.Equal(3, cut.FindAll(".poster-card").Count);
        Assert.DoesNotContain("Filter (1)", cut.Markup);
    }

    [Fact]
    public void ScanTypeFilter_AlwaysOffersProgressiveAndInterlaced()
    {
        using var factory = SetUpServices();

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Video")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Scan Type")).Click();

        Assert.Contains(cut.FindAll("button"), b => b.TextContent.Trim() == "Progressive");
        Assert.Contains(cut.FindAll("button"), b => b.TextContent.Trim() == "Interlaced");
    }

    [Fact]
    public void ScanTypeFilter_MatchesProgressiveOrEveryOtherProbedScanType_AndCombinesWithResolution()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", MediaWidth = 1920, MediaScanType = " progressive " },
            new Movie { Code = "AAA-002", MediaWidth = 1920, MediaScanType = "Interlaced" },
            new Movie { Code = "AAA-003", MediaWidth = 720, MediaScanType = "MBAFF" },
            new Movie { Code = "AAA-004", MediaWidth = 720, MediaScanType = "Mixed" },
            new Movie { Code = "AAA-005", MediaWidth = 720, MediaScanType = null });

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Video")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Scan Type")).Click();
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Interlaced").Click();

        Assert.Equal(new[] { "AAA-002", "AAA-003", "AAA-004" }, RenderedCodes(cut).OrderBy(code => code));
        Assert.Contains("Filter (1)", cut.Markup);

        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Resolution")).Click();
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "SD").Click();

        Assert.Equal(new[] { "AAA-003", "AAA-004" }, RenderedCodes(cut).OrderBy(code => code));

        var progressiveCut = RenderLoaded();
        progressiveCut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        progressiveCut.FindAll("button").Single(b => b.TextContent.StartsWith("Video")).Click();
        progressiveCut.FindAll("button").Single(b => b.TextContent.StartsWith("Scan Type")).Click();
        progressiveCut.FindAll("button").Single(b => b.TextContent.Trim() == "Progressive").Click();

        Assert.Equal(new[] { "AAA-001" }, RenderedCodes(progressiveCut));
    }

    [Fact]
    public void InterlacedMovie_ShowsHeightWithInterlacedSuffixOnPoster()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "AAA-001", MediaWidth = 1920, MediaHeight = 1080, MediaScanType = "Interlaced" });

        var cut = RenderLoaded();

        Assert.Contains(cut.FindAll(".poster-meta-sub"), element => element.TextContent.Trim() == "1080i");
    }

    [Fact]
    public void ClickingHdFilter_NarrowsToHdOnly_AndClickingAgainClears()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", MediaWidth = 720 },   // SD
            new Movie { Code = "AAA-002", MediaWidth = 1920 },  // HD (1080p)
            new Movie { Code = "AAA-003", MediaWidth = 1280 }, // HD (720p)
            new Movie { Code = "AAA-004", MediaWidth = 3840 }, // 4K
            new Movie { Code = "AAA-005", MediaWidth = null }); // never probed

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Video")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Resolution")).Click();
        // The dropdown (and the expanded Resolution group) deliberately stay open after a toggle
        // (see ToggleResolutionFilter) so several buckets can be picked without re-opening either —
        // no need to re-click "Filter"/"Resolution" here.
        cut.FindAll("button").Single(b => b.TextContent.Contains("HD (720p & 1080p)")).Click();

        var codes = RenderedCodes(cut);
        Assert.Equal(new[] { "AAA-002", "AAA-003" }, codes.OrderBy(c => c));
        Assert.Contains("Filter (1)", cut.Markup);

        cut.FindAll("button").Single(b => b.TextContent.Contains("HD (720p & 1080p)")).Click();

        Assert.Equal(5, cut.FindAll(".poster-card").Count);
        Assert.DoesNotContain("Filter (1)", cut.Markup);
    }

    [Fact]
    public void SelectingTwoResolutionBuckets_ShowsMoviesMatchingEither()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", MediaWidth = 720 },   // SD
            new Movie { Code = "AAA-002", MediaWidth = 1920 },  // HD
            new Movie { Code = "AAA-003", MediaWidth = 3840 }, // 4K
            new Movie { Code = "AAA-004", MediaWidth = 7680 }); // 8K

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Video")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Resolution")).Click();
        cut.FindAll("button").Single(b => b.TextContent == "SD").Click();
        cut.FindAll("button").Single(b => b.TextContent.Contains("4K")).Click();

        var codes = RenderedCodes(cut);
        Assert.Equal(new[] { "AAA-001", "AAA-003" }, codes.OrderBy(c => c));
        Assert.Contains("Filter (2)", cut.Markup);
    }

    [Fact]
    public void ActivatingResolutionFilter_UpdatesAllMissingGotCountsToMatch()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", Status = MovieStatus.Missing, MediaWidth = 720 },   // SD, Missing
            new Movie { Code = "AAA-002", Status = MovieStatus.Got, MediaWidth = 720 },      // SD, Got
            new Movie { Code = "AAA-003", Status = MovieStatus.Missing, MediaWidth = 3840 });  // 4K, Missing — excluded once filtered

        var cut = RenderLoaded();
        Assert.Contains("All (3)", cut.Markup);
        Assert.Contains("Wanted (2)", cut.Markup);
        Assert.Contains("Got (1)", cut.Markup);

        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Video")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Resolution")).Click();
        cut.FindAll("button").Single(b => b.TextContent == "SD").Click();

        // With the resolution filter narrowing to the two SD movies, the status counts should
        // reflect that — not stay frozen at the library's unfiltered totals.
        Assert.Contains("All (2)", cut.Markup);
        Assert.Contains("Wanted (1)", cut.Markup);
        Assert.Contains("Got (1)", cut.Markup);
    }

    [Fact]
    public void ClickingCodecFilter_NarrowsToThatCodecOnly()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", MediaVideoCodec = "AVC" },
            new Movie { Code = "AAA-002", MediaVideoCodec = "VP9" },
            new Movie { Code = "AAA-003", MediaVideoCodec = null });

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Video")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Codec")).Click();
        cut.FindAll("button").Single(b => b.TextContent == "AVC").Click();

        Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut));
    }

    [Fact]
    public void ClickingVrFormatFilter_NarrowsToThatFormat_AndFlatAddsTheVideosWithoutOne()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", LocalFileSizeBytes = 1, VrType = VrFormat.Vr180Sbs },
            new Movie { Code = "AAA-002", LocalFileSizeBytes = 1, VrType = VrFormat.ThreeDHsbs },
            new Movie { Code = "AAA-003", LocalFileSizeBytes = 1 },
            new Movie { Code = "AAA-004" });

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Video")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("VR / 3D format")).Click();
        cut.FindAll("button").Single(b => b.TextContent == "VR180 SBS").Click();
        Assert.Equal(["AAA-001"], RenderedCodes(cut));

        cut.FindAll("button").Single(b => b.TextContent == "Flat").Click();
        Assert.Equal(["AAA-001", "AAA-003"], RenderedCodes(cut).Order());
    }

    [Fact]
    public void ClickingActorCupSizeFilter_NarrowsToMoviesWithThatCupSize_AndResetClearsIt()
    {
        using var factory = SetUpServices();
        var e = new Movie { Code = "AAA-001" };
        e.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Eve", CupSize = "E" } });
        var seededB = new Movie { Code = "AAA-002" };
        seededB.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Bea", CupSize = "B" } });
        factory.AddRange(e, seededB, new Movie { Code = "AAA-003" });

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Actor")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Cup Size")).Click();
        cut.FindAll("button").Single(b => b.TextContent.Trim() == "E").Click();

        Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut));

        cut.FindAll("button").Single(b => b.GetAttribute("title") == "Reset all filters").Click();

        Assert.Equal(new[] { "AAA-001", "AAA-002", "AAA-003" }, RenderedCodes(cut).OrderBy(c => c));
    }

    private void RememberedMoviesState(string json)
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Cookie = "javbuddy-movies-view=" + Uri.EscapeDataString(json);
        httpContextAccessor.HttpContext.Returns(httpContext);
        Services.AddSingleton(httpContextAccessor);
    }

    private static void SeedBustMovies(AppDbContext db)
    {
        var big = new Movie { Code = "AAA-001", MetaReleaseDate = new DateTime(2021, 6, 15) };
        big.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Big", CupSize = "E", Bust = 95, BirthDate = new DateTime(2000, 6, 15) } });
        var small = new Movie { Code = "AAA-002", MetaReleaseDate = new DateTime(2021, 6, 15) };
        small.MovieActors.Add(new MovieActor { Actor = new Actor { FirstName = "Small", CupSize = "B", Bust = 80, BirthDate = new DateTime(1990, 6, 15) } });
        db.Movies.AddRange(big, small, new Movie { Code = "AAA-003" });
        db.SaveChanges();
    }

    [Fact]
    public void ActorAttributes_OfferTheMeasurementSliders_AndARememberedRangeNarrowsTheGrid()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext()) SeedBustMovies(db);
        RememberedMoviesState("""{"ActorAttributes":{"Bust":{"Min":90}}}""");

        var cut = RenderLoaded();

        Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut));
        Assert.Contains("Filter (1)", cut.Markup);
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Actor")).Click();
        Assert.Contains("Bust (90–95 cm)", cut.Markup);
        Assert.Contains("Age", cut.Markup);
    }

    [Fact]
    public void ActorAttributes_ARememberedSelectionTheLibraryNoLongerOffers_IsDroppedNotApplied()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext()) SeedBustMovies(db);
        // Cup K (nobody has it) and a bust floor below every known bust (the end stop: no limit): both stale.
        RememberedMoviesState("""{"ActorAttributes":{"CupSizes":["K"],"Bust":{"Min":40}}}""");

        var cut = RenderLoaded();

        Assert.Equal(new[] { "AAA-001", "AAA-002", "AAA-003" }, RenderedCodes(cut).OrderBy(c => c));
        Assert.DoesNotContain("Filter (", cut.Markup);
    }

    [Fact]
    public void ActorAttributes_ARememberedFloorAboveEveryKnownValue_IsPulledToTheTopAndShownAsActive()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext()) SeedBustMovies(db);
        RememberedMoviesState("""{"ActorAttributes":{"Bust":{"Min":120}}}""");

        var cut = RenderLoaded();

        Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut));
        Assert.Contains("Filter (1)", cut.Markup);
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Actor")).Click();
        Assert.Contains("Bust (95 cm)", cut.Markup);
    }

    [Fact]
    public void ActorAttributes_AgeRangeUsesTheReleaseDate_AndOldFlatCookieKeysAreIgnored()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext()) SeedBustMovies(db);
        // Big was 21 on AAA-001's release, Small was 31 on AAA-002's. The old flat keys must not break loading.
        RememberedMoviesState("""{"ActorCupSizeFilter":["E"],"ActorHeightMin":150,"ActorAttributes":{"Age":{"Min":30,"Max":35}}}""");

        var cut = RenderLoaded();

        Assert.Equal(new[] { "AAA-002" }, RenderedCodes(cut));
    }

    /// <summary>Creates a movie with the given genres resolved onto the real canonical Tags/
    /// MovieTags relation (reusing an already-created same-named Tag within this db instance) —
    /// the Movies grid's genre facets/filter read that relation, not MetaGenres.
    /// MetaGenres is still set (comma-joined) to match what TagNormalization would leave behind,
    /// even though the grid itself no longer reads it for genre purposes.</summary>
    private static void AddMovieWithGenres(AppDbContext db, string code, params string[] genres)
    {
        var movie = new Movie { Code = code, MetaGenres = genres.Length > 0 ? string.Join(", ", genres) : null };
        db.Movies.Add(movie);
        db.SaveChanges();

        foreach (var name in genres)
        {
            var tag = db.Tags.FirstOrDefault(t => t.Name == name);
            if (tag is null)
            {
                tag = new Tag { Name = name };
                db.Tags.Add(tag);
                db.SaveChanges();
            }
            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = tag.Id });
        }
        db.SaveChanges();
    }

    private static (int Amy, int Bea) SeedActorMovies(AppDbContext db)
    {
        var amy = new Actor { FirstName = "Amy" };
        var bea = new Actor { FirstName = "Bea" };
        var first = new Movie { Code = "AAA-001" };
        var second = new Movie { Code = "AAA-002" };
        first.MovieActors.Add(new MovieActor { Actor = amy });
        second.MovieActors.Add(new MovieActor { Actor = bea });
        db.Movies.AddRange(first, second, new Movie { Code = "AAA-003" });
        db.SaveChanges();
        return (amy.Id, bea.Id);
    }

    [Fact]
    public void ActorNameFilter_NarrowsTheGrid_AndIsRemembered()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext()) SeedActorMovies(db);

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Actor")).Click();
        cut.FindAll("button").Single(b => b.TextContent.Trim().StartsWith("Name")).Click();
        Assert.Equal(["Amy", "Bea"], cut.FindAll(".sort-dropdown-subitem").Select(b => b.TextContent.Trim()));
        cut.FindAll(".sort-dropdown-subitem").Single(b => b.TextContent.Trim() == "Amy").Click();

        Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut));
        Assert.Contains("Filter (1)", cut.Markup);
        var saved = JSInterop.Invocations.Last(inv => inv.Identifier == "lsJsonCookie.set").Arguments.Select(a => a?.ToString() ?? "").ToList();
        Assert.Contains(saved, a => a.Contains("\"ActorFilter\":[", StringComparison.Ordinal));
    }

    [Fact]
    public void ActorNameFilter_ARememberedSelectionIsApplied_AndAnActorNoLongerLinkedIsDropped()
    {
        using var factory = SetUpServices();
        int bea;
        using (var db = factory.CreateDbContext()) (_, bea) = SeedActorMovies(db);
        RememberedMoviesState($$"""{"ActorFilter":[{{bea}},99999]}""");

        var cut = RenderLoaded();

        Assert.Equal(new[] { "AAA-002" }, RenderedCodes(cut));
        Assert.Contains("Filter (1)", cut.Markup);
    }

    [Fact]
    public void RememberedExclusions_OfAStudioOrGenreNoMovieHas_AreDropped()
    {
        using var factory = SetUpServices();
        factory.AddRange(new Movie { Code = "AAA-001", MetaStudio = "S1" }, new Movie { Code = "AAA-002", MetaStudio = "S2" });
        RememberedMoviesState("""{"ExcludedStudioFilter":["S1","Gone"],"ExcludedGenreFilter":["Gone"]}""");

        var cut = RenderLoaded();

        Assert.Equal(new[] { "AAA-002" }, RenderedCodes(cut));
        Assert.Contains("Filter (1)", cut.Markup);
    }

    [Theory]
    [InlineData("StudioFilter", "AAA-001,AAA-002")]
    [InlineData("ExcludedStudioFilter", "AAA-003")]
    public void RememberedStudio_InAnotherCase_StillApplies(string field, string expected)
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", MetaStudio = "Velvet Orbit" }, new Movie { Code = "AAA-002", MetaStudio = "VELVET ORBIT" }, new Movie { Code = "AAA-003", MetaStudio = "Northlight" });
        RememberedMoviesState($$"""{"{{field}}":["velvet orbit"]}""");

        var cut = RenderLoaded();

        Assert.Equal(expected, string.Join(",", RenderedCodes(cut).Order(StringComparer.Ordinal)));
        Assert.Contains("Filter (1)", cut.Markup);
    }

    [Fact]
    public void RememberedLibraries_NoMovieIsIn_AreDropped()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", LocalRootPath = "/a" }, new Movie { Code = "AAA-002", LocalRootPath = "/b" }, new Movie { Code = "AAA-003", LocalRootPath = "/c" });
        RememberedMoviesState("""{"LibrariesFilter":["/a","/gone"],"ExcludedLibraryFilter":["/b","/gone too"]}""");

        var cut = RenderLoaded();

        Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut));
        Assert.Contains("Filter (2)", cut.Markup);
    }

    [Fact]
    public void VrMovie_ShowsAVrBadgeOnItsPoster_AndItsFormatBesideTheResolution()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "SIVR-059", Status = MovieStatus.Got, MediaWidth = 3840, MediaHeight = 1920, MediaScanType = "Progressive", VrType = "VR180 SBS" },
            new Movie { Code = "AAA-001", Status = MovieStatus.Got, MediaWidth = 1920, MediaHeight = 1080, MediaScanType = "Progressive", VrType = "3D HSBS" },
            new Movie { Code = "AAA-002", Status = MovieStatus.Got, MediaWidth = 1920, MediaHeight = 1080, MediaScanType = "Progressive" });

        var cut = RenderLoaded();

        var badges = cut.FindAll(".poster-corner-badge").Select(b => (b.TextContent, b.GetAttribute("title"))).OrderBy(b => b.TextContent).ToList();
        Assert.Equal([("3D", "3D HSBS"), ("VR", "VR180 SBS")], badges);
        var subLines = cut.FindAll(".poster-meta-sub").Select(e => e.TextContent.Trim()).ToList();
        Assert.Contains(subLines, l => l.EndsWith(" · VR180 SBS", StringComparison.Ordinal));
        Assert.Contains("HD · 3D HSBS", subLines);
        Assert.Contains("HD", subLines);
    }

    [Fact]
    public void UncheckingShowVrBadge_HidesTheVrBadge_ButKeepsTheFormatBesideTheResolution()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "AAA-001", Status = MovieStatus.Got, MediaWidth = 1920, MediaHeight = 1080, MediaScanType = "Progressive", VrType = "3D HSBS" });

        var cut = RenderLoaded();
        Assert.Single(cut.FindAll(".poster-corner-badge")); // Show VR Badge defaults to on

        cut.FindAll("button").Single(b => b.TextContent == "Options").Click();
        cut.Find("#show-vr-check").Change(false);

        Assert.Empty(cut.FindAll(".poster-corner-badge"));
        Assert.Contains("HD · 3D HSBS", cut.FindAll(".poster-meta-sub").Select(e => e.TextContent.Trim()));
    }

    [Fact]
    public void AnyVrFilter_ShowsOnlyVrAnd3DMovies()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", VrType = "VR180 SBS" },
            new Movie { Code = "AAA-002", VrType = "3D" },
            new Movie { Code = "AAA-003" });

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Video")).Click();
        cut.FindAll("button").First(b => b.TextContent.StartsWith("VR / 3D format")).Click();
        cut.FindAll(".sort-dropdown-subitem").Single(b => b.TextContent.Trim() == "Any VR / 3D").Click();

        Assert.Equal(new[] { "AAA-001", "AAA-002" }, RenderedCodes(cut).OrderBy(c => c));
    }

    [Fact]
    public void ClickingGenreFilter_MatchesWholeGenreNotAsASubstring()
    {
        // This is really testing that selecting "VR" doesn't also match a movie whose genre is
        // merely a superstring like "VRKM" (a naive Contains() on MetaGenres's raw text would get
        // this wrong) — the grid now matches against the exact canonical Tag name instead.
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext())
        {
            AddMovieWithGenres(db, "AAA-001", "VR");
            AddMovieWithGenres(db, "AAA-002", "VRKM");
            AddMovieWithGenres(db, "AAA-003", "Solowork", "VR");
            AddMovieWithGenres(db, "AAA-004", "VR", "Solowork");
            AddMovieWithGenres(db, "AAA-005", "Anal");
        }

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Genre")).Click();
        cut.FindAll("button").Single(b => b.TextContent == "VR").Click();

        var codes = RenderedCodes(cut);
        Assert.Equal(new[] { "AAA-001", "AAA-003", "AAA-004" }, codes.OrderBy(c => c));
    }

    [Fact]
    public void ClickingAGenreAgain_ExcludesIt_AndAThirdClickClearsIt()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext())
        {
            AddMovieWithGenres(db, "AAA-001", "VR");
            AddMovieWithGenres(db, "AAA-002", "Solowork");
            AddMovieWithGenres(db, "AAA-003", "Solowork", "VR");
        }

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Genre")).Click();
        AngleSharp.Dom.IElement Vr() => cut.FindAll("button.sort-dropdown-subitem").Single(b => b.TextContent.StartsWith("VR"));

        Vr().Click();
        Assert.Equal(new[] { "AAA-001", "AAA-003" }, RenderedCodes(cut).OrderBy(c => c));

        Vr().Click();
        Assert.Equal(new[] { "AAA-002" }, RenderedCodes(cut));
        Assert.Contains("multiselect-excluded", Vr().ClassList);

        Vr().Click();
        Assert.Equal(3, RenderedCodes(cut).Count);
    }

    [Fact]
    public void GenreFacetsAndFilter_TagNameContainingAComma_ResolvesAsOneGenreNotTwo()
    {
        // A canonical Tag name that itself contains a comma (e.g. "Nasty, hardcore") must stay one
        // genre — both as a single facet in the dropdown and as a single exact match when clicked —
        // not get split into "Nasty" and "hardcore" pieces the way re-parsing MetaGenres's own
        // comma-joined text would.
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext())
        {
            AddMovieWithGenres(db, "AAA-001", "Nasty, hardcore", "VR");
            AddMovieWithGenres(db, "AAA-002", "Nasty", "hardcore");
        }

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Genre")).Click();

        var options = cut.FindAll(".sort-dropdown-subitem").Select(b => b.TextContent.Trim()).ToList();
        Assert.Contains("Nasty, hardcore", options);
        Assert.Contains("Nasty", options);
        Assert.Contains("hardcore", options);

        cut.FindAll("button").Single(b => b.TextContent == "Nasty, hardcore").Click();

        var codes = RenderedCodes(cut);
        Assert.Equal(new[] { "AAA-001" }, codes);
    }

    [Fact]
    public void SelectingTwoGenres_ShowsMoviesMatchingEither()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext())
        {
            AddMovieWithGenres(db, "AAA-001", "VR");
            AddMovieWithGenres(db, "AAA-002", "Solowork");
            AddMovieWithGenres(db, "AAA-003", "Anal");
        }

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Genre")).Click();
        cut.FindAll("button").Single(b => b.TextContent == "VR").Click();
        cut.FindAll("button").Single(b => b.TextContent == "Solowork").Click();

        var codes = RenderedCodes(cut);
        Assert.Equal(new[] { "AAA-001", "AAA-002" }, codes.OrderBy(c => c));
    }

    [Fact]
    public void TypingInGenreSearch_FiltersTheVisibleOptions()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext())
        {
            AddMovieWithGenres(db, "AAA-001", "VR");
            AddMovieWithGenres(db, "AAA-002", "Solowork");
            AddMovieWithGenres(db, "AAA-003", "Anal");
        }

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Genre")).Click();
        Assert.Equal(3, cut.FindAll(".sort-dropdown-subitem").Count);

        cut.Find("input[type=text]").Input("solo");

        var visible = cut.FindAll(".sort-dropdown-subitem").Select(b => b.TextContent.Trim()).ToList();
        Assert.Equal(new[] { "Solowork" }, visible);
    }

    [Fact]
    public void ClickingSelectAllGenres_SelectsOnlyTheCurrentlySearchedOnes()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext())
        {
            AddMovieWithGenres(db, "AAA-001", "VR");
            AddMovieWithGenres(db, "AAA-002", "VR", "Solowork");
            AddMovieWithGenres(db, "AAA-003", "Anal");
        }

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Genre")).Click();
        // Narrows the visible options to just "VR" — "Solowork" and "Anal" don't match "vr".
        cut.Find("input[type=text]").Input("vr");

        cut.FindAll("button").Single(b => b.TextContent == "Select All").Click();

        var codes = RenderedCodes(cut);
        Assert.Equal(new[] { "AAA-001", "AAA-002" }, codes.OrderBy(c => c));
        Assert.Contains("Genre (1)", cut.Markup);
    }

    [Fact]
    public void ClickingNoneGenres_ClearsAllSelectionsRegardlessOfActiveSearch()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext())
        {
            AddMovieWithGenres(db, "AAA-001", "VR");
            AddMovieWithGenres(db, "AAA-002", "Solowork");
        }

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Genre")).Click();
        cut.FindAll("button").Single(b => b.TextContent == "VR").Click();
        cut.FindAll("button").Single(b => b.TextContent.Contains("Solowork")).Click();
        Assert.Contains("Genre (2)", cut.Markup);

        // "None" clears every selection, not just whatever the active search happens to show.
        cut.Find("input[type=text]").Input("vr");
        cut.FindAll("button").Single(b => b.TextContent == "None").Click();

        Assert.Equal(2, cut.FindAll(".poster-card").Count);
        Assert.DoesNotContain("Genre (", cut.Markup);
    }

    [Fact]
    public void ClickingHasSubtitlesFeature_MatchesEitherSidecarFileOrEmbeddedTrack()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", MediaHasSubtitleFile = true },               // sidecar file
            new Movie { Code = "AAA-002", MediaSubtitleCount = 2 },                     // embedded track
            new Movie { Code = "AAA-003", MediaHasSubtitleFile = false, MediaSubtitleCount = 0 },
            new Movie { Code = "AAA-004" });                                             // never scanned

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").First(b => b.TextContent.StartsWith("Features")).Click();
        cut.FindAll("button").Single(b => b.TextContent == "Has subtitles").Click();

        var codes = RenderedCodes(cut);
        Assert.Equal(new[] { "AAA-001", "AAA-002" }, codes.OrderBy(c => c));
        Assert.Contains("Filter (1)", cut.Markup);
    }

    [Fact]
    public void ClickingHasTrailersFeature_MatchesOnlyMoviesWithATrailerFile()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", MediaHasTrailerFile = true },
            new Movie { Code = "AAA-002", MediaHasTrailerFile = false },
            new Movie { Code = "AAA-003" });                                              // never scanned

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").First(b => b.TextContent.StartsWith("Features")).Click();
        cut.FindAll("button").Single(b => b.TextContent == "Has trailers").Click();

        var codes = RenderedCodes(cut);
        Assert.Equal(new[] { "AAA-001" }, codes);
        Assert.Contains("Filter (1)", cut.Markup);
    }

    [Fact]
    public void ClickingFavoritesFeature_MatchesOnlyFavoritedMovies()
    {
        using var factory = SetUpServices();
        factory.AddRange(new Movie { Code = "AAA-001", IsFavorite = true }, new Movie { Code = "AAA-002" });

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").First(b => b.TextContent.StartsWith("Features")).Click();
        cut.FindAll("button").Single(b => b.TextContent == "Favorites").Click();

        Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut));
        Assert.Contains("Filter (1)", cut.Markup);
    }

    [Fact]
    public void WriteNfoButton_OnlyShowsWithAnNfoDriftFilter_AndOpensTheConfirmation()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", NfoDriftKind = NfoDriftKind.JavbuddyChanged },
            new Movie { Code = "AAA-002", NfoDriftKind = NfoDriftKind.ExternalEdit });

        var cut = RenderLoaded();
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.Contains("Write Javbuddy metadata to .nfo"));

        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").First(b => b.TextContent.StartsWith("Features")).Click();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("NFO drift")).Click();
        cut.FindAll("button.sort-dropdown-subitem").Single(b => b.TextContent.Trim() == "External edit").Click();

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Write Javbuddy metadata to .nfo").Click();

        // The confirmation counts only what the current filter shows.
        cut.WaitForAssertion(() => Assert.Contains("External edit (1) / Both changed (0)", cut.Markup));
        Assert.Contains("Javbuddy changed (0)", cut.Markup);
    }

    [Fact]
    public void DateFavoritedSort_PutsNewestFavoritesFirstThenTheRestByCode()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001" },
            new Movie { Code = "AAA-002", IsFavorite = true, FavoritedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
            new Movie { Code = "AAA-003" },
            new Movie { Code = "AAA-004", IsFavorite = true, FavoritedAt = new DateTime(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc) });

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Sort:")).Click();
        cut.FindAll("button.sort-dropdown-item").Single(b => b.TextContent.Trim().StartsWith("Date favorited")).Click();

        Assert.Equal(new[] { "AAA-004", "AAA-002", "AAA-001", "AAA-003" }, RenderedCodes(cut));
    }

    [Fact]
    public void ClickingPosterHeart_FavoritesTheMovieAndFillsTheHeart()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "AAA-001" });

        var cut = RenderLoaded();
        var heart = cut.Find("button.poster-favorite");
        Assert.Equal("false", heart.GetAttribute("aria-pressed"));

        heart.Click();

        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("button.poster-favorite").GetAttribute("aria-pressed")));
        using var readDb = factory.CreateDbContext();
        Assert.True(readDb.Movies.Single(m => m.Code == "AAA-001").IsFavorite);
    }

    [Fact]
    public void UnfavoritingUnderFavoritesFilter_DropsTheMovieFromTheGrid()
    {
        using var factory = SetUpServices();
        factory.AddRange(new Movie { Code = "AAA-001", IsFavorite = true }, new Movie { Code = "AAA-002", IsFavorite = true });

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").First(b => b.TextContent.StartsWith("Features")).Click();
        cut.FindAll("button").Single(b => b.TextContent == "Favorites").Click();
        Assert.Equal(2, cut.FindAll(".poster-card").Count);

        cut.Find("button.poster-favorite[aria-label='Unfavorite AAA-001']").Click();

        cut.WaitForAssertion(() => Assert.Equal(new[] { "AAA-002" }, RenderedCodes(cut)));
    }

    [Fact]
    public void OptionsButton_OpensModalWithDefaultValues()
    {
        // No IHttpContextAccessor is registered in bUnit's DI container (see SetUpServices),
        // so LoadPosterOptionsFromCookie degrades to "no cookie, keep the defaults" — same as a
        // fresh browser with nothing saved yet.
        using var factory = SetUpServices();

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent == "Options").Click();

        Assert.Contains("Poster Options", cut.Markup);
        var posterSizeSelect = cut.Find("#poster-size-select");
        Assert.Equal("medium", posterSizeSelect.GetAttribute("value"));
        Assert.True(((AngleSharp.Html.Dom.IHtmlInputElement)cut.Find("#show-title-check")).IsChecked);
        Assert.True(((AngleSharp.Html.Dom.IHtmlInputElement)cut.Find("#show-status-check")).IsChecked);
        Assert.True(((AngleSharp.Html.Dom.IHtmlInputElement)cut.Find("#show-size-check")).IsChecked);
        Assert.True(((AngleSharp.Html.Dom.IHtmlInputElement)cut.Find("#show-quality-check")).IsChecked);
        Assert.True(((AngleSharp.Html.Dom.IHtmlInputElement)cut.Find("#show-vr-check")).IsChecked);
    }

    [Fact]
    public void ClosingOptionsModal_ViaCloseButton_HidesIt()
    {
        using var factory = SetUpServices();

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent == "Options").Click();
        Assert.Contains("Poster Options", cut.Markup);

        cut.FindAll("button").Single(b => b.TextContent == "Close").Click();

        Assert.DoesNotContain("Poster Options", cut.Markup);
    }

    [Theory]
    [InlineData("#show-title-check", "movie-poster-hide-title")]
    [InlineData("#show-status-check", "movie-poster-hide-status")]
    public void UncheckingAPosterOption_AddsItsHideClassToGrid(string checkbox, string hideClass)
    {
        using var factory = SetUpServices();

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent == "Options").Click();
        cut.Find(checkbox).Change(false);

        var grid = cut.Find(".movie-poster-grid");
        Assert.Contains(hideClass, grid.ClassList);
    }

    [Fact]
    public void PosterMetaLine_ShowsTheMoviesActualStatus()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", Status = MovieStatus.Missing },
            new Movie { Code = "AAA-002", Status = MovieStatus.Got });

        var cut = RenderLoaded();

        var metaLines = cut.FindAll(".poster-meta").Select(e => e.TextContent.Trim()).ToList();
        Assert.Contains("Wanted", metaLines);
        Assert.Contains("Got", metaLines);
    }

    [Fact]
    public void TurningOffEveryOption_CollapsesPosterInfoEntirely()
    {
        // Regression: PosterCard's ".poster-info" wrapper has its own padding regardless of
        // whether title/meta/meta-sub end up with anything to show inside it — with every toggle
        // off, that padding was left behind as dead space under the status bar unless the whole
        // block collapses (movie-poster-hide-info), not just its individual children.
        using var factory = SetUpServices();

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent == "Options").Click();
        cut.Find("#show-title-check").Change(false);
        cut.Find("#show-status-check").Change(false);
        cut.Find("#show-size-check").Change(false);
        cut.Find("#show-quality-check").Change(false);

        var grid = cut.Find(".movie-poster-grid");
        Assert.Contains("movie-poster-hide-info", grid.ClassList);
    }

    [Fact]
    public void TurningOnAnySingleOption_DoesNotCollapsePosterInfo()
    {
        using var factory = SetUpServices();

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent == "Options").Click();
        cut.Find("#show-title-check").Change(false);
        cut.Find("#show-status-check").Change(false);
        cut.Find("#show-size-check").Change(false);
        // Show Quality stays on.

        var grid = cut.Find(".movie-poster-grid");
        Assert.DoesNotContain("movie-poster-hide-info", grid.ClassList);
    }

    // A live circuit's HttpContext keeps the cookie from its first request, so poster
    // options changed earlier in the session only reach a revisit through the browser's own copy.
    [Fact]
    public void Movies_UsesThePosterOptionsTheBrowserRemembers()
    {
        JSInterop.Setup<string?>("lsPosterOptions.get").SetResult("""{"PosterSize":"large","ShowTitle":false}""");
        using var factory = SetUpServices();

        var cut = RenderLoaded();

        cut.WaitForAssertion(() =>
        {
            var classes = cut.Find(".movie-poster-grid").ClassList;
            Assert.Contains("movie-poster-size-large", classes);
            Assert.Contains("movie-poster-hide-title", classes);
        });
    }

    [Theory]
    [InlineData("small")]
    [InlineData("large")]
    public void ChangingPosterSize_UpdatesGridSizeClass(string size)
    {
        using var factory = SetUpServices();

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent == "Options").Click();
        cut.Find("#poster-size-select").Change(size);

        var grid = cut.Find(".movie-poster-grid");
        Assert.Contains($"movie-poster-size-{size}", grid.ClassList);
    }

    [Fact]
    public void TogglingShowQuality_AddsAndRemovesTheResolutionMetaLine()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "AAA-001", MediaWidth = 1920 }); // HD bucket

        var cut = RenderLoaded();
        Assert.Contains("HD", cut.Markup); // Show Quality defaults to on

        cut.FindAll("button").Single(b => b.TextContent == "Options").Click();
        cut.Find("#show-quality-check").Change(false);

        Assert.DoesNotContain("HD", cut.Markup);
    }

    [Fact]
    public void TogglingShowSize_AddsAndRemovesTheFileSizeMetaLine()
    {
        // Scoped to .poster-meta-sub specifically, not the whole page: the stats footer's own
        // "Total File Size" figure formats the same way and isn't gated by this per-card toggle,
        // so with a single 1GB movie it would otherwise also read "1 GB" and mask a real failure.
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "AAA-001", LocalFileSizeBytes = 1024L * 1024 * 1024 }); // "1 GB"

        var cut = RenderLoaded();
        Assert.Contains(cut.FindAll(".poster-meta-sub"), e => e.TextContent == "1 GB"); // Show Size defaults to on

        cut.FindAll("button").Single(b => b.TextContent == "Options").Click();
        cut.Find("#show-size-check").Change(false);

        Assert.DoesNotContain(cut.FindAll(".poster-meta-sub"), e => e.TextContent == "1 GB");
    }

    [Fact]
    public void ReleaseYear_IsNeverRenderedOnAPosterCard()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "AAA-001", MetaReleaseDate = new DateTime(2019, 1, 1) });

        var cut = RenderLoaded();

        // What the card shows and says, not its markup: a random element id there can contain "2019".
        var card = cut.Find(".poster-card");
        Assert.Contains("AAA-001", card.TextContent);
        Assert.DoesNotContain("2019", card.TextContent);
        string[] spoken = ["title", "alt", "aria-label"];
        Assert.DoesNotContain(card.QuerySelectorAll("*").Append(card), e => spoken.Any(a => e.GetAttribute(a)?.Contains("2019") == true));
    }

    [Fact]
    public void TypingInTextFilter_DoesNotImmediatelyReloadTheGrid()
    {
        // Regression: the text filter used to call ResetAndLoadAsync synchronously on
        // every keystroke; OnTextFilterInput now debounces it behind a 250ms Task.Delay, so right
        // after the input event fires — before that delay elapses — the grid must still be
        // showing whatever it had before this keystroke.
        using var factory = SetUpServices();
        factory.AddRange(new Movie { Code = "AAA-001" }, new Movie { Code = "BBB-002" });

        var cut = RenderLoaded();

        cut.Find("input[type=search]").Input("AAA");

        Assert.Equal(new[] { "AAA-001", "BBB-002" }, RenderedCodes(cut).OrderBy(c => c));
    }

    [Fact]
    public void TypingInTextFilter_AfterTheDebounceDelay_FiltersTheGrid()
    {
        using var factory = SetUpServices();
        factory.AddRange(new Movie { Code = "AAA-001" }, new Movie { Code = "BBB-002" });

        var cut = RenderLoaded();

        cut.Find("input[type=search]").Input("AAA");

        cut.WaitForAssertion(() => Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut)));
    }

    [Fact]
    public async Task RapidSuccessiveKeystrokes_OnlyTriggerOneReloadForTheFinalValue()
    {
        // The actual bug: without cancel-and-restart, every keystroke queued its own
        // reload. Each cancels the previous keystroke's still-pending debounce (see
        // textFilterDebounceCts in OnTextFilterInput), so of these three rapid keystrokes only the
        // last one's Task.Delay ever completes — the first two never reach ResetAndLoadAsync.
        var (factory, counting) = SetUpServicesWithCallCounting();
        using var disposableFactory = factory;
        await factory.AddRangeAsync(new Movie { Code = "AAA-001" }, new Movie { Code = "AAB-002" }, new Movie { Code = "BBB-003" });

        // The debounce runs on this clock, so a slow runner can't let a keystroke's 250ms window
        // elapse before the next keystroke arrives.
        var clock = new FakeTimeProvider();
        Services.AddSingleton<TimeProvider>(clock);

        var cut = RenderLoaded();
        var baseline = counting.CreateCount;

        // Each keystroke's task completes once its handler has: the superseded ones when cancelled,
        // the last one only after its reload, so awaiting them needs no wall-clock timeout.
        var keystrokes = new[] { "A", "AA", "AAB" }
            .Select(value => cut.InvokeAsync(() => cut.Find("input[type=search]").InputAsync(value)))
            .ToList();
        // Events only queue while the renderer's dispatcher is busy; this runs after all three, so
        // the last one's debounce is on the fake clock before it's advanced.
        await cut.InvokeAsync(() => { });

        // None of the three 250ms debounce windows has elapsed yet, so no reload has started.
        Assert.Equal(baseline, counting.CreateCount);

        clock.Advance(TimeSpan.FromMilliseconds(250));
        await Task.WhenAll(keystrokes);
        Assert.Equal(new[] { "AAB-002" }, RenderedCodes(cut));

        // ResetAndLoadAsync opens exactly four DbContexts per call (the filtered-count query,
        // the summary query, the downloading count and the window fetch) — one settled reload, not one per
        // keystroke, means exactly 4 more here regardless of how many keystrokes preceded it.
        Assert.Equal(baseline + 4, counting.CreateCount);
    }

    [Fact]
    public void Studio_QueryParameter_IsIgnored()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", MetaStudio = "Studio A" },
            new Movie { Code = "BBB-002", MetaStudio = "Studio B" });

        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("?studio=Studio%20A");

        var cut = RenderLoaded();

        Assert.Equal(new[] { "AAA-001", "BBB-002" }, RenderedCodes(cut).OrderBy(c => c));
    }

    [Fact]
    public void Genre_QueryParameter_IsIgnored()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", MetaGenres = "Drama, Romance" },
            new Movie { Code = "BBB-002", MetaGenres = "Comedy" });

        var nav = Services.GetRequiredService<NavigationManager>();
        nav.NavigateTo("?genre=Drama");

        var cut = RenderLoaded();

        Assert.Equal(new[] { "AAA-001", "BBB-002" }, RenderedCodes(cut).OrderBy(c => c));
    }

    [Fact]
    public void Studio_PendingNavigationState_FiltersGridToMatchingMovies()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", MetaStudio = "Studio A" },
            new Movie { Code = "BBB-002", MetaStudio = "Studio B" });

        var filterState = Services.GetRequiredService<MovieFilterNavigationState>();
        Nav.NavigateTo(filterState.SetPendingFilter(studio: "Studio A"));

        var cut = RenderLoaded();

        Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut));
        Assert.Null(filterState.PendingAt(Nav));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyAPageOpenedWithAClickedFilter_StartsAtTheTop(bool clicked)
    {
        using var factory = SetUpServices();
        factory.AddRange(Enumerable.Range(0, 200).Select(i => new Movie { Code = $"AAA-{i:D3}", MetaStudio = "Studio A" }).ToArray());
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Cookie = "javbuddy-movies-window-start=60";
        Services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = httpContext });
        if (clicked) Nav.NavigateTo(Services.GetRequiredService<MovieFilterNavigationState>().SetPendingFilter(studio: "Studio A"));

        var spacer = RenderLoaded().Find(".virtualized-grid-spacer");

        Assert.Equal(clicked ? "0" : "60", spacer.GetAttribute("data-window-start"));
        Assert.Equal(clicked, spacer.HasAttribute("data-start-at-top"));
    }

    [Fact]
    public void ANewSearch_StartsAtTheTop_AndEachOneLeavesTheAddress()
    {
        using var factory = SetUpServices();
        factory.AddRange(new Movie { Code = "AAA-001" }, new Movie { Code = "BBB-002" });
        Nav.NavigateTo("/?q=AAA&newSearch=one");

        var cut = RenderLoaded();

        Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut));
        Assert.True(cut.Find(".virtualized-grid-spacer").HasAttribute("data-start-at-top"));
        cut.WaitForAssertion(() => Assert.Equal(["one"], RemovedSearches()));

        Nav.NavigateTo("/?q=AAA&newSearch=two");
        cut.WaitForAssertion(() => Assert.Equal(["one", "two"], RemovedSearches()));
        Nav.NavigateTo("/?q=AAA&newSearch=three");
        cut.WaitForAssertion(() => Assert.Equal(["one", "two", "three"], RemovedSearches()));

        IEnumerable<object?> RemovedSearches() => JSInterop.Invocations["lsAddress.removeQueryParameter"]
            .Where(i => Equals(i.Arguments[0], "newSearch")).Select(i => i.Arguments[1]);
    }

    // Back on a page left scrolled down, then a search before it has loaded.
    [Fact]
    public async Task ANewSearch_WhileThePageStillLoads_StartsAtTheTop()
    {
        using var factory = SetUpServices();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Cookie = "javbuddy-movies-window-start=60";
        Services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = httpContext });
        var options = await TestServices.MovieGridQueryService(factory).GetLibraryOptionsAsync();
        var loading = new TaskCompletionSource<MovieLibraryOptions>();
        var query = Substitute.For<IMovieGridQueryService>();
        query.GetLibraryOptionsAsync(Arg.Any<CancellationToken>()).Returns(loading.Task);
        query.CountAsync(default!, default).ReturnsForAnyArgs(200);
        query.GetStatusCountsAsync(default!, default).ReturnsForAnyArgs(new MovieStatusCounts(200, 200, 0));
        query.GetDownloadingCodesAsync(default).ReturnsForAnyArgs([]);
        query.GetRangeAsync(default!, default!, default, default).ReturnsForAnyArgs(call => Enumerable.Range(call.ArgAt<int>(2) + 1, call.ArgAt<int>(3))
            .Select(i => new Movie { Id = i, Code = $"AAA-{i:000}" }).ToList());
        Services.AddSingleton(query);
        var cut = Render<Movies>();

        Nav.NavigateTo("/?q=AAA&newSearch=one");
        loading.SetResult(options);

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".poster-card")));
        var spacer = cut.Find(".virtualized-grid-spacer");
        Assert.Equal("0", spacer.GetAttribute("data-window-start"));
        Assert.True(spacer.HasAttribute("data-start-at-top"));
    }

    [Fact]
    public async Task PendingNavigationState_OnlyReachesThePageOpenedWithItsAddress()
    {
        using var factory = SetUpServices();
        await factory.AddRangeAsync(
            new Movie { Code = "AAA-001", MetaStudio = "Studio A" },
            new Movie { Code = "BBB-002", MetaStudio = "Studio B" });
        var filterState = Services.GetRequiredService<MovieFilterNavigationState>();
        var clickedInTabA = filterState.SetPendingFilter(studio: "Studio A");
        var clickedInTabB = filterState.SetPendingFilter(studio: "Studio B");

        // A third tab opens the Movies page while both are pending. Each page is closed before the next opens, as they
        // share one address here.
        Assert.Equal(new[] { "AAA-001", "BBB-002" }, RenderedCodes(RenderLoaded()).OrderBy(code => code));

        await DisposeComponentsAsync();
        Nav.NavigateTo(clickedInTabA);
        Assert.Equal(new[] { "AAA-001" }, RenderedCodes(RenderLoaded()));

        await DisposeComponentsAsync();
        Nav.NavigateTo(clickedInTabB);
        Assert.Equal(new[] { "BBB-002" }, RenderedCodes(RenderLoaded()));
    }

    [Fact]
    public void PendingNavigationState_ReachingAnOpenPage_IsAppliedAndConsumed()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", MetaStudio = "Studio A" },
            new Movie { Code = "BBB-002", MetaStudio = "Studio B" });
        var filterState = Services.GetRequiredService<MovieFilterNavigationState>();
        Nav.NavigateTo(filterState.SetPendingFilter(studio: "Studio A"));
        var cut = RenderLoaded();

        Nav.NavigateTo(filterState.SetPendingFilter(studio: "Studio B"));

        cut.WaitForAssertion(() => Assert.Equal(new[] { "BBB-002" }, RenderedCodes(cut)));
        cut.WaitForAssertion(() => Assert.Null(filterState.PendingAt(Nav)));
    }

    [Fact]
    public void ContentType_PendingNavigationState_FiltersGridToThatType()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001" },
            new Movie { Code = "BBB-002", ContentType = MovieContentType.Uncensored },
            new Movie { Code = "CCC-003", ContentType = MovieContentType.Decensored });

        var filterState = Services.GetRequiredService<MovieFilterNavigationState>();
        Nav.NavigateTo(filterState.SetPendingContentTypeFilter(MovieContentType.Uncensored));

        var cut = RenderLoaded();

        Assert.Equal(new[] { "BBB-002" }, RenderedCodes(cut));
        Assert.Null(filterState.PendingAt(Nav));
    }

    [Fact]
    public void Genre_PendingNavigationState_FiltersGridToMatchingMovies()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext())
        {
            AddMovieWithGenres(db, "AAA-001", "Drama", "Romance");
            AddMovieWithGenres(db, "BBB-002", "Comedy");
        }

        var filterState = Services.GetRequiredService<MovieFilterNavigationState>();
        Nav.NavigateTo(filterState.SetPendingFilter(genre: "Drama"));

        var cut = RenderLoaded();

        Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut));
        Assert.Null(filterState.PendingAt(Nav));
    }

    [Fact]
    public void CodePrefix_PendingNavigationState_FiltersCodesWithoutMatchingTitles()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "HMN-869", MetaTitle = "Matching code" },
            new Movie { Code = "ABC-123", MetaTitle = "HMN appears only in this title" },
            new Movie { Code = "IPX-456", Title = "Different movie" });

        var filterState = Services.GetRequiredService<MovieFilterNavigationState>();
        Nav.NavigateTo(filterState.SetPendingFilter(codePrefix: "HMN"));

        var cut = RenderLoaded();

        Assert.Equal(new[] { "HMN-869" }, RenderedCodes(cut));
        Assert.Equal("HMN", cut.Find("input[type=search]").GetAttribute("value"));
        Assert.Null(filterState.PendingAt(Nav));
    }

    [Fact]
    public void ClearingTextFilter_AfterCodePrefixNavigation_ReturnsToNormalSearch()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "HMN-869" },
            new Movie { Code = "ABC-123", MetaTitle = "HMN appears only in this title" },
            new Movie { Code = "IPX-456", Title = "Different movie" });

        var filterState = Services.GetRequiredService<MovieFilterNavigationState>();
        Nav.NavigateTo(filterState.SetPendingFilter(codePrefix: "HMN"));
        var cut = RenderLoaded();

        cut.Find("input[type=search]").Input(string.Empty);

        cut.WaitForAssertion(
            () => Assert.Equal(new[] { "ABC-123", "HMN-869", "IPX-456" }, RenderedCodes(cut).OrderBy(code => code)),
            TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void ViewStateCookie_RestoresStatusFilterOnFreshLoad()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", Status = MovieStatus.Missing },
            new Movie { Code = "AAA-002", Status = MovieStatus.Got });

        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Cookie = "javbuddy-movies-view=" + Uri.EscapeDataString("""{"Filter":1}""");
        httpContextAccessor.HttpContext.Returns(httpContext);
        Services.AddSingleton(httpContextAccessor);

        var cut = RenderLoaded();

        Assert.Equal(new[] { "AAA-002" }, RenderedCodes(cut));
    }

    [Fact]
    public void ViewStateCookie_WithLegacyNfoFeatureOption_MovesItIntoTheNfoDriftGroup()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", NfoDriftKind = NfoDriftKind.Unreadable },
            new Movie { Code = "AAA-002", NfoDriftKind = NfoDriftKind.ExternalEdit },
            new Movie { Code = "AAA-003" });

        // 3 = the old "NFO drift: any" Features option (now LegacyNfoConflict).
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Cookie = "javbuddy-movies-view=" + Uri.EscapeDataString("""{"FeatureFilter":[3]}""");
        httpContextAccessor.HttpContext.Returns(httpContext);
        Services.AddSingleton(httpContextAccessor);

        var cut = RenderLoaded();

        Assert.Equal(new[] { "AAA-001", "AAA-002" }, RenderedCodes(cut).OrderBy(c => c));
        Assert.Contains("Filter (4)", cut.Markup);
        Assert.Contains(cut.FindAll("button"), b => b.TextContent.Trim() == "Write Javbuddy metadata to .nfo");
    }

    [Fact]
    public void PendingNavigationState_OverridesPersistedStudioFilterCookie()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", MetaStudio = "Studio A" },
            new Movie { Code = "BBB-002", MetaStudio = "Studio B" });

        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Cookie = "javbuddy-movies-view=" + Uri.EscapeDataString("""{"StudioFilter":["Studio B"]}""");
        httpContextAccessor.HttpContext.Returns(httpContext);
        Services.AddSingleton(httpContextAccessor);

        var filterState = Services.GetRequiredService<MovieFilterNavigationState>();
        Nav.NavigateTo(filterState.SetPendingFilter(studio: "Studio A"));

        var cut = RenderLoaded();

        // The explicit deep link (Studio A) wins over the persisted cookie (Studio B) — a fresh
        // "view movies by this studio" navigation should never be shadowed by a stale selection
        // from a previous session.
        Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut));
    }

    [Theory]
    [InlineData("studio")]
    [InlineData("genre")]
    [InlineData("codePrefix")]
    [InlineData("contentType")]
    public void PendingNavigationState_ClearsEveryOtherFilter_AndSavesTheCleanViewState(string target)
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext())
        {
            AddMovieWithGenres(db, "AAA-001", "Drama");
            AddMovieWithGenres(db, "AAA-002", "Comedy");
            AddMovieWithGenres(db, "BBB-003", "Comedy");
            foreach (var movie in db.Movies)
            {
                movie.MetaStudio = movie.Code.StartsWith("AAA") ? "Studio A" : "Studio B";
                movie.Status = movie.Code == "AAA-001" ? MovieStatus.Missing : MovieStatus.Got;
                movie.ContentType = movie.Code == "AAA-002" ? MovieContentType.Censored : MovieContentType.Uncensored;
            }
            db.SaveChanges();
        }

        // A remembered view that, combined with the clicked filter, would match nothing or the wrong movies.
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Cookie = "javbuddy-movies-view=" + Uri.EscapeDataString(
            """{"Filter":1,"StudioFilter":["Studio B"],"GenreFilter":["Comedy"],"TextFilter":"003","CodePrefixFilter":"BBB","ResolutionFilter":[0],"ContentTypeFilter":[2]}""");
        httpContextAccessor.HttpContext.Returns(httpContext);
        Services.AddSingleton(httpContextAccessor);

        var filterState = Services.GetRequiredService<MovieFilterNavigationState>();
        switch (target)
        {
            case "studio": Nav.NavigateTo(filterState.SetPendingFilter(studio: "Studio A")); break;
            case "genre": Nav.NavigateTo(filterState.SetPendingFilter(genre: "Drama")); break;
            case "contentType": Nav.NavigateTo(filterState.SetPendingContentTypeFilter(MovieContentType.Uncensored)); break;
            default: Nav.NavigateTo(filterState.SetPendingFilter(codePrefix: "AAA")); break;
        }

        var cut = RenderLoaded();

        var expected = target switch
        {
            "genre" => new[] { "AAA-001" },
            "contentType" => new[] { "AAA-001", "BBB-003" },
            _ => new[] { "AAA-001", "AAA-002" },
        };
        Assert.Equal(expected, RenderedCodes(cut).OrderBy(c => c));

        var saved = JSInterop.Invocations.Last(inv => inv.Identifier == "lsJsonCookie.set"
            && inv.Arguments.Any(a => a?.ToString() == "javbuddy-movies-view"));
        using var json = System.Text.Json.JsonDocument.Parse(saved.Arguments[1]!.ToString()!);
        var root = json.RootElement;
        Assert.Equal(System.Text.Json.JsonValueKind.Null, root.GetProperty("Filter").ValueKind);
        Assert.Equal(0, root.GetProperty("ResolutionFilter").GetArrayLength());
        Assert.Equal(target == "studio" ? 1 : 0, root.GetProperty("StudioFilter").GetArrayLength());
        Assert.Equal(target == "genre" ? 1 : 0, root.GetProperty("GenreFilter").GetArrayLength());
        Assert.Equal(target == "codePrefix" ? "AAA" : "", root.GetProperty("TextFilter").GetString());
        // The remembered Decensored filter is replaced by the clicked type, or dropped by the other targets.
        var contentTypes = root.GetProperty("ContentTypeFilter").EnumerateArray().Select(e => e.GetInt32()).ToList();
        Assert.Equal(target == "contentType" ? new List<int> { (int)MovieContentType.Uncensored } : new List<int>(), contentTypes);
    }

    [Fact]
    public void ChangingFilter_WritesViewStateCookie()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "AAA-001", Status = MovieStatus.Missing });

        var cut = RenderLoaded();
        cut.FindAll("button").Single(b => b.TextContent.Contains("Wanted (")).Click();

        Assert.Contains(JSInterop.Invocations, inv => inv.Identifier == "lsJsonCookie.set" && inv.Arguments.Any(a => a?.ToString() == "javbuddy-movies-view"));
    }

    [Fact]
    public void MultiVersionMovie_RendersVersionCountInMetaSubLinesAndStatusCount()
    {
        using var factory = SetUpServices();
        var movie = new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Got,
            FileCount = 2,
            LocalFileSizeBytes = 2_000_000_000,
            MediaWidth = 1920,
            MediaHeight = 1080,
        };
        movie.MovieFiles.Add(new MovieFile
        {
            FileName = "ABC-123.mp4",
            VersionTag = "Original",
            IsPrimary = true,
            FileSizeBytes = 1_000_000_000,
        });
        movie.MovieFiles.Add(new MovieFile
        {
            FileName = "ABC-123-RIFE.mp4",
            VersionTag = "RIFE",
            IsPrimary = false,
            FileSizeBytes = 1_000_000_000,
        });
        factory.Add(movie);

        var cut = RenderLoaded();

        // Check poster card meta line
        var card = cut.Find(".poster-card");
        Assert.Contains("2 versions", card.TextContent);

        // Check status count
        var filesRow = cut.FindAll(".movies-stats-row").First(r => r.TextContent.Contains("Files"));
        Assert.Equal("2", filesRow.QuerySelector("span")!.TextContent.Trim());
    }

    [Fact]
    public void MultipleVersionsFilter_NarrowsTheGridToMoviesWithMoreThanOneFile()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", FileCount = 1 },
            new Movie { Code = "BBB-002", FileCount = 2 },
            new Movie { Code = "CCC-003", FileCount = 3 });

        var cut = RenderLoaded();
        cut.FindAll("button").Single(button => button.TextContent.StartsWith("Filter")).Click();
        cut.FindAll("button").First(button => button.TextContent.StartsWith("Features")).Click();
        cut.FindAll("button").Single(button => button.TextContent.Trim() == "Multiple versions").Click();

        Assert.Equal(new[] { "BBB-002", "CCC-003" }, RenderedCodes(cut).OrderBy(code => code));
        Assert.Contains("Filter (1)", cut.Markup);
    }

    [Fact]
    public void MovieChangeNotifier_NotifyChanged_ReloadsCountsAndWindowInPlace()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "AAA-001", Status = MovieStatus.Missing });

        var cut = RenderLoaded();

        Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut));
        Assert.Contains("All (1)", cut.Markup);
        Assert.Contains("Wanted (1)", cut.Markup);
        Assert.Contains("Got (0)", cut.Markup);

        var spacer = cut.Find(".virtualized-grid-spacer");
        Assert.Equal("1", spacer.GetAttribute("data-total-count"));

        // Add a new Got movie directly to DB, simulating a background import/sync
        factory.Add(new Movie { Code = "BBB-002", Status = MovieStatus.Got });

        // Fire the cross-circuit change notification
        var notifier = Services.GetRequiredService<MovieChangeNotifier>();
        notifier.NotifyChanged();

        // The grid must update in place without manual navigation or scroll
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, cut.FindAll(".poster-card").Count);
            Assert.Equal(new[] { "AAA-001", "BBB-002" }, RenderedCodes(cut).OrderBy(c => c));
            Assert.Contains("All (2)", cut.Markup);
            Assert.Contains("Wanted (1)", cut.Markup);
            Assert.Contains("Got (1)", cut.Markup);

            var updatedSpacer = cut.Find(".virtualized-grid-spacer");
            Assert.Equal("2", updatedSpacer.GetAttribute("data-total-count"));

            var moviesRow = cut.FindAll(".movies-stats-row").First(r => r.TextContent.Contains("Movies"));
            Assert.Equal("2", moviesRow.QuerySelector("span")!.TextContent.Trim());
            var gotRow = cut.FindAll(".movies-stats-row").First(r => r.TextContent.Contains("Got"));
            Assert.Equal("1", gotRow.QuerySelector("span")!.TextContent.Trim());
        });
    }

    [Fact]
    public void FilterChange_RereadsOnlyStatusCounts_NotTheLibraryOptions()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", Status = MovieStatus.Missing },
            new Movie { Code = "BBB-002", Status = MovieStatus.Got });
        var grid = CountGridQueries(factory);

        var cut = RenderLoaded();
        Assert.Equal(1, grid.Calls("GetLibraryOptionsAsync"));
        var statusBefore = grid.Calls("GetStatusCountsAsync");

        cut.FindAll("button").Single(b => b.TextContent.Contains("Wanted (")).Click();

        cut.WaitForAssertion(() => Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut)));
        Assert.Equal(1, grid.Calls("GetLibraryOptionsAsync"));
        Assert.Equal(statusBefore + 1, grid.Calls("GetStatusCountsAsync"));
        Assert.Contains("All (2)", cut.Markup);
    }

    private static string FooterNumber(IRenderedComponent<Movies> cut, string label) =>
        cut.FindAll(".movies-stats-row").Single(r => r.QuerySelector("strong")!.TextContent == label).QuerySelector("span")!.TextContent.Trim();

    private static string[] Footer(IRenderedComponent<Movies> cut) =>
        [.. new[] { "Movies", "Wanted", "Got", "Downloading", "Files", "Total File Size" }.Select(label => FooterNumber(cut, label))];

    private static void AddFooterMovies(TestDbContextFactory factory)
    {
        var wanted = new Movie { Code = "AAA-002", Status = MovieStatus.Missing };
        var other = new Movie { Code = "BBB-001", Status = MovieStatus.Missing };
        factory.AddRange(
            new Movie { Code = "AAA-001", Status = MovieStatus.Got, FileCount = 2, LocalFileSizeBytes = 3L << 30 },
            wanted,
            other,
            new Movie { Code = "BBB-002", Status = MovieStatus.Got, FileCount = 1, LocalFileSizeBytes = 1L << 30 },
            new TorrentDownload { Movie = wanted, MovieCode = "AAA-002", Status = TorrentDownloadStatus.Downloading },
            new TorrentDownload { Movie = other, MovieCode = "BBB-001", Status = TorrentDownloadStatus.Downloading });
    }

    [Fact]
    public async Task Footer_FollowsTheFilterButNotTheStatus_AndReturnsToTheLibraryAfterAReset()
    {
        using var factory = SetUpServices();
        AddFooterMovies(factory);
        var cut = RenderLoaded();
        string[] library = ["4", "2", "2", "2", "3", ByteSizeFormatter.Format(4L << 30)];
        string[] filtered = ["2", "1", "1", "1", "2", ByteSizeFormatter.Format(3L << 30)];
        Assert.Equal(library, Footer(cut));

        await cut.InvokeAsync(() => Nav.NavigateTo("/?q=AAA"));
        cut.WaitForAssertion(() => Assert.Equal(filtered, Footer(cut)));

        cut.FindAll("button").Single(b => b.TextContent.Contains("Wanted (")).Click();
        cut.WaitForAssertion(() => Assert.Equal(new[] { "AAA-002" }, RenderedCodes(cut)));
        Assert.Equal(filtered, Footer(cut));

        await cut.InvokeAsync(() => cut.FindComponent<MovieFilterToolbar>().Instance.OnResetFilters.InvokeAsync());
        cut.WaitForAssertion(() => Assert.Equal(library, Footer(cut)));
    }

    [Fact]
    public async Task Footer_DownloadingFollowsStartedAndFinishedDownloads_WithAFilterOn()
    {
        using var factory = SetUpServices();
        AddFooterMovies(factory);
        var cut = RenderLoaded();
        await cut.InvokeAsync(() => Nav.NavigateTo("/?q=AAA"));
        cut.WaitForAssertion(() => Assert.Equal("1", FooterNumber(cut, "Downloading")));

        using (var db = factory.CreateDbContext())
        {
            foreach (var movie in db.Movies.Where(m => m.Code == "AAA-001" || m.Code == "BBB-002").ToList())
            {
                db.TorrentDownloads.Add(new TorrentDownload { MovieId = movie.Id, MovieCode = movie.Code, Status = TorrentDownloadStatus.Queued });
            }
            db.SaveChanges();
        }
        Services.GetRequiredService<TorrentChangeNotifier>().NotifyChanged();
        cut.WaitForAssertion(() => Assert.Equal("2", FooterNumber(cut, "Downloading")));

        using (var db = factory.CreateDbContext())
        {
            foreach (var download in db.TorrentDownloads.ToList()) download.SortedAt = DateTime.UtcNow;
            db.SaveChanges();
        }
        Services.GetRequiredService<TorrentChangeNotifier>().NotifyChanged();
        cut.WaitForAssertion(() => Assert.Equal("0", FooterNumber(cut, "Downloading")));
    }

    [Theory]
    [InlineData("GetStatusCountsAsync")]
    [InlineData("GetDownloadingCountAsync")]
    public async Task Footer_AFilterChangeDuringALibraryReload_ShowsTheNewFiltersNumbers(string held)
    {
        using var factory = SetUpServices();
        AddFooterMovies(factory);
        var grid = CountGridQueries(factory);
        var cut = RenderLoaded();

        // The reload has read the numbers without the filter, then the filter change waits for its movie count.
        var reload = grid.HoldNext(held);
        Services.GetRequiredService<MovieChangeNotifier>().NotifyChanged();
        await cut.InvokeAsync(() => { });
        var filterChange = grid.HoldNext("CountAsync");
        await cut.InvokeAsync(() => Nav.NavigateTo("/?q=AAA"));
        await cut.InvokeAsync(reload.SetResult);
        await cut.InvokeAsync(filterChange.SetResult);

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(new[] { "AAA-001", "AAA-002" }, RenderedCodes(cut).Order());
            Assert.Equal(["2", "1", "1", "1", "2", ByteSizeFormatter.Format(3L << 30)], Footer(cut));
        });
    }

    [Theory]
    [InlineData("GetStatusCountsAsync")]
    [InlineData("GetDownloadingCountAsync")]
    public async Task Footer_AnOlderReadThatFinishesLast_DoesNotReplaceTheNewerOne(string held)
    {
        using var factory = SetUpServices();
        AddFooterMovies(factory);
        var grid = CountGridQueries(factory);
        var cut = RenderLoaded();
        string[] expected = ["1", "0", "1", "0", "2", ByteSizeFormatter.Format(3L << 30)];

        var older = grid.HoldNext(held);
        await cut.InvokeAsync(() => Nav.NavigateTo("/?q=BBB"));
        await cut.InvokeAsync(() => Nav.NavigateTo("/?q=AAA-001"));
        cut.WaitForAssertion(() => Assert.Equal(expected, Footer(cut)));
        await cut.InvokeAsync(older.SetResult);
        await cut.InvokeAsync(() => { });
        cut.Render();

        Assert.Equal(expected, Footer(cut));
    }

    [Fact]
    public async Task Footer_RestoredFromThePrerenderedState_ShowsItsNumbers()
    {
        using var factory = SetUpServices();
        AddFooterMovies(factory);
        AddBunitPersistentComponentState().Persist(MoviesPersistedState.Key,
            (StaleState(fromCircuit: false) with { DownloadingCount = 5, FilesCount = 7, TotalFileSizeBytes = 2L << 30 }).ToBytes());

        var cut = RenderLoaded();

        Assert.Equal(["61", "61", "0", "5", "7", ByteSizeFormatter.Format(2L << 30)], Footer(cut));
        // The filter lists still load on the thread pool: join that load, as the database can't be closed under it.
        await Services.GetRequiredService<IMovieGridQueryService>().GetLibraryOptionsAsync();
    }

    [Fact]
    public void MovieChangeNotifier_NotifyChanged_ReloadsLibraryOptions()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "AAA-001", MetaStudio = "S1" });
        var grid = CountGridQueries(factory);
        var cut = RenderLoaded();
        Assert.Equal(1, grid.Calls("GetLibraryOptionsAsync"));

        Services.GetRequiredService<MovieChangeNotifier>().NotifyChanged();

        cut.WaitForAssertion(() => Assert.Equal(2, grid.Calls("GetLibraryOptionsAsync")));
    }

    [Fact]
    public void MovieChangeNotifier_Burst_ReadsTheLibraryOptionsOncePerInterval_ButKeepsTheCountsAndWindowFresh()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "AAA-001", MetaStudio = "S1" });
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        Services.AddSingleton<TimeProvider>(time);
        var grid = CountGridQueries(factory);
        var notifier = Services.GetRequiredService<MovieChangeNotifier>();
        var cut = RenderLoaded();
        Assert.Equal(1, grid.Calls("GetLibraryOptionsAsync"));

        // The first notification of a burst reads everything...
        notifier.NotifyChanged();
        cut.WaitForAssertion(() => Assert.Equal(2, grid.Calls("GetLibraryOptionsAsync")));

        // ...the ones right after it only the counts and the window.
        var statusBefore = grid.Calls("GetStatusCountsAsync");
        factory.Add(new Movie { Code = "BBB-002", Status = MovieStatus.Got });
        notifier.NotifyChanged();
        notifier.NotifyChanged();
        cut.WaitForAssertion(() =>
        {
            Assert.True(grid.Calls("GetStatusCountsAsync") > statusBefore);
            Assert.Contains("All (2)", cut.Markup);
        });
        Assert.Equal(2, grid.Calls("GetLibraryOptionsAsync"));

        // Once the interval has passed, the options catch up without another notification.
        time.Advance(TimeSpan.FromSeconds(8));
        cut.WaitForAssertion(() => Assert.Equal(3, grid.Calls("GetLibraryOptionsAsync")));
    }

    /// <summary>Replaces the grid query service with a pass-through that counts calls per method.</summary>
    private CountingGridQueries CountGridQueries(IDbContextFactory<AppDbContext> factory)
    {
        var real = TestServices.MovieGridQueryService(factory);
        var proxy = System.Reflection.DispatchProxy.Create<IMovieGridQueryService, CountingGridQueries>();
        var counting = (CountingGridQueries)(object)proxy;
        counting.Inner = real;
        Services.AddSingleton<IMovieGridQueryService>(proxy);
        return counting;
    }

    public class CountingGridQueries : System.Reflection.DispatchProxy
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> calls = new();
        public IMovieGridQueryService Inner { get; set; } = null!;

        public int Calls(string method) => calls.GetValueOrDefault(method);

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            calls.AddOrUpdate(targetMethod!.Name, 1, (_, n) => n + 1);
            var result = targetMethod.Invoke(Inner, args);
            if (!holds.TryRemove(targetMethod.Name, out var release)) return result;
            return result switch
            {
                Task<int> count => HoldAsync(count, release.Task),
                Task<MovieStatusCounts> counts => HoldAsync(counts, release.Task),
                _ => throw new NotSupportedException(targetMethod.Name),
            };
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource> holds = new();

        /// <summary>The next call of <paramref name="method"/> reads at once, but only returns once the result is set.</summary>
        public TaskCompletionSource HoldNext(string method) => holds[method] = new TaskCompletionSource();

        private static async Task<T> HoldAsync<T>(Task<T> read, Task release)
        {
            var value = await read;
            await release;
            return value;
        }
    }

    [Fact]
    public async Task MovieChangeNotifier_NotifyChanged_WhenScrolled_PreservesScrollWindowOffsetAndUpdatesCounts()
    {
        using var factory = SetUpServices();
        SeedOrderedMovies(factory, 200);
        var cut = RenderLoaded();

        // Scroll down to start offset 30
        await cut.InvokeAsync(() => cut.Instance.SetVisibleRange(30, 60, 6));
        Assert.Equal("M030", RenderedCodes(cut)[0]);

        // Add 10 new movies to the database
        using (var db = factory.CreateDbContext())
        {
            for (var i = 1; i <= 10; i++)
            {
                db.Movies.Add(new Movie { Code = $"NEW-{i:D3}", Status = MovieStatus.Got, CreatedAt = DateTime.UtcNow.AddMinutes(i) });
            }
            db.SaveChanges();
        }

        var notifier = Services.GetRequiredService<MovieChangeNotifier>();
        notifier.NotifyChanged();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("All (210)", cut.Markup);
            var spacer = cut.Find(".virtualized-grid-spacer");
            Assert.Equal("210", spacer.GetAttribute("data-total-count"));
            // Window start must remain at 30 (offset preserved in place, not reset to 0)
            Assert.Equal("30", spacer.GetAttribute("data-window-start"));
        });
    }

    private IR18DevReleaseBrowseService SetUpReleaseBrowsing()
    {
        var browse = Substitute.For<IR18DevReleaseBrowseService>();
        browse.BrowseAsync(default!, default, default, default)
            .ReturnsForAnyArgs(new R18DevReleaseBrowseResult(true, R18DevCatalogAvailability.Ready, Array.Empty<R18DevReleaseRow>()));
        browse.CountAsync(default!, default).ReturnsForAnyArgs(new R18DevCatalogCounts(0, 0, 0, 0));
        browse.GetFilterOptionsAsync(default).ReturnsForAnyArgs(new R18DevCatalogOptions([new R18DevCategoryOption("Creampie", 5)], 2000, 2025));
        Services.AddSingleton(browse);
        Services.AddSingleton(Substitute.For<IMovieAddService>());
        Services.AddSingleton(Substitute.For<IProwlarrClient>());
        Services.AddSingleton<IReleaseSearchService, ReleaseSearchService>();
        Services.AddSingleton(Substitute.For<ITorrentGrabService>());
        return browse;
    }

    private static AngleSharp.Dom.IElement? FindButton(IRenderedComponent<Movies> cut, string text) =>
        cut.FindAll("button").FirstOrDefault(b => b.TextContent.Trim() == text);

    [Fact]
    public void ReleasesToggle_WithoutAnyFilter_IsShownWithLibraryActive()
    {
        using var factory = SetUpServices();

        var cut = RenderLoaded();

        Assert.NotNull(FindButton(cut, "All releases (r18.dev)"));
        Assert.Contains("btn-secondary", FindButton(cut, "In library")!.ClassName);
    }

    [Fact]
    public void AllReleases_WithoutAnyQuery_BrowsesTheWholeCatalog()
    {
        using var factory = SetUpServices();
        var browse = SetUpReleaseBrowsing();
        var cut = RenderLoaded();

        FindButton(cut, "All releases (r18.dev)")!.Click();

        cut.WaitForAssertion(() => browse.Received().BrowseAsync(
            Arg.Is<R18DevCatalogFilter>(f => f.CodePrefix == null && string.IsNullOrEmpty(f.SearchText) && f.Studios.Count == 0 && f.ActiveCount == 0),
            0, null, Arg.Any<CancellationToken>()));
    }

    [Fact]
    public void IncludingAnExcludedStudioInTheReleasesBrowse_ClearsTheExclusion()
    {
        using var factory = SetUpServices();
        // The catalog's own filter options never arrive: this test doesn't use them, and their background
        // re-render of the menu would race the clicks below.
        SetUpReleaseBrowsing().GetFilterOptionsAsync(default).ReturnsForAnyArgs(new TaskCompletionSource<R18DevCatalogOptions>().Task);
        factory.AddRange(new Movie { Code = "AAA-001", MetaStudio = "S1" }, new Movie { Code = "AAA-002", MetaStudio = "S2" });
        var cut = RenderLoaded();
        AngleSharp.Dom.IElement? S1() => cut.FindAll("button.sort-dropdown-subitem").SingleOrDefault(b => b.TextContent.Trim().StartsWith("S1"));
        void OpenStudios()
        {
            if (!cut.FindAll("button").Any(b => b.TextContent.Trim().StartsWith("Studio"))) cut.FindAll("button").First(b => b.TextContent.Trim().StartsWith("Filter")).Click();
            if (S1() is null) cut.FindAll("button").First(b => b.TextContent.Trim().StartsWith("Studio")).Click();
        }

        OpenStudios();
        S1()!.Click();
        S1()!.Click();
        cut.WaitForAssertion(() => Assert.Equal(new[] { "AAA-002" }, RenderedCodes(cut)));
        Assert.Contains("multiselect-excluded", S1()!.ClassList);

        FindButton(cut, "All releases (r18.dev)")!.Click();
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button"), b => b.TextContent.Trim().StartsWith("Hide previously deleted")));
        OpenStudios();
        S1()!.Click();
        cut.WaitForAssertion(() => Assert.Contains("✓", S1()!.TextContent));
        FindButton(cut, "In library")!.Click();

        // Included, not both included and excluded (which matched nothing).
        cut.WaitForAssertion(() => Assert.Equal(new[] { "AAA-001" }, RenderedCodes(cut)));
    }

    [Fact]
    public void AllReleases_TypedSearchText_IsTheR18DevQuery()
    {
        using var factory = SetUpServices();
        var browse = SetUpReleaseBrowsing();
        var cut = RenderLoaded();
        FindButton(cut, "All releases (r18.dev)")!.Click();

        cut.Find("input[placeholder^='Filter by code']").Input("some title");

        cut.WaitForAssertion(() => browse.Received().BrowseAsync(
            Arg.Is<R18DevCatalogFilter>(f => f.CodePrefix == null && f.SearchText == "some title" && f.Studios.Count == 0),
            0, null, Arg.Any<CancellationToken>()));
    }

    [Fact]
    public void AllReleases_PrefixFromNavigation_IsNotAlsoSentAsSearchText()
    {
        using var factory = SetUpServices();
        var browse = SetUpReleaseBrowsing();
        Nav.NavigateTo(Services.GetRequiredService<MovieFilterNavigationState>().SetPendingFilter(codePrefix: "HMN"));
        var cut = RenderLoaded();

        FindButton(cut, "All releases (r18.dev)")!.Click();

        // The prefix badge also fills the search box with "HMN"; sending both would turn the exact
        // prefix match into a looser "contains" one.
        cut.WaitForAssertion(() => browse.Received().BrowseAsync(
            Arg.Is<R18DevCatalogFilter>(f => f.CodePrefix == "HMN" && f.SearchText == null), 0, null, Arg.Any<CancellationToken>()));
        browse.DidNotReceive().BrowseAsync(Arg.Is<R18DevCatalogFilter>(f => f.SearchText == "HMN"), Arg.Any<int>(), Arg.Any<IReadOnlySet<string>?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void AllReleases_ReplacesTheLocalGridWithTheR18DevBrowse_AndInLibraryRestoresIt()
    {
        using var factory = SetUpServices();
        var browse = SetUpReleaseBrowsing();
        Nav.NavigateTo(Services.GetRequiredService<MovieFilterNavigationState>().SetPendingFilter(codePrefix: "HMN"));
        var cut = RenderLoaded();

        FindButton(cut, "All releases (r18.dev)")!.Click();

        cut.WaitForAssertion(() => Assert.Contains("No releases on r18.dev match", cut.Markup));
        Assert.Contains("movies-grid-hidden", cut.Find(".movies-grid").ClassName);
        browse.Received().BrowseAsync(Arg.Is<R18DevCatalogFilter>(f => f.CodePrefix == "HMN" && f.Studios.Count == 0), 0, null, Arg.Any<CancellationToken>());

        FindButton(cut, "In library")!.Click();

        cut.WaitForAssertion(() => Assert.DoesNotContain("No releases on r18.dev match", cut.Markup));
        Assert.DoesNotContain("movies-grid-hidden", cut.Find(".movies-grid").ClassName);
    }

    [Fact]
    public void AllReleases_WithStudioFilter_BrowsesThatStudio()
    {
        using var factory = SetUpServices();
        var browse = SetUpReleaseBrowsing();
        Nav.NavigateTo(Services.GetRequiredService<MovieFilterNavigationState>().SetPendingFilter(studio: "Studio A"));
        var cut = RenderLoaded();

        FindButton(cut, "All releases (r18.dev)")!.Click();

        cut.WaitForAssertion(() => browse.Received().BrowseAsync(
            Arg.Is<R18DevCatalogFilter>(f => f.CodePrefix == null && f.Studios.SequenceEqual(new[] { "Studio A" })), 0, null, Arg.Any<CancellationToken>()));
    }

    [Fact]
    public void AllReleases_HidesTheLocalOnlyToolbarControls()
    {
        using var factory = SetUpServices();
        SetUpReleaseBrowsing();
        Nav.NavigateTo(Services.GetRequiredService<MovieFilterNavigationState>().SetPendingFilter(codePrefix: "HMN"));
        var cut = RenderLoaded();
        Assert.Contains("All (", cut.Markup);

        FindButton(cut, "All releases (r18.dev)")!.Click();

        cut.WaitForAssertion(() => Assert.DoesNotContain("Wanted (", cut.Find(".d-flex.flex-wrap").TextContent));
        Assert.DoesNotContain("Sort:", cut.Markup);
    }

    [Fact]
    public void ResettingFilters_WhileBrowsingAllReleases_StaysInBrowseModeWithNoQuery()
    {
        using var factory = SetUpServices();
        var browse = SetUpReleaseBrowsing();
        Nav.NavigateTo(Services.GetRequiredService<MovieFilterNavigationState>().SetPendingFilter(codePrefix: "HMN"));
        var cut = RenderLoaded();
        FindButton(cut, "All releases (r18.dev)")!.Click();
        cut.WaitForAssertion(() => Assert.Contains("No releases on r18.dev match", cut.Markup));

        cut.Find("button[title='Reset all filters']").Click();

        // The view mode is the user's explicit choice, not a filter, so a reset doesn't undo it.
        cut.WaitForAssertion(() => browse.Received().BrowseAsync(
            Arg.Is<R18DevCatalogFilter>(f => f.CodePrefix == null && string.IsNullOrEmpty(f.SearchText)), 0, null, Arg.Any<CancellationToken>()));
        Assert.Contains("movies-grid-hidden", cut.Find(".movies-grid").ClassName);
    }

    [Fact]
    public void AllReleases_GenreFromTheFilterMenu_IsSentToTheBrowse_AndResetClearsIt()
    {
        using var factory = SetUpServices();
        var browse = SetUpReleaseBrowsing();
        var cut = RenderLoaded();
        FindButton(cut, "All releases (r18.dev)")!.Click();
        cut.WaitForAssertion(() => Assert.Contains("No releases on r18.dev match", cut.Markup));

        cut.FindAll("button").First(b => b.TextContent.Trim().StartsWith("Filter")).Click();
        // The catalog's genre options load after the page renders, so the group isn't in the menu straight away.
        // Labelled apart from the library's own Genre filter.
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button"), b => b.TextContent.Trim().StartsWith("Genre (r18.dev)")));
        cut.FindAll("button").First(b => b.TextContent.Trim().StartsWith("Genre (r18.dev)")).Click();
        // A click returns before the menu has re-rendered when another render is still running.
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button"), b => b.TextContent.Trim() == "Creampie"));
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Creampie").Click();

        cut.WaitForAssertion(() => browse.Received().BrowseAsync(
            Arg.Is<R18DevCatalogFilter>(f => f.Genres.SequenceEqual(new[] { "Creampie" })), 0, null, Arg.Any<CancellationToken>()));
        // The genre plus "Hide previously deleted", which is on by default.
        cut.WaitForAssertion(() => Assert.Contains("Filter (2)", cut.Markup));
        browse.ClearReceivedCalls();

        cut.Find("button[title='Reset all filters']").Click();

        cut.WaitForAssertion(() => browse.Received().BrowseAsync(
            Arg.Is<R18DevCatalogFilter>(f => f.Genres.Count == 0), 0, null, Arg.Any<CancellationToken>()));
    }

    [Fact]
    public void CatalogNavigationTarget_OpensTheBrowseNarrowedToThatSeries()
    {
        using var factory = SetUpServices();
        var browse = SetUpReleaseBrowsing();
        var series = new R18DevCatalogRef(20, "Series A");
        Nav.NavigateTo(Services.GetRequiredService<MovieFilterNavigationState>().SetPendingCatalogFilter(series: series));

        var cut = RenderLoaded();

        cut.WaitForAssertion(() => browse.Received().BrowseAsync(
            Arg.Is<R18DevCatalogFilter>(f => f.Series == series && f.Label == null), 0, null, Arg.Any<CancellationToken>()));
        // The browse is asked for before the render that shows it, so wait for that render too.
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("btn-secondary", FindButton(cut, "All releases (r18.dev)")!.ClassName);
            Assert.Contains("Series: Series A", cut.Markup);
        });
    }

    private void SetViewStateCookie(string json)
    {
        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Cookie = "javbuddy-movies-view=" + Uri.EscapeDataString(json);
        httpContextAccessor.HttpContext.Returns(httpContext);
        Services.AddSingleton(httpContextAccessor);
    }

    private List<string> LastSavedViewState() =>
        JSInterop.Invocations.Last(inv => inv.Identifier == "lsJsonCookie.set").Arguments.Select(a => a?.ToString() ?? "").ToList();

    [Fact]
    public void ViewStateCookie_WithAllReleases_ReopensTheCatalogWithItsFilters()
    {
        using var factory = SetUpServices();
        var browse = SetUpReleaseBrowsing();
        SetViewStateCookie("""{"BrowseReleases":true,"CatalogFilter":{"Genres":["Creampie"],"Status":1,"Series":{"Id":20,"Name":"Series A"}}}""");

        var cut = RenderLoaded();

        cut.WaitForAssertion(() => browse.Received().BrowseAsync(
            Arg.Is<R18DevCatalogFilter>(f => f.Genres.SequenceEqual(new[] { "Creampie" }) && f.Status == R18DevCatalogStatus.Untracked
                && f.Series == new R18DevCatalogRef(20, "Series A") && f.HidePreviouslyDeleted),
            0, null, Arg.Any<CancellationToken>()));
        Assert.Contains("btn-secondary", FindButton(cut, "All releases (r18.dev)")!.ClassName);
        Assert.Contains("movies-grid-hidden", cut.Find(".movies-grid").ClassName);
    }

    [Fact]
    public void AllReleasesAndItsFilters_AreSavedInTheViewStateCookie_AndInLibraryClearsTheMode()
    {
        using var factory = SetUpServices();
        SetUpReleaseBrowsing();
        var cut = RenderLoaded();

        FindButton(cut, "All releases (r18.dev)")!.Click();
        cut.WaitForAssertion(() => Assert.Contains(LastSavedViewState(), a => a.Contains("\"BrowseReleases\":true", StringComparison.Ordinal)));

        cut.FindAll("button").First(b => b.TextContent.Trim().StartsWith("Filter")).Click();
        // The catalog's genre options load after the page renders, so the group isn't in the menu straight away.
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button"), b => b.TextContent.Trim().StartsWith("Genre (r18.dev)")));
        cut.FindAll("button").First(b => b.TextContent.Trim().StartsWith("Genre (r18.dev)")).Click();
        // A click returns before the menu has re-rendered when another render is still running.
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button"), b => b.TextContent.Trim() == "Creampie"));
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Creampie").Click();
        cut.WaitForAssertion(() => Assert.Contains(LastSavedViewState(), a => a.Contains("\"Genres\":[\"Creampie\"]", StringComparison.Ordinal)));

        FindButton(cut, "In library")!.Click();
        cut.WaitForAssertion(() => Assert.Contains(LastSavedViewState(), a => a.Contains("\"BrowseReleases\":false", StringComparison.Ordinal)));
    }

    [Fact]
    public void StudioNavigationTarget_WithAllReleasesSaved_ShowsTheLibrary()
    {
        using var factory = SetUpServices();
        SetUpReleaseBrowsing();
        SetViewStateCookie("""{"BrowseReleases":true}""");
        Nav.NavigateTo(Services.GetRequiredService<MovieFilterNavigationState>().SetPendingFilter(studio: "Studio A"));

        var cut = RenderLoaded();

        cut.WaitForAssertion(() => Assert.Contains("btn-secondary", FindButton(cut, "In library")?.ClassName ?? ""));
        Assert.DoesNotContain("movies-grid-hidden", cut.Find(".movies-grid").ClassName);
    }
}
