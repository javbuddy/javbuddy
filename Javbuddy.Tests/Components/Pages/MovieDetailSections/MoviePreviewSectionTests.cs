using Bunit;
using Javbuddy.Components.Pages.MovieDetailSections;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.MovieDetailSections;

public class MoviePreviewSectionTests : InteractiveBunitContext
{
    private readonly IMovieAddService addService = Substitute.For<IMovieAddService>();
    private readonly MovieFilterNavigationState filterState = TestServices.MovieFilterNavigationState();

    public MoviePreviewSectionTests()
    {
        Services.AddSingleton(addService);
        Services.AddSingleton(filterState);
        // The related releases shelf's own Prowlarr search dialog.
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Torrents.ITorrentGrabService>());
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Prowlarr.IProwlarrClient>());
        Services.AddSingleton<Javbuddy.Services.Prowlarr.IReleaseSearchService, Javbuddy.Services.Prowlarr.ReleaseSearchService>();
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private static R18DevMovieDetail Preview() => new("MIDE-001", "A Preview", null, null, null, null, null, null, null, null, null, null, [], [], null, []);

    private IRenderedComponent<MoviePreviewSection> RenderSection(Action<ComponentParameterCollectionBuilder<MoviePreviewSection>>? configure = null) =>
        Render<MoviePreviewSection>(p =>
        {
            p.Add(x => x.Preview, Preview()).Add(x => x.BackHref, "/").Add(x => x.BackLabel, "All movies");
            configure?.Invoke(p);
        });

    [Fact]
    public void ShowsTheToolbarAndThePreview()
    {
        var cut = RenderSection();

        var buttons = cut.FindAll(".page-toolbar .page-toolbar-btn").Select(b => b.TextContent.Trim()).ToList();
        Assert.Contains("All movies", buttons);
        Assert.Contains("Add to Library", buttons);
        Assert.Contains("Search Prowlarr", buttons);
        Assert.NotEmpty(cut.FindAll(".movie-hero"));
    }

    [Fact]
    public async Task AddToLibrary_AddsTheRelease_AndTellsThePage()
    {
        addService.AddIfNotTrackedAsync("MIDE-001", Arg.Any<CancellationToken>()).Returns(new MovieAddOutcome(new MovieAddResult(new Movie { Code = "MIDE-001" }, true, null), null));
        var added = 0;
        var cut = RenderSection(p => p.Add(x => x.OnAdded, () => added++));

        await cut.InvokeAsync(() => cut.FindAll(".page-toolbar-btn").First(b => b.TextContent.Contains("Add to Library")).Click());

        await addService.Received(1).AddIfNotTrackedAsync("MIDE-001", Arg.Any<CancellationToken>());
        Assert.Equal(1, added);
    }

    [Fact]
    public async Task AddToLibrary_StoredInAnotherForm_TellsThePageTheStoredCode()
    {
        addService.AddIfNotTrackedAsync("MIDE-001", Arg.Any<CancellationToken>()).Returns(new MovieAddOutcome(new MovieAddResult(new Movie { Code = "MIDE-01" }, true, null), null));
        string? added = null;
        var cut = RenderSection(p => p.Add(x => x.OnAdded, (MovieAddOutcome outcome) => added = outcome.Movie.Code));

        await cut.InvokeAsync(() => cut.FindAll(".page-toolbar-btn").First(b => b.TextContent.Contains("Add to Library")).Click());

        Assert.Equal("MIDE-01", added);
        Assert.Empty(cut.FindAll(".already-in-library"));
    }

    [Fact]
    public async Task AFailedAdd_ShowsTheReason_AndDoesNotTellThePage()
    {
        addService.AddIfNotTrackedAsync("MIDE-001", Arg.Any<CancellationToken>()).Returns<Task<MovieAddOutcome>>(_ => throw new InvalidOperationException("no source"));
        var added = 0;
        var cut = RenderSection(p => p.Add(x => x.OnAdded, () => added++));

        await cut.InvokeAsync(() => cut.FindAll(".page-toolbar-btn").First(b => b.TextContent.Contains("Add to Library")).Click());

        Assert.Contains("Couldn't add MIDE-001 to the library: no source", cut.Find(".alert-danger").TextContent);
        Assert.Equal(0, added);
        Assert.Contains("Add to Library", cut.FindAll(".page-toolbar-btn").Select(b => b.TextContent).First(t => t.Contains("Add")));
    }

    [Theory]
    [InlineData("MIDE-01", 0)]
    [InlineData("mide-001", 1)]
    public async Task AReleaseTheLibraryHas_IsLinked_OrShownByTheReloadWhenItsCodeIsTheSame(string trackedCode, int reloads)
    {
        addService.AddIfNotTrackedAsync("MIDE-001", Arg.Any<CancellationToken>()).Returns(new MovieAddOutcome(null, new Movie { Id = 7, Code = trackedCode }));
        var added = 0;
        var cut = RenderSection(p => p.Add(x => x.OnAdded, () => added++));

        await cut.InvokeAsync(() => cut.FindAll(".page-toolbar-btn").First(b => b.TextContent.Contains("Add to Library")).Click());

        Assert.Equal(reloads, added);
        Assert.Equal(reloads == 0 ? ["/movies/MIDE-01"] : [], cut.FindAll(".already-in-library a").Select(a => a.GetAttribute("href")!));
        Assert.False(cut.FindAll(".page-toolbar-btn").First(b => b.TextContent.Contains("Add to Library")).HasAttribute("disabled"));
    }

    [Fact]
    public async Task ARelatedReleaseTheLibraryHas_IsLinked_AndItsCardFlips()
    {
        addService.AddIfNotTrackedAsync("MIDE-002", Arg.Any<CancellationToken>())
            .Returns(new MovieAddOutcome(null, new Movie { Id = 7, Code = "MIDE-02", Status = MovieStatus.Got }));
        var row = new R18DevReleaseRow(new R18DevFilmographyEntry("MIDE-002", "Another", null, new DateOnly(2020, 1, 1), null), "missing", "2020-01-01", "/movies/MIDE-002", "MIDE-2");
        var cut = RenderSection(p => p.Add(x => x.Related, new R18DevRelatedReleases(new R18DevCatalogRef(20, "Series A"), null, [row], 1)));

        await cut.InvokeAsync(() => cut.Find("button.missing-poster-add").Click());

        Assert.Equal("/movies/MIDE-02", cut.Find(".already-in-library a").GetAttribute("href"));
        Assert.NotNull(cut.Find(".poster-image.status-got"));
        Assert.Empty(cut.FindAll("button.missing-poster-add"));
    }

    [Fact]
    public void SearchProwlarr_AsksThePageToOpenItsDialog()
    {
        var requested = 0;
        var cut = RenderSection(p => p.Add(x => x.OnSearchRequested, () => requested++));

        cut.FindAll(".page-toolbar-btn").First(b => b.TextContent.Contains("Search Prowlarr")).Click();

        Assert.Equal(1, requested);
    }

    [Fact]
    public void BrowsingTheSeries_GoesToTheMoviesPageWithTheCatalogFilter()
    {
        var series = new R18DevCatalogRef(20, "Series A");
        var row = new R18DevReleaseRow(new R18DevFilmographyEntry("MIDE-002", "Another", null, new DateOnly(2020, 1, 1), null), "wanted", "Wanted", "/movies/MIDE-002", "MIDE002");
        var related = new R18DevRelatedReleases(series, null, [row], 5);
        var cut = RenderSection(p => p.Add(x => x.Related, related));
        Services.GetRequiredService<NavigationManager>().NavigateTo("/movies/MIDE-001");

        cut.Find("button.related-releases-see-all").Click();

        Assert.Equal("/", new Uri(Services.GetRequiredService<NavigationManager>().Uri).AbsolutePath);
        Assert.Equal(series, filterState.PendingAt(Services.GetRequiredService<NavigationManager>())!.CatalogSeries);
    }

    [Fact]
    public async Task APageThatFailsToReloadAfterAdding_SaysThatTheReleaseWasAdded()
    {
        addService.AddIfNotTrackedAsync("MIDE-001", Arg.Any<CancellationToken>())
            .Returns(new MovieAddOutcome(new MovieAddResult(new Movie { Code = "MIDE-001" }, true, null), null));
        var cut = RenderSection(p => p.Add(x => x.OnAdded, () => throw new InvalidOperationException("database is locked")));

        await cut.FindAll(".page-toolbar-btn").First(b => b.TextContent.Contains("Add to Library")).ClickAsync();

        Assert.Equal("MIDE-001 was added to the library, but the page could not be reloaded: database is locked", cut.Find(".alert-danger").TextContent);
    }
}
