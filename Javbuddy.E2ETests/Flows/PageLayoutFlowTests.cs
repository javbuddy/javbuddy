using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Rows of controls that used to break in ugly places, and links that lost their button look. Letter
/// spacing stands in for a narrower or wider font than this machine's, so the result doesn't hang on which one is
/// installed.</summary>
[Collection(E2ECollection.Name)]
public class PageLayoutFlowTests(E2EFixture fixture)
{
    public static TheoryData<int, string> WidthsAndSpacings => new()
    {
        { 1440, "-0.3px" }, { 1440, "0px" }, { 1440, "0.8px" }, { 1440, "1.6px" }, { 1024, "0px" }, { 390, "0px" },
    };

    [Theory]
    [MemberData(nameof(WidthsAndSpacings))]
    public async Task ActorDetail_DeleteNeverWrapsAlone(int width, string spacing)
    {
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, $"E2E Layout{width}{spacing.Replace(".", "").Replace("-", "m")}");
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, $"E2E-LAYOUT-{actor.Id}");
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
            await db.SaveChangesAsync();
        }

        var page = await OpenAsync($"/actors/{Uri.EscapeDataString(actor.DisplayName)}", width, spacing);

        Assert.Equal(await TopAsync(page.Locator(".page-toolbar a", new() { HasText = "Review" })),
            await TopAsync(page.Locator(".page-toolbar button", new() { HasText = "Delete" })));
    }

    [Theory]
    [MemberData(nameof(WidthsAndSpacings))]
    public async Task Movies_ShuffleStaysBesidePlayAll_WithAnActiveFilter(int width, string spacing)
    {
        await DbSeeding.SeedMovieAsync(fixture.DbFactory, $"E2E-LAYOUTPLAY-{width}{spacing}");
        var page = await OpenAsync("/", width, spacing);
        await page.GetByRole(AriaRole.Button, new() { Name = "Filter", Exact = false }).First.ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Features" }).First.ClickAsync();
        await page.Locator(".sort-dropdown-menu .sort-dropdown-item", new() { HasText = "Favorite" }).First.ClickAsync();
        await Expect(page.GetByRole(AriaRole.Button, new() { Name = "Reset all filters" })).ToBeVisibleAsync();

        Assert.Equal(await TopAsync(page.Locator(".movies-play .play-all-btn", new() { HasText = "Play all" })),
            await TopAsync(page.Locator(".movies-play .play-all-btn", new() { HasText = "Shuffle" })));
    }

    [Theory]
    [InlineData(1440, "-0.3px")]
    [InlineData(1440, "0px")]
    [InlineData(1440, "0.8px")]
    [InlineData(768, "0px")]
    [InlineData(768, "0.8px")]
    [InlineData(390, "0px")]
    public async Task Tags_UsageAndActionsStayOnOneLine_AndNothingIsCutOff(int width, string spacing)
    {
        // Needs review and has no parent: the row with all eight action buttons.
        var tag = new Tag { Name = $"E2ELAYOUT{width}{spacing}", NeedsReview = true };
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, $"E2E-LAYOUTTAG-{width}{spacing}");
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, Tag = tag });
            for (var i = 0; i < 12; i++)
            {
                db.Scenes.Add(new Scene { MovieId = movie.Id, StartSeconds = i * 60, EndSeconds = (i + 1) * 60, Title = $"Scene {i}", SceneTags = { new SceneTag { Tag = tag } } });
            }
            await db.SaveChangesAsync();
        }

        try
        {
            var page = await OpenAsync("/movies/tags", width, spacing);
            await page.GetByPlaceholder("Search tags…").FillAsync(tag.Name);
            var row = page.Locator(".movie-tags-table tbody tr", new() { HasText = tag.Name });
            await Expect(row.Locator(".movie-tags-actions button")).ToHaveCountAsync(8);
            await Expect(row.Locator(".movie-tags-scene-count")).ToHaveTextAsync("· 12 scenes");

            Assert.Equal(1, await row.Locator(".movie-tags-scene-count").EvaluateAsync<int>("e => e.getClientRects().length"));
            Assert.Equal(1, await row.Locator(".movie-tags-actions").EvaluateAsync<int>("e => new Set([...e.querySelectorAll('button')].map(b => Math.round(b.getBoundingClientRect().top))).size"));
            Assert.Equal(0, await page.Locator(".tags-table-scroll").EvaluateAsync<int>("e => e.scrollWidth - e.clientWidth"));
        }
        finally
        {
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            db.Tags.Remove(await db.Tags.SingleAsync(t => t.Id == tag.Id));
            await db.SaveChangesAsync();
        }
    }

    [Theory]
    [InlineData(1440, "0px")]
    [InlineData(1440, "0.8px")]
    [InlineData(1024, "0px")]
    public async Task Tasks_CompactDatabaseKeepsItsDistanceFromTheInterval(int width, string spacing)
    {
        var page = await OpenAsync("/system/tasks", width, spacing);
        var row = page.Locator(".tasks-row-scheduled", new() { HasText = "Database Maintenance" });
        // Only there on SQLite.
        await Expect(row.Locator(".tasks-compact-btn")).ToBeVisibleAsync();

        var gap = await row.EvaluateAsync<double>("r => r.querySelector('[data-label=Interval]').getBoundingClientRect().left - r.querySelector('.tasks-compact-btn').getBoundingClientRect().right");

        Assert.True(gap >= 8, $"The button ends {gap}px before the interval.");
    }

    [Fact]
    public async Task Missing_SearchButtonHasNoBrowserDefaultFrame()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-LAYOUTMISS-001", MovieStatus.Missing);
        try
        {
            var page = await OpenAsync("/missing", 1440, "0px");
            var button = page.Locator(".missing-icon-btn").First;

            await Expect(button).ToHaveCSSAsync("border-top-width", "0px");
            await Expect(button).ToHaveCSSAsync("background-color", "rgba(0, 0, 0, 0)");
        }
        finally
        {
            await DeleteMovieAsync(movie.Id);
        }
    }

    [Theory]
    [InlineData("0px")]
    [InlineData("0.8px")]
    [InlineData("1.6px")]
    public async Task Missing_ReleaseDateHeaderStaysOnOneLine(string spacing)
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, $"E2E-LAYOUTMISSHEAD-{spacing}", MovieStatus.Missing);
        try
        {
            var page = await OpenAsync("/missing", 1024, spacing);
            var header = page.Locator(".missing-sortable");
            await Expect(header).ToBeVisibleAsync();

            Assert.Equal(1, await header.EvaluateAsync<int>("e => { const r = document.createRange(); r.selectNodeContents([...e.childNodes].find(n => n.textContent.trim() === 'Release Date')); return new Set([...r.getClientRects()].map(b => Math.round(b.top))).size; }"));
        }
        finally
        {
            await DeleteMovieAsync(movie.Id);
        }
    }

    [Theory]
    [InlineData(390)]
    [InlineData(641)]
    [InlineData(768)]
    public async Task Tags_ALongNameWithoutSpacesWraps_AndItsRenameBoxHasRoom(int width)
    {
        var tag = new Tag { Name = "E2ELAYOUTLONG" + new string('W', 100) };
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            db.Tags.Add(tag);
            await db.SaveChangesAsync();
        }

        try
        {
            var page = await OpenAsync("/movies/tags", width, "0px");
            await page.GetByPlaceholder("Search tags…").FillAsync("E2ELAYOUTLONG");
            var row = page.Locator(".movie-tags-table tbody tr", new() { HasText = tag.Name });
            await Expect(row).ToBeVisibleAsync();

            Assert.Equal(width, await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth"));
            Assert.Equal(0, await page.Locator(".tags-table-scroll").EvaluateAsync<int>("e => e.scrollWidth - e.clientWidth"));

            await row.GetByTitle("Rename").ClickAsync();
            var renameBox = page.GetByLabel($"New name for {tag.Name}");
            await Expect(renameBox).ToBeVisibleAsync();
            var boxWidth = (await renameBox.BoundingBoxAsync())!.Width;
            Assert.True(boxWidth >= 120, $"The rename box is only {boxWidth}px wide.");
        }
        finally
        {
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            db.Tags.Remove(await db.Tags.SingleAsync(t => t.Id == tag.Id));
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task Queue_QBittorrentLinkLooksLikeTheButtonsBesideIt()
    {
        var page = await OpenAsync("/activity/queue", 1440, "0px");

        await Expect(page.Locator("a.page-toolbar-btn")).ToHaveCSSAsync("text-decoration-line", "none");
    }

    [Fact]
    public async Task DarkTheme_LinkWithItsOwnColorKeepsIt_AndAPlainLinkIsLightBlue()
    {
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, "E2E Layoutdark");
        var page = await OpenAsync("/", 1440, "0px");
        await page.Context.AddCookiesAsync([new() { Name = "ls-theme", Value = "dark", Url = fixture.App.ServerAddress }]);

        await page.GotoInteractiveAsync("/");
        await Expect(page.Locator("html")).ToHaveAttributeAsync("data-theme", "dark");
        await Expect(page.Locator("a.btn-primary", new() { HasText = "Add New" })).ToHaveCSSAsync("color", "rgb(255, 255, 255)");

        await page.GotoInteractiveAsync($"/actors/{Uri.EscapeDataString(actor.DisplayName)}");
        await Expect(page.Locator("a.page-toolbar-btn", new() { HasText = "Edit" })).ToHaveCSSAsync("color", "rgb(207, 211, 222)");

        await page.GotoAsync("/actors/E2E%20Nobody");
        await Expect(page.Locator("article a", new() { HasText = "Back to actors" })).ToHaveCSSAsync("color", "rgb(110, 168, 254)");
    }

    // MoviesFilterPersistenceFlowTests counts the missing movies.
    private async Task DeleteMovieAsync(int movieId)
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        db.Movies.Remove(await db.Movies.SingleAsync(m => m.Id == movieId));
        await db.SaveChangesAsync();
    }

    private async Task<IPage> OpenAsync(string path, int width, string spacing)
    {
        var page = await fixture.NewPageAsync(new() { ViewportSize = new() { Width = width, Height = 900 } });
        await page.GotoInteractiveAsync(path);
        await page.AddStyleTagAsync(new() { Content = $"body, button, a {{ letter-spacing: {spacing}; }}" });
        return page;
    }

    private static async Task<double> TopAsync(ILocator element)
    {
        await Expect(element).ToBeVisibleAsync();
        return await element.EvaluateAsync<double>("e => Math.round(e.getBoundingClientRect().top)");
    }
}
