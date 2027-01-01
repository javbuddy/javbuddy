using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Components.Pages.MovieDetailSections;
using Javbuddy.Components.Pages.MoviesSections;
using Javbuddy.Components.Shared;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>Every place in the UI that adds a movie by code, with the real add service: a release tracked under another
/// form of its code isn't added a second time.</summary>
public sealed class AddingATrackedMovieTests : InteractiveBunitContext
{
    private const string Typed = "SIVR-0505";
    private readonly TestDbContextFactory factory = TestDbContextFactory.ForComponents();
    private readonly ITorrentGrabService grab = Substitute.For<ITorrentGrabService>();
    private readonly IProwlarrClient prowlarr = Substitute.For<IProwlarrClient>();
    private readonly IR18DevReleaseBrowseService catalog = Substitute.For<IR18DevReleaseBrowseService>();

    public AddingATrackedMovieTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<IMovieAddService>(MovieAddServiceTests.CreateService(factory));
        Services.AddSingleton(grab);
        Services.AddSingleton(prowlarr);
        Services.AddSingleton<IReleaseSearchService, ReleaseSearchService>();
        Services.AddSingleton(catalog);
        Services.AddSingleton(TestServices.MovieFilterNavigationState());
        grab.GrabAsync(default!, default!, default).ReturnsForAnyArgs(new OperationResult(true, null));
        prowlarr.SearchAsync(default!, default).ReturnsForAnyArgs(new ProwlarrSearchResult(true, [new ReleaseResourceDto { Title = "A release", Guid = "a" }], null));
    }

    private static R18DevReleaseRow Row => new(new R18DevFilmographyEntry(Typed, "A release", null, new DateOnly(2024, 2, 3), null), "missing", "2024-02-03", $"/movies/{Typed}", "SIVR-505");

    private static R18DevMovieDetail Preview => new(Typed, "A Preview", null, null, null, null, null, null, null, null, null, null, [], [], null, []);

    private async Task AssertNothingIsAddedAsync(Func<Task> add)
    {
        var trackedId = (await factory.AddAsync(new Movie { Code = "SIVR-505" })).Id;

        await add();

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal([(trackedId, "SIVR-505")], (await db.Movies.ToListAsync()).Select(m => (m.Id, m.Code)));
    }

    [Fact]
    public Task AddAMovie() => AssertNothingIsAddedAsync(async () =>
    {
        var cut = Render<MovieAdd>();
        cut.Find("input.form-control").Change(Typed);
        await cut.Find("form").SubmitAsync();
    });

    [Fact]
    public Task R18DevCatalog() => AssertNothingIsAddedAsync(async () =>
    {
        catalog.BrowseAsync(default!, default, default, default).ReturnsForAnyArgs(new R18DevReleaseBrowseResult(true, R18DevCatalogAvailability.Ready, [Row]));
        var cut = Render<MovieReleasesBrowser>(p => p.Add(x => x.Filter, new R18DevCatalogFilter()));
        cut.WaitForElement("button.missing-poster-add");
        await cut.Find("button.missing-poster-add").ClickAsync(new());
    });

    [Fact]
    public Task RelatedReleases() => AssertNothingIsAddedAsync(() =>
        Render<R18DevRelatedReleasesShelf>(p => p.Add(x => x.Related, new R18DevRelatedReleases(new R18DevCatalogRef(20, "Series A"), null, [Row], 1)))
            .Find("button.missing-poster-add").ClickAsync(new()));

    [Fact]
    public Task ReleasePreview() => AssertNothingIsAddedAsync(() =>
        Render<MoviePreviewSection>(p => p.Add(x => x.Preview, Preview).Add(x => x.BackHref, "/").Add(x => x.BackLabel, "All movies"))
            .FindAll(".page-toolbar-btn").First(b => b.TextContent.Contains("Add to Library")).ClickAsync(new()));

    [Fact]
    public Task AddAndDownload() => AssertNothingIsAddedAsync(async () =>
    {
        var cut = Render<ProwlarrSearchModal>(p => p.Add(x => x.Code, Typed).Add(x => x.Show, true));
        await cut.WaitForElement("button.btn-primary").ClickAsync(new());

        await grab.Received(1).GrabAsync(Arg.Is<Movie>(m => m.Code == "SIVR-505"), Arg.Any<ReleaseResourceDto>(), Arg.Any<CancellationToken>());
    });

    /// <summary>The way in for an unusual code, which the API and MCP refuse.</summary>
    [Fact]
    public async Task AddNew_TakesTextThatIsNoCode()
    {
        var cut = Render<MovieAdd>();
        cut.Find("input.form-control").Change("hello world");
        await cut.Find("form").SubmitAsync();

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("HELLO WORLD", (await db.Movies.SingleAsync()).Code);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) factory.Dispose();
    }
}
