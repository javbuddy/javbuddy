using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Components.Shared;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.Tasks;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages;

public class MissingTests : InteractiveBunitContext
{
    private TestDbContextFactory SetUpServices()
    {
        var factory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        Services.AddSingleton<IMovieGridQueryService>(TestServices.MovieGridQueryService(factory));
        var prowlarr = Substitute.For<IProwlarrClient>();
        prowlarr.SearchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new ProwlarrSearchResult(true, [], null));
        Services.AddSingleton(prowlarr);
        Services.AddSingleton<IReleaseSearchService, ReleaseSearchService>();
        Services.AddSingleton(Substitute.For<ITorrentGrabService>());
        Services.AddSingleton(Substitute.For<IMovieAddService>());
        JSInterop.Mode = JSRuntimeMode.Loose;
        return factory;
    }

    [Fact]
    public void SortDescendingByDefault_ShowsNewestReleaseFirst()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", Status = MovieStatus.Missing, MetaReleaseDate = new DateTime(2020, 1, 1) },
            new Movie { Code = "AAA-002", Status = MovieStatus.Missing, MetaReleaseDate = new DateTime(2023, 1, 1) });

        var cut = Render<Missing>();

        var codes = Codes(cut);
        Assert.Equal(new[] { "AAA-002", "AAA-001" }, codes);
    }

    [Fact]
    public void ViewStateCookie_RestoresAscendingSortOnFreshLoad()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "AAA-001", Status = MovieStatus.Missing, MetaReleaseDate = new DateTime(2020, 1, 1) },
            new Movie { Code = "AAA-002", Status = MovieStatus.Missing, MetaReleaseDate = new DateTime(2023, 1, 1) });

        var httpContextAccessor = Substitute.For<IHttpContextAccessor>();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Cookie = "javbuddy-missing-view=" + Uri.EscapeDataString("""{"SortDescending":false}""");
        httpContextAccessor.HttpContext.Returns(httpContext);
        Services.AddSingleton(httpContextAccessor);

        var cut = Render<Missing>();

        var codes = Codes(cut);
        Assert.Equal(new[] { "AAA-001", "AAA-002" }, codes);
    }

    [Fact]
    public void UntilTheFirstWindowLoads_ShowsTheHeaderOverEmptyRows_NotNothingMissing()
    {
        using var factory = SetUpServices();
        var pending = new TaskCompletionSource<MissingMoviesPage>();
        var query = Substitute.For<IMovieGridQueryService>();
        query.GetMissingPageAsync(Arg.Any<bool>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(pending.Task);
        Services.AddSingleton(query);

        var cut = Render<Missing>();

        Assert.DoesNotContain("missing-table-hidden", cut.Find(".missing-table").ClassName);
        Assert.NotNull(cut.Find(".missing-header"));
        Assert.NotEmpty(cut.FindAll(".missing-table [aria-busy] .missing-row .skeleton"));
        Assert.DoesNotContain("No wanted movies", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);

        pending.SetResult(new MissingMoviesPage([new Movie { Id = 1, Code = "AAA-001", Status = MovieStatus.Missing }], 1));

        cut.WaitForAssertion(() => Assert.Equal(new[] { "AAA-001" }, Codes(cut)));
        Assert.Empty(cut.FindAll("[aria-busy]"));
    }

    private static List<string> Codes(IRenderedComponent<Missing> cut) =>
        cut.FindAll(".missing-row-item > .missing-code").Select(e => e.TextContent).ToList();

    private static void AddDatedMissingMovies(TestDbContextFactory factory, int count)
    {
        using var db = factory.CreateDbContext();
        for (var i = 1; i <= count; i++)
        {
            db.Movies.Add(new Movie { Code = $"MIS-{i:000}", Status = MovieStatus.Missing, MetaReleaseDate = new DateTime(2000, 1, 1).AddDays(i) });
        }
        db.SaveChanges();
    }

    [Fact]
    public void LongList_RendersOnlyTheFirstWindow_WithTheTotalForTheSpacers()
    {
        using var factory = SetUpServices();
        AddDatedMissingMovies(factory, 120);

        var cut = Render<Missing>();

        var codes = Codes(cut);
        Assert.Equal(48, codes.Count);
        Assert.Equal("MIS-120", codes[0]);
        Assert.Equal("120", cut.Find(".virtualized-grid-spacer").GetAttribute("data-total-count"));
        Assert.Equal("0", cut.Find(".virtualized-grid-spacer").GetAttribute("data-window-start"));
    }

    [Fact]
    public async Task ScrollingToTheEnd_LoadsTheLastWindow_SoEveryMovieStaysReachable()
    {
        using var factory = SetUpServices();
        AddDatedMissingMovies(factory, 120);
        var cut = Render<Missing>();

        await cut.InvokeAsync(() => cut.FindComponent<VirtualizedGrid>().Instance.SetVisibleRange(100, 40, 1));

        cut.WaitForAssertion(() =>
        {
            var codes = Codes(cut);
            Assert.Equal(20, codes.Count);
            Assert.Equal("MIS-020", codes[0]);
            Assert.Equal("MIS-001", codes[^1]);
            Assert.Equal("100", cut.Find(".virtualized-grid-spacer").GetAttribute("data-window-start"));
        });
    }

    [Fact]
    public async Task TogglingSort_ReloadsFromTheTopInTheOtherOrder()
    {
        using var factory = SetUpServices();
        AddDatedMissingMovies(factory, 120);
        var cut = Render<Missing>();
        await cut.InvokeAsync(() => cut.FindComponent<VirtualizedGrid>().Instance.SetVisibleRange(100, 40, 1));

        cut.Find(".missing-sortable").Click();

        cut.WaitForAssertion(() =>
        {
            var codes = Codes(cut);
            Assert.Equal("MIS-001", codes[0]);
            Assert.Equal("0", cut.Find(".virtualized-grid-spacer").GetAttribute("data-window-start"));
        });
    }

    private static string SortLabel(IRenderedComponent<Missing> cut) => cut.Find(".missing-sortable").GetAttribute("aria-label")!;

    private int SavedCookies => JSInterop.Invocations.Count(i => i.Identifier == "lsJsonCookie.set");

    [Fact]
    public async Task TogglingSort_WhenTheLoadThrows_ShowsTheError_AndKeepsTheOldOrder_UntilAnotherTryWorks()
    {
        using var factory = SetUpServices();
        var query = Substitute.For<IMovieGridQueryService>();
        query.GetMissingPageAsync(Arg.Is(true), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new MissingMoviesPage([new Movie { Id = 1, Code = "NEW-001", Status = MovieStatus.Missing }], 200));
        query.GetMissingPageAsync(Arg.Is(false), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new InvalidOperationException("database is locked"));
        Services.AddSingleton(query);
        var cut = Render<Missing>();

        await cut.Find(".missing-sortable").ClickAsync();

        Assert.Equal("Could not sort the movies: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.Equal(["NEW-001"], Codes(cut));
        Assert.Equal("Release Date, newest first", SortLabel(cut));
        Assert.Equal("▼", cut.Find(".missing-sort-arrow").TextContent);
        Assert.Equal(0, SavedCookies);

        // Scrolling still loads the order the header shows.
        query.ClearReceivedCalls();
        await cut.InvokeAsync(() => cut.FindComponent<VirtualizedGrid>().Instance.SetVisibleRange(100, 40, 1));
        await query.Received(1).GetMissingPageAsync(Arg.Is(true), Arg.Is(100), Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());

        // The second click asks for the order that failed again.
        query.GetMissingPageAsync(Arg.Is(false), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new MissingMoviesPage([new Movie { Id = 2, Code = "OLD-001", Status = MovieStatus.Missing }], 200));
        await cut.Find(".missing-sortable").ClickAsync();

        Assert.Empty(cut.FindAll(".alert-danger"));
        Assert.Equal(["OLD-001"], Codes(cut));
        Assert.Equal("Release Date, oldest first", SortLabel(cut));
        Assert.Equal("▲", cut.Find(".missing-sort-arrow").TextContent);
        Assert.Equal(1, SavedCookies);
    }

    [Fact]
    public async Task WindowStillLoadingWhenTheSortChanges_IsDropped()
    {
        using var factory = SetUpServices();
        var scrolled = new TaskCompletionSource<MissingMoviesPage>();
        var query = Substitute.For<IMovieGridQueryService>();
        query.GetMissingPageAsync(Arg.Is(true), Arg.Is(0), Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new MissingMoviesPage([new Movie { Id = 1, Code = "NEW-001", Status = MovieStatus.Missing }], 200));
        query.GetMissingPageAsync(Arg.Is(true), Arg.Is(100), Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<CancellationToken>()).Returns(scrolled.Task);
        query.GetMissingPageAsync(Arg.Is(false), Arg.Is(0), Arg.Any<int>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new MissingMoviesPage([new Movie { Id = 2, Code = "OLD-001", Status = MovieStatus.Missing }], 200));
        Services.AddSingleton(query);
        var cut = Render<Missing>();
        var scroll = cut.InvokeAsync(() => cut.FindComponent<VirtualizedGrid>().Instance.SetVisibleRange(100, 40, 1));

        await cut.Find(".missing-sortable").ClickAsync();
        scrolled.SetResult(new MissingMoviesPage([new Movie { Id = 3, Code = "NEW-101", Status = MovieStatus.Missing }], 200));
        await scroll;

        Assert.Equal(["OLD-001"], Codes(cut));
    }

    [Fact]
    public void NoMissingMovies_ShowsTheEmptyMessage()
    {
        using var factory = SetUpServices();

        var cut = Render<Missing>();

        Assert.Contains("No wanted movies", cut.Markup);
        Assert.Empty(Codes(cut));
    }

    [Fact]
    public void SearchButton_OpensTheSearchModalForThatMovie()
    {
        using var factory = SetUpServices();
        AddDatedMissingMovies(factory, 3);
        var cut = Render<Missing>();

        cut.FindAll(".missing-row-item .missing-icon-btn")[0].Click();

        var modal = cut.FindComponent<ProwlarrSearchModal>();
        Assert.True(modal.Instance.Show);
        Assert.Equal("MIS-003", modal.Instance.Movie?.Code);
    }

    [Fact]
    public void TogglingSort_WritesViewStateCookie()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "AAA-001", Status = MovieStatus.Missing });

        var cut = Render<Missing>();
        cut.Find(".missing-sortable").Click();

        cut.WaitForAssertion(
            () => Assert.Contains(JSInterop.Invocations, inv => inv.Identifier == "lsJsonCookie.set" && inv.Arguments.Any(a => a?.ToString() == "javbuddy-missing-view")));
    }

    [Fact]
    public void TogglingSort_WhenCircuitDisconnected_DoesNotThrow()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "AAA-001", Status = MovieStatus.Missing });
        JSInterop.SetupVoid("lsJsonCookie.set", _ => true).SetException(new JSDisconnectedException("Circuit disconnected."));

        var cut = Render<Missing>();
        cut.Find(".missing-sortable").Click();

        cut.WaitForAssertion(
            () => Assert.Contains(JSInterop.Invocations, inv => inv.Identifier == "lsJsonCookie.set"));
    }

    [Fact]
    public void ThePrerender_HandsOverTheFirstWindow()
    {
        Interactive = false;
        using var factory = SetUpServices();
        AddDatedMissingMovies(factory, 120);

        var cut = Render<Missing>();

        var handedOver = CompressedJson.FromBytes<Missing.MissingFirstScreen>(cut.Instance.PrerenderedFirstScreen!)!;
        Assert.True(handedOver.SortDescending);
        Assert.Equal((120, 48), (handedOver.Page.TotalCount, handedOver.Page.Movies.Count));
        Assert.Equal(("MIS-120", new DateTime(2000, 1, 1).AddDays(120)), (handedOver.Page.Movies[0].Code, handedOver.Page.Movies[0].MetaReleaseDate));
    }

    [Fact]
    public void TheWindowHandedOverByThePrerender_ShowsAtOnce_WithoutLoadingItAgain()
    {
        using var factory = SetUpServices();
        var query = Substitute.For<IMovieGridQueryService>();
        Services.AddSingleton(query);
        // bUnit doesn't supply [PersistentState] values, so the component starts with them.
        ComponentFactories.Add(() => new Missing
        {
            PrerenderedFirstScreen = CompressedJson.ToBytes(new Missing.MissingFirstScreen(
                false, new([new Movie { Id = 1, Code = "AAA-001", Status = MovieStatus.Missing, MetaStudio = "Studio" }], 120))),
        });

        var cut = Render<Missing>();

        Assert.Equal(["AAA-001"], Codes(cut));
        Assert.Equal("120", cut.Find(".virtualized-grid-spacer").GetAttribute("data-total-count"));
        Assert.Contains("oldest first", cut.Find(".missing-sortable").GetAttribute("aria-label"));
        Assert.Empty(cut.FindAll(".skeleton"));
        Assert.Empty(query.ReceivedCalls());
    }

    private WantedReleaseService SearchForWantedMoviesOn(TestDbContextFactory factory)
    {
        var wanted = TestServices.WantedReleaseService(factory, notifier: Services.BuildServiceProvider().GetRequiredService<WantedReleaseNotifier>());
        Services.AddSingleton<IWantedReleaseService>(wanted);
        return wanted;
    }

    private static List<string> AvailableTexts(IRenderedComponent<Missing> cut) =>
        cut.FindAll(".missing-row-item .missing-available").Select(e => string.Join(' ', e.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).ToList();

    [Fact]
    public void WhileTheSearchForWantedMoviesIsOff_HasNoAvailableColumnOrFilter()
    {
        using var factory = SetUpServices();
        AddDatedMissingMovies(factory, 2);

        var cut = Render<Missing>();

        Assert.Empty(cut.FindAll(".missing-available, .missing-filter"));
        Assert.DoesNotContain("Available", cut.Markup);
    }

    [Fact]
    public async Task SearchAll_SaysHowManyMovies_AndStartsOnlyWhenConfirmed()
    {
        using var factory = SetUpServices();
        AddDatedMissingMovies(factory, 3);
        SearchForWantedMoviesOn(factory);
        var cut = Render<Missing>();

        await cut.Find(".missing-search-all").ClickAsync();
        var dialog = cut.Find(".modal-shell-panel").TextContent;
        Assert.Contains("3 movies", dialog);

        await cut.FindAll(".modal-shell-footer button")[0].ClickAsync();
        Assert.Empty(cut.FindAll(".modal-shell-panel"));
        Assert.False(cut.Find(".missing-search-all").HasAttribute("disabled"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SearchAll_Confirmed_StartsARun_UnlessOneIsGoing(bool going)
    {
        using var factory = SetUpServices();
        AddDatedMissingMovies(factory, 1);
        var wanted = SearchForWantedMoviesOn(factory);
        var search = new WantedReleaseSearchTask(factory, Substitute.For<IProwlarrClient>(), Substitute.For<IReleaseSearchService>(), wanted,
            TestServices.WantedReleaseOptionsCache(factory), TimeProvider.System);
        Services.AddSingleton<IScheduledTask>(search);
        var cut = Render<Missing>();
        await cut.Find(".missing-search-all").ClickAsync();
        // Started after the dialog opened, such as by the schedule.
        if (going) Services.GetRequiredService<ScheduledTaskRunTracker>().TryBegin(WantedReleaseSearchTask.TaskName);

        await cut.Find("#missing-search-all-confirm").ClickAsync();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".modal-shell-panel")));
        Assert.Equal(going, cut.Markup.Contains("being searched already", StringComparison.Ordinal));
        if (!going) cut.WaitForAssertion(() => Assert.True(search.All));
        else Assert.False(search.All);
    }

    [Fact]
    public async Task SearchAll_WithNothingToSearch_SaysSo()
    {
        using var factory = SetUpServices();
        AddDatedMissingMovies(factory, 1);
        await SearchForWantedMoviesOn(factory).RecordSearchAsync("MIS-001", []);
        var cut = Render<Missing>();

        await cut.Find(".missing-search-all").ClickAsync();

        Assert.Contains("nothing to search", cut.Find(".modal-shell-panel").TextContent);
        Assert.Empty(cut.FindAll("#missing-search-all-confirm"));
    }

    [Fact]
    public void WhileARunIsGoing_SearchAllIsDisabled_UntilItEnds()
    {
        using var factory = SetUpServices();
        AddDatedMissingMovies(factory, 1);
        SearchForWantedMoviesOn(factory);
        var cut = Render<Missing>();
        var tracker = Services.GetRequiredService<ScheduledTaskRunTracker>();

        tracker.TryBegin(WantedReleaseSearchTask.TaskName);
        Services.GetRequiredService<ScheduledTaskChangeNotifier>().NotifyChanged();
        cut.WaitForAssertion(() => Assert.True(cut.Find(".missing-search-all").HasAttribute("disabled")));

        tracker.Release(WantedReleaseSearchTask.TaskName);
        cut.WaitForAssertion(() => Assert.False(cut.Find(".missing-search-all").HasAttribute("disabled")));
    }

    [Fact]
    public async Task ShowsWhatIsAvailable_AndFiltersByIt()
    {
        using var factory = SetUpServices();
        AddDatedMissingMovies(factory, 3);
        var wanted = SearchForWantedMoviesOn(factory);
        await wanted.RecordSearchAsync("MIS-002", [new() { Title = "MIS-002", Seeders = 4 }]);
        await wanted.RecordSearchAsync("MIS-001", []);

        var cut = Render<Missing>();

        Assert.Equal(["Not searched yet", "New 1 release, 4 seeds", "None, searched just now"], AvailableTexts(cut));
        Assert.Equal(["All (3)", "Available (1)"], cut.FindAll(".missing-filter .btn-group button").Select(b => b.TextContent.Trim()));

        await cut.FindAll(".missing-filter .btn-group button")[1].ClickAsync();
        cut.WaitForAssertion(() => Assert.Equal(["MIS-002"], Codes(cut)));

        await cut.FindAll(".missing-filter .btn-group button")[0].ClickAsync();
        cut.WaitForAssertion(() => Assert.Equal(3, Codes(cut).Count));
    }

    [Fact]
    public async Task TheAvailableFilter_WithNothingAvailable_SaysSo_AndKeepsTheWayBack()
    {
        using var factory = SetUpServices();
        AddDatedMissingMovies(factory, 1);
        SearchForWantedMoviesOn(factory);
        var cut = Render<Missing>();

        await cut.FindAll(".missing-filter .btn-group button")[1].ClickAsync();

        cut.WaitForAssertion(() => Assert.Contains("None of your wanted movies has a release right now.", cut.Markup));
        Assert.DoesNotContain("No wanted movies", cut.Markup);
        Assert.Equal(2, cut.FindAll(".missing-filter .btn-group button").Count);
    }

    [Fact]
    public async Task AReleaseFoundElsewhere_ShowsWithoutAReload()
    {
        using var factory = SetUpServices();
        AddDatedMissingMovies(factory, 1);
        var wanted = SearchForWantedMoviesOn(factory);
        var cut = Render<Missing>();
        Assert.Equal(["Not searched yet"], AvailableTexts(cut));

        await wanted.RecordSearchAsync("MIS-001", [new() { Title = "MIS-001", Seeders = 4 }]);

        cut.WaitForAssertion(() => Assert.Equal(["New 1 release, 4 seeds"], AvailableTexts(cut)));
    }

    [Fact]
    public async Task TurningTheSearchOffElsewhere_TakesTheFilterAway_AndShowsEveryMovie()
    {
        using var factory = SetUpServices();
        AddDatedMissingMovies(factory, 2);
        var on = SearchForWantedMoviesOn(factory);
        await on.RecordSearchAsync("MIS-001", [new() { Title = "MIS-001", Seeders = 4 }]);
        var enabled = true;
        var wanted = Substitute.For<IWantedReleaseService>();
        wanted.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(_ => enabled);
        wanted.GetOverviewAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns(call => enabled ? on.GetOverviewAsync(call.Arg<IReadOnlyCollection<int>>()) : Task.FromResult<WantedReleaseOverview?>(null));
        Services.AddSingleton(wanted);
        var cut = Render<Missing>();
        await cut.FindAll(".missing-filter .btn-group button")[1].ClickAsync();
        cut.WaitForAssertion(() => Assert.Equal(["MIS-001"], Codes(cut)));

        enabled = false;
        Services.GetRequiredService<WantedReleaseNotifier>().NotifyChanged();

        cut.WaitForAssertion(() => Assert.Equal(2, Codes(cut).Count));
        Assert.Empty(cut.FindAll(".missing-available, .missing-filter"));
    }
}
