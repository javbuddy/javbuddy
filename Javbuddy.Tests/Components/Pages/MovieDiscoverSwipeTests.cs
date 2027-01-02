using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Components.Pages.MovieDiscoverSections;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Movies;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>Discover's swipe view on its page: what it shows, when it saves, and what the page does with a failure.</summary>
public class MovieDiscoverSwipeTests : BunitContext
{
    private const string LongTitle = "The Long Winter Journey Through Every Small Harbor Town on the Northern Coast, Extended Edition with Two Different Endings";

    private readonly IMovieDiscoveryService discovery = Substitute.For<IMovieDiscoveryService>();

    public MovieDiscoverSwipeTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var settings = Substitute.For<IDiscoverySettingsService>();
        settings.IsAnyEnabledAsync(Arg.Any<CancellationToken>()).Returns(true);
        Services.AddSingleton(settings);
        Services.AddSingleton(discovery);
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton<ScheduledTaskChangeNotifier>();
        Services.AddSingleton<TaskActivityTracker>();
        Services.AddSingleton<DatabaseMaintenanceGate>();
        Services.AddSingleton<BackgroundJobRunner>();
        Services.AddSingleton<MovieDiscoveryLauncher>();
        Services.AddSingleton<DiscoverDecisionSaver>();
        discovery.IsUndecidedAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(true);
        discovery.AddCandidateAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(call =>
            new MovieAddOutcome(new MovieAddResult(new Movie { Code = $"SIVR-{call.Arg<int>()}" }, true, null), null));
    }

    private static DiscoveredMovieCandidateView View(int id, string title = "Title", params DiscoveredMovieActress[] cast) => new(new DiscoveredMovieCandidate
    {
        Id = id,
        Code = $"SIVR-{id}",
        Title = title,
        Studio = "S1 NO.1 STYLE",
        SourceName = "S1",
        ReleaseDate = new DateTime(2026, 12, 28).AddDays(-id),
    }, cast);

    private void Found(params DiscoveredMovieCandidateView[] views) =>
        discovery.GetCandidateSectionsAsync(Arg.Any<CancellationToken>()).Returns([new DiscoveredStudioSection("S1", "S1 NO.1 STYLE", null, views)]);

    private async Task<IRenderedComponent<MovieDiscover>> RenderSwipingAsync()
    {
        var cut = Render<MovieDiscover>();
        await cut.InvokeAsync(() => cut.FindAll(".discover-view-toggle button").Single(b => b.TextContent.Trim() == "Swipe").Click());
        return cut;
    }

    private static Task PressAsync(IRenderedComponent<MovieDiscover> cut, string move) =>
        cut.InvokeAsync(() => cut.Find($".deck-actions [data-deck-move={move}]").Click());

    private static string Current(IRenderedComponent<MovieDiscover> cut) => cut.Find(".deck-details-code").TextContent;

    [Fact]
    public async Task PickingSwipe_ShowsOneRelease_AndIsRemembered()
    {
        Found(View(1), View(2), View(3), View(4));

        var cut = await RenderSwipingAsync();

        Assert.Equal("SIVR-1", Current(cut));
        Assert.Equal("4 left", cut.Find(".deck-left").TextContent);
        // The others are there for their covers.
        Assert.Equal(4, cut.FindAll(".deck-card").Count);
        Assert.Empty(cut.FindAll(".discover-studio-section"));
        Assert.Contains("\"View\":1", (string)JSInterop.Invocations["lsJsonCookie.set"].Last().Arguments[1]!);
    }

    [Fact]
    public async Task ADecision_IsSavedWithTheNextOne()
    {
        Found(View(1), View(2), View(3));
        var cut = await RenderSwipingAsync();

        await PressAsync(cut, "Add");
        Assert.Equal("SIVR-2", Current(cut));
        await discovery.DidNotReceive().AddCandidateAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());

        await PressAsync(cut, "Dismiss");

        cut.WaitForAssertion(() => discovery.Received(1).AddCandidateAsync(1, Arg.Any<CancellationToken>()));
        await discovery.DidNotReceive().DismissCandidateAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task UndoLast_SavesNothing_AndBringsTheCardBack()
    {
        Found(View(1), View(2));
        var cut = await RenderSwipingAsync();
        await PressAsync(cut, "Dismiss");

        await cut.InvokeAsync(() => cut.Find(".deck-bar .deck-undo").Click());
        Assert.Equal("SIVR-1", Current(cut));
        Assert.True(cut.Find(".deck-bar .deck-undo").HasAttribute("disabled"));

        await DisposeComponentsAsync();
        // Saves run one after the other, so one of release 1 would be through before this.
        await Services.GetRequiredService<DiscoverDecisionSaver>().DismissAsync(99).WaitAsync(TimeSpan.FromSeconds(10));
        await discovery.DidNotReceive().DismissCandidateAsync(1, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LeavingThePage_SavesTheHeldDecision()
    {
        Found(View(1), View(2));
        var saved = new TaskCompletionSource();
        discovery.DismissCandidateAsync(1, Arg.Any<CancellationToken>()).Returns(_ => { saved.SetResult(); return Task.CompletedTask; });
        var cut = await RenderSwipingAsync();
        await PressAsync(cut, "Dismiss");

        await DisposeComponentsAsync();

        await saved.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task AShutdownWithThePageOpen_SavesTheHeldDismissal_UnlessItWasUndone()
    {
        Found(View(1), View(2), View(3));
        var cut = await RenderSwipingAsync();
        var saver = Services.GetRequiredService<DiscoverDecisionSaver>();

        await PressAsync(cut, "Dismiss");
        await cut.InvokeAsync(() => cut.Find(".deck-bar .deck-undo").Click());
        await saver.StopAsync(CancellationToken.None);
        await discovery.DidNotReceive().DismissCandidateAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());

        await PressAsync(cut, "Dismiss");
        await saver.StopAsync(CancellationToken.None);
        await discovery.Received(1).DismissCandidateAsync(1, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task BackToTheGrid_SavesTheHeldDecision_AndLeavesItOut()
    {
        Found(View(1), View(2));
        var cut = await RenderSwipingAsync();
        await PressAsync(cut, "Add");

        await cut.InvokeAsync(() => cut.Find("[aria-label='Show as grid']").Click());

        cut.WaitForAssertion(() => discovery.Received(1).AddCandidateAsync(1, Arg.Any<CancellationToken>()));
        Assert.Equal("SIVR-2", cut.Find("article.discover-candidate-card .discover-candidate-code").TextContent);
        cut.WaitForAssertion(() => Assert.Contains("SIVR-1", cut.Find(".discover-result-list").TextContent));
    }

    [Fact]
    public async Task AnAddedRelease_IsLinkedByTheCodeTheMovieIsStoredWith()
    {
        Found(View(1), View(2));
        discovery.AddCandidateAsync(1, Arg.Any<CancellationToken>()).Returns(new MovieAddOutcome(new MovieAddResult(new Movie { Code = "SIVR-001" }, true, null), null));
        var cut = await RenderSwipingAsync();
        await PressAsync(cut, "Add");

        await cut.InvokeAsync(() => cut.Find("[aria-label='Show as grid']").Click());

        cut.WaitForAssertion(() => Assert.Equal("/movies/SIVR-001", cut.Find(".discover-result-list a").GetAttribute("href")));
    }

    [Fact]
    public async Task AFailedSave_SaysSo_AndTheCardComesBack()
    {
        Found(View(1), View(2), View(3));
        discovery.DismissCandidateAsync(1, Arg.Any<CancellationToken>()).Returns(Task.FromException(new InvalidOperationException("the database is busy")));
        var cut = await RenderSwipingAsync();

        await PressAsync(cut, "Dismiss");
        await PressAsync(cut, "Skip");

        cut.WaitForAssertion(() => Assert.Contains("Failed to dismiss SIVR-1: the database is busy", cut.Find(".alert-danger").TextContent));
        Assert.Equal("SIVR-3", Current(cut));
        Assert.Equal("3 left", cut.Find(".deck-left").TextContent);

        await cut.InvokeAsync(() => cut.Find(".alert-danger .btn-close").Click());
        Assert.Empty(cut.FindAll(".alert-danger"));
    }

    [Fact]
    public async Task AnAddStillRunningInTheGrid_LeavesTheDeckWhenItIsDone()
    {
        Found(View(1), View(2));
        var adding = new TaskCompletionSource<MovieAddOutcome>();
        discovery.AddCandidateAsync(1, Arg.Any<CancellationToken>()).Returns(adding.Task);
        var cut = Render<MovieDiscover>();
        var add = cut.InvokeAsync(() => cut.FindAll("article.discover-candidate-card button").First(b => b.TextContent.Trim() == "Add").ClickAsync(new()));
        await cut.InvokeAsync(() => cut.FindAll(".discover-view-toggle button").Single(b => b.TextContent.Trim() == "Swipe").Click());

        adding.SetResult(new MovieAddOutcome(new MovieAddResult(new Movie { Code = "SIVR-1" }, true, null), null));
        await add;

        cut.WaitForAssertion(() => Assert.Equal("SIVR-2", Current(cut)));
        Assert.Equal("1 left", cut.Find(".deck-left").TextContent);
    }

    [Fact]
    public async Task AScreenReader_HearsWhatIsInFrontNow()
    {
        Found(View(1, "First"), View(2, "Second"));
        var cut = await RenderSwipingAsync();

        await PressAsync(cut, "Add");
        Assert.Equal("SIVR-1 added. SIVR-2, Second", cut.Find(".deck [role=status]").TextContent);

        await cut.InvokeAsync(() => cut.Find(".deck-bar .deck-undo").Click());
        Assert.Equal("SIVR-1, First", cut.Find(".deck [role=status]").TextContent);
    }

    [Fact]
    public void NotOnAPhone_TheGridIsNoLongerHeldBack_OnceTheBrowserHasSaidSo()
    {
        Found(View(1));
        JSInterop.SetupModule("./Components/Pages/MovieDiscover.razor.js").Setup<bool>("isPhone").SetResult(false);

        var cut = Render<MovieDiscover>();

        // A phone held sideways isn't one either, until it is turned.
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".discover-page.is-undecided")));
        Assert.NotEmpty(cut.FindAll("article.discover-candidate-card"));
    }

    [Fact]
    public async Task AMoveMeantForAnotherCard_IsIgnored()
    {
        Found(View(1), View(2));
        var cut = await RenderSwipingAsync();
        var swipe = cut.FindComponent<DiscoverSwipe>();

        await cut.InvokeAsync(() => swipe.Instance.HandleMove("Dismiss", 1));
        await cut.InvokeAsync(() => swipe.Instance.HandleMove("Dismiss", 1));
        await cut.InvokeAsync(() => swipe.Instance.HandleMove("Nonsense", 2));
        Assert.Equal("SIVR-2", Current(cut));

        await cut.InvokeAsync(swipe.Instance.HandleUndo);
        Assert.Equal("SIVR-1", Current(cut));
    }

    [Fact]
    public async Task TheCaption_NamesATrackedActressFirst_AndThePanelAllOfThem()
    {
        Found(View(1, LongTitle, new("逢沢みゆ", null, null), new("白石透羽", 42, "Shiraishi Tou"), new("月野かすみ", 43, "Tsukino Kasumi")));

        var cut = await RenderSwipingAsync();

        Assert.Equal("Shiraishi Tou", cut.Find(".deck-caption-lead.is-tracked").TextContent);
        Assert.Equal("+2", cut.Find(".deck-caption-more").TextContent);
        Assert.Equal(LongTitle, cut.Find(".deck-details-title").TextContent);
        Assert.Equal(["Shiraishi Tou", "Tsukino Kasumi", "逢沢みゆ"], cut.Find(".deck-details-cast").Children.Select(c => c.TextContent));
        // Nothing but the cover on the card.
        Assert.Equal("No cover", cut.Find(".deck-card.is-top").TextContent.Trim());
    }

    [Fact]
    public async Task ThePanel_ClosesWithTheNextCard()
    {
        Found(View(1), View(2));
        var cut = await RenderSwipingAsync();

        // Neither has a cast to name.
        Assert.Empty(cut.FindAll(".deck-caption-cast, .deck-details-cast"));
        await cut.InvokeAsync(() => cut.Find(".deck-caption").Click());
        Assert.NotNull(cut.Find(".deck-details.is-open"));
        await PressAsync(cut, "Skip");

        Assert.Empty(cut.FindAll(".deck-details.is-open"));
    }

    [Fact]
    public async Task TheEnd_SumsUp_AndCanStillBeUndone()
    {
        Found(View(1), View(2));
        var cut = await RenderSwipingAsync();
        await PressAsync(cut, "Add");
        await PressAsync(cut, "Dismiss");

        Assert.Contains("1 added, 1 dismissed.", cut.Find(".deck-end").TextContent);
        Assert.Contains("SIVR-1", cut.Find(".deck-end-added").TextContent);

        await cut.InvokeAsync(() => cut.FindAll(".deck-end button").Single(b => b.TextContent.Trim() == "Undo last").Click());
        Assert.Equal("SIVR-2", Current(cut));
    }

    [Fact]
    public async Task TheDeck_FollowsTheFilters_AndSaysWhenTheyLeaveNothing()
    {
        Found(View(1), View(2, "Title", new DiscoveredMovieActress("白石透羽", 42, "Shiraishi Tou")));
        var cut = await RenderSwipingAsync();

        await cut.InvokeAsync(() => cut.FindAll(".discover-toolbar button").Single(b => b.TextContent.Trim() == "My actors").Click());
        Assert.Equal("SIVR-2", Current(cut));

        await cut.InvokeAsync(() => cut.FindAll(".discover-toolbar button").Single(b => b.TextContent.Trim() == "Upcoming").Click());
        Assert.Contains("No releases match the selected filters.", cut.Find(".deck-end").TextContent);
    }

    [Fact]
    public void OnAPhone_TheFirstVisitStartsWithTheSwipeView()
    {
        Found(View(1));
        JSInterop.SetupModule("./Components/Pages/MovieDiscover.razor.js").Setup<bool>("isPhone").SetResult(true);

        var cut = Render<MovieDiscover>();

        cut.WaitForAssertion(() => Assert.Equal("SIVR-1", Current(cut)));
        Assert.Empty(cut.FindAll(".discover-page.is-undecided"));
    }
}
