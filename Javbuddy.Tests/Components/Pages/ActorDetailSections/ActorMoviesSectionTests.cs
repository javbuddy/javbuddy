using Bunit;
using Javbuddy.Components.Pages.ActorDetailSections;
using Javbuddy.Components.Shared;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.ActorDetailSections;

public class ActorMoviesSectionTests : BunitContext
{
    private const string GridModule = "./Components/Shared/VirtualizedGrid.razor.js";

    private readonly IMovieService movieService = Substitute.For<IMovieService>();
    private readonly BunitJSModuleInterop module;

    public ActorMoviesSectionTests()
    {
        Services.AddSingleton(movieService);
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(StandIns.WatchHistory());
        JSInterop.AllowEscapeKeys();
        module = JSInterop.SetupModule(GridModule);
        module.Mode = JSRuntimeMode.Loose;
        module.Setup<bool>("init", _ => true).SetResult(true);
    }

    private static Movie MovieOf(int id, MovieStatus status = MovieStatus.Got, string? studio = null) =>
        new() { Id = id, Code = $"AAA-{id:000}", Status = status, MetaStudio = studio };

    private IRenderedComponent<ActorMoviesSection> RenderSection(List<Movie> movies, string routeName = "Mikami Yua", int refreshToken = 0) =>
        Render<ActorMoviesSection>(p => p
            .Add(c => c.RouteName, routeName)
            .Add(c => c.Movies, movies)
            .Add(c => c.RefreshToken, refreshToken));

    private static void ShowMissing(IRenderedComponent<ActorMoviesSection> cut) =>
        cut.FindAll("button").First(b => b.TextContent.Contains("Wanted (")).Click();

    [Fact]
    public void WhileLoading_KeepsTheCardWithPlaceholderPosters_NotTheEmptyState()
    {
        var cut = Render<ActorMoviesSection>(p => p
            .Add(c => c.RouteName, "Mikami Yua")
            .Add(c => c.Movies, [])
            .Add(c => c.Loading, true));

        Assert.NotNull(cut.Find("section.actor-detail-movies h2.card-title .skeleton"));
        Assert.NotEmpty(cut.FindAll(".skeleton-card"));
        Assert.DoesNotContain("No movies in your library", cut.Markup);
    }

    [Fact]
    public void WithoutMovies_KeepsTheCardWithItsEmptyState_AndNoToolbar()
    {
        var cut = RenderSection([]);

        Assert.Equal("Movies (0)", cut.Find("section.actor-detail-movies h2.card-title").TextContent);
        Assert.Contains("No movies in your library are matched to this actor yet.", cut.Markup);
        Assert.Empty(cut.FindAll(".poster-card"));
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent.Contains("Wanted ("));
    }

    [Fact]
    public void VrFormatFilter_NarrowsTheLoadedMovies()
    {
        Movie With(int id, string? vrType)
        {
            var movie = MovieOf(id);
            (movie.LocalFileSizeBytes, movie.VrType) = (1, vrType);
            return movie;
        }
        var cut = RenderSection([With(1, VrFormat.Vr180Sbs), With(2, VrFormat.ThreeDHsbs), With(3, null)]);
        void Click(string label) => cut.FindAll("button").First(b => b.TextContent.Trim().StartsWith(label)).Click();
        List<string> Shown() => [.. new[] { "AAA-001", "AAA-002", "AAA-003" }.Where(code => cut.FindAll(".poster-card").Any(c => c.TextContent.Contains(code)))];

        Click("Filter");
        Click("Video");
        Click("VR / 3D format");
        Click("VR180 SBS");
        Assert.Equal(["AAA-001"], Shown());

        Click("Any VR / 3D");
        Assert.Equal(["AAA-001", "AAA-002"], Shown());
    }

    [Fact]
    public void LibraryFilter_IncludesThenExcludes_AndTellsFoldersApartByCase()
    {
        Movie In(int id, string? root)
        {
            var movie = MovieOf(id);
            movie.LocalRootPath = root;
            return movie;
        }
        var cut = RenderSection([In(1, "/media/JAV"), In(2, "/media/jav"), In(3, null)]);
        void Click(string label) => cut.FindAll("button").First(b => b.TextContent.Trim().StartsWith(label, StringComparison.Ordinal)).Click();
        List<string> Shown() => [.. new[] { "AAA-001", "AAA-002", "AAA-003" }.Where(code => cut.FindAll(".poster-card").Any(c => c.TextContent.Contains(code)))];

        Click("Filter");
        Click("Library");
        Click("JAV");
        Assert.Equal(["AAA-001"], Shown());

        Click("JAV");
        Assert.Equal(["AAA-002", "AAA-003"], Shown());
    }

    [Fact]
    public void ShowsEveryMovieNewestFirst_LinkingBackToTheActor()
    {
        var older = MovieOf(1);
        older.MetaReleaseDate = new DateTime(2020, 1, 1);
        var newer = MovieOf(2);
        newer.MetaReleaseDate = new DateTime(2024, 1, 1);

        var cut = RenderSection([older, newer]);

        var links = cut.FindAll(".poster-title").Select(t => t.Closest("a")!.GetAttribute("href")).ToList();
        Assert.Equal(["/movies/AAA-002?actor=Mikami%20Yua", "/movies/AAA-001?actor=Mikami%20Yua"], links);
    }

    [Fact]
    public void AStatusFilterNarrowsTheGrid_ButTheHeadingKeepsTheTotal()
    {
        var cut = RenderSection([MovieOf(1, MovieStatus.Missing), MovieOf(2)]);

        ShowMissing(cut);

        Assert.Single(cut.FindAll(".poster-card"));
        Assert.Equal("Movies (2)", cut.Find("h2.card-title").TextContent);
    }

    [Fact]
    public void WhenNoMovieMatchesTheFilters_OffersToResetThem()
    {
        var cut = RenderSection([MovieOf(1, MovieStatus.Got), MovieOf(2)]);
        cut.FindAll("button").First(b => b.TextContent.Contains("Wanted (")).Click();
        Assert.Contains("No movies match the active filters.", cut.Markup);

        cut.Find("button.btn-link").Click();

        Assert.Equal(2, cut.FindAll(".poster-card").Count);
    }

    [Fact]
    public void ANewRouteName_ClearsTheFilters()
    {
        var movies = new List<Movie> { MovieOf(1, MovieStatus.Missing), MovieOf(2) };
        var cut = RenderSection(movies);
        ShowMissing(cut);
        Assert.Single(cut.FindAll(".poster-card"));

        cut.Render(p => p.Add(c => c.RouteName, "Other Actress").Add(c => c.Movies, movies));

        Assert.Equal(2, cut.FindAll(".poster-card").Count);
    }

    [Fact]
    public void ANewMovieList_KeepsTheFilters_AndShowsTheNewMovies()
    {
        var cut = RenderSection([MovieOf(1, MovieStatus.Missing), MovieOf(2)]);
        ShowMissing(cut);

        cut.Render(p => p.Add(c => c.RouteName, "Mikami Yua").Add(c => c.Movies, new List<Movie> { MovieOf(3, MovieStatus.Missing), MovieOf(4, MovieStatus.Missing), MovieOf(5) }));

        Assert.Equal(2, cut.FindAll(".poster-card").Count);
        Assert.Equal("Movies (3)", cut.Find("h2.card-title").TextContent);
    }

    [Fact]
    public void ChangingAMovieInPlace_ShowsAfterTheRefreshTokenChanges()
    {
        var movies = new List<Movie> { MovieOf(1, MovieStatus.Missing), MovieOf(2) };
        var cut = RenderSection(movies);
        ShowMissing(cut);
        Assert.Single(cut.FindAll(".poster-card"));

        movies[1].Status = MovieStatus.Missing;
        cut.Render(p => p.Add(c => c.RouteName, "Mikami Yua").Add(c => c.Movies, movies).Add(c => c.RefreshToken, 1));

        Assert.Equal(2, cut.FindAll(".poster-card").Count);
    }

    [Fact]
    public void TogglingAHeart_StoresItThroughTheMovieService_AndShowsTheReturnedState()
    {
        var movie = MovieOf(1);
        movieService.ToggleFavoriteAsync(1, Arg.Any<CancellationToken>()).Returns(true);
        var cut = RenderSection([movie]);

        cut.Find(".poster-favorite").Click();

        cut.WaitForAssertion(() => Assert.True(movie.IsFavorite));
        Assert.NotNull(movie.FavoritedAt);
    }

    [Fact]
    public void KeepsTheScrollPositionPerActor_OnceTheFilmographyRenders()
    {
        var cut = RenderSection([]);
        Assert.DoesNotContain(module.Invocations, i => i.Identifier == "init");

        cut.Render(p => p.Add(c => c.Movies, new List<Movie> { MovieOf(1) }));

        cut.WaitForAssertion(() => Assert.Contains(module.Invocations, i => i.Identifier == "init"));
        var options = Assert.Single(module.Invocations, i => i.Identifier == "init").Arguments[5]!;
        object? Option(string name) => options.GetType().GetProperty(name)!.GetValue(options);
        Assert.Equal("javbuddy-actor-detail-scroll-Mikami Yua", Option("scrollStorageKey"));
        Assert.Equal("Mikami Yua", Option("windowStartScope"));
        Assert.Equal("/actors/Mikami Yua", Option("activePath"));
    }

    private static List<Movie> ManyMovies(int count) => [.. Enumerable.Range(1, count).Select(i => MovieOf(i))];

    private static Task ScrollToAsync(IRenderedComponent<ActorMoviesSection> cut, int start, int count, int columns) =>
        cut.InvokeAsync(() => cut.FindComponent<VirtualizedGrid>().Instance.SetVisibleRange(start, count, columns));

    private static string? WindowStart(IRenderedComponent<ActorMoviesSection> cut) =>
        cut.Find(".virtualized-grid-spacer").GetAttribute("data-window-start");

    [Fact]
    public async Task ALongFilmography_RendersOneWindow_AndTheGridMovesIt()
    {
        var cut = RenderSection(ManyMovies(1500));
        Assert.Equal(GridWindow.InitialSize, cut.FindAll(".poster-card").Count);
        Assert.Equal("1500", cut.Find(".virtualized-grid-spacer").GetAttribute("data-total-count"));

        await ScrollToAsync(cut, 700, 70, 7);

        Assert.Equal(Enumerable.Range(701, 70).Select(i => $"AAA-{i:000}"), cut.FindAll(".poster-title").Select(t => t.TextContent));
        Assert.Equal("700", WindowStart(cut));
    }

    [Fact]
    public async Task AFilterThatMatchesNothing_KeepsTheGridMounted()
    {
        var cut = RenderSection(ManyMovies(200));
        var grid = cut.FindComponent<VirtualizedGrid>().Instance;
        await ScrollToAsync(cut, 140, 30, 5);

        ShowMissing(cut);

        Assert.Contains("No movies match the active filters.", cut.Markup);
        Assert.Same(grid, cut.FindComponent<VirtualizedGrid>().Instance);
        Assert.Equal("0", cut.Find(".virtualized-grid-spacer").GetAttribute("data-total-count"));
        Assert.Empty(cut.FindAll(".poster-card"));
    }

    [Fact]
    public async Task AnotherActor_GetsANewGrid_FromTheTop()
    {
        var cut = RenderSection(ManyMovies(200));
        var grid = cut.FindComponent<VirtualizedGrid>().Instance;
        await ScrollToAsync(cut, 140, 30, 5);
        Assert.Equal("140", WindowStart(cut));

        cut.Render(p => p.Add(c => c.RouteName, "Other Actress").Add(c => c.Movies, ManyMovies(300)));

        Assert.NotSame(grid, cut.FindComponent<VirtualizedGrid>().Instance);
        Assert.Equal("0", WindowStart(cut));
    }

    [Fact]
    public async Task TogglingAHeartInAMovedWindow_StaysThere()
    {
        movieService.ToggleFavoriteAsync(141, Arg.Any<CancellationToken>()).Returns(true);
        var cut = RenderSection(ManyMovies(200));
        await ScrollToAsync(cut, 140, 30, 5);

        cut.Find(".poster-favorite").Click();

        cut.WaitForAssertion(() => Assert.Contains("active", cut.Find(".poster-favorite").ClassList));
        Assert.Equal("140", WindowStart(cut));
        Assert.Equal(30, cut.FindAll(".poster-card").Count);
    }

    [Fact]
    public async Task HeartingAFirstWindowCard_WhileTheFilmographyLoads_ShowsOnTheLoadedMovie()
    {
        var toggled = new TaskCompletionSource<bool>();
        movieService.ToggleFavoriteAsync(1, Arg.Any<CancellationToken>()).Returns(toggled.Task);
        var cut = Render<ActorMoviesSection>(p => p
            .Add(c => c.RouteName, "Mikami Yua")
            .Add(c => c.Movies, [])
            .Add(c => c.Loading, true)
            .Add(c => c.FirstWindow, new ActorFilmographyWindow([MovieOf(1)], 0, new MovieStatusCounts(1, 0, 1))));
        cut.Find(".poster-favorite").Click();
        var loaded = MovieOf(1);
        cut.Render(p => p.Add(c => c.Movies, new List<Movie> { loaded }).Add(c => c.Loading, false).Add(c => c.FirstWindow, null));

        await cut.InvokeAsync(() => toggled.SetResult(true));

        cut.WaitForAssertion(() => Assert.True(loaded.IsFavorite));
    }

    [Fact]
    public void AHeartSavedAfterTheFilmographyWasRead_IsKeptOnceItIsShown()
    {
        movieService.ToggleFavoriteAsync(1, Arg.Any<CancellationToken>()).Returns(true);
        var cut = Render<ActorMoviesSection>(p => p
            .Add(c => c.RouteName, "Mikami Yua")
            .Add(c => c.Movies, [])
            .Add(c => c.Loading, true)
            .Add(c => c.FirstWindow, new ActorFilmographyWindow([MovieOf(1)], 0, new MovieStatusCounts(1, 0, 1))));
        cut.Find(".poster-favorite").Click();

        // Read before the toggle was saved, so without the favorite.
        cut.Render(p => p.Add(c => c.Movies, new List<Movie> { MovieOf(1) }).Add(c => c.Loading, false).Add(c => c.FirstWindow, null));

        Assert.Contains("active", cut.Find(".poster-favorite").ClassList);
    }
}
