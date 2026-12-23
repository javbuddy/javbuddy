using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Rows of controls that used to break in ugly places. Letter spacing stands in for a narrower or wider
/// font than this machine's, so the result doesn't hang on which one is installed.</summary>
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

        Assert.Equal(await TopAsync(page.Locator(".movies-play-btn", new() { HasText = "Play all" })),
            await TopAsync(page.Locator(".movies-play-btn", new() { HasText = "Shuffle" })));
    }

    [Theory]
    [InlineData("-0.3px")]
    [InlineData("0px")]
    [InlineData("0.8px")]
    public async Task Tags_UsageAndActionsStayOnOneLine_AtDesktopWidth(string spacing)
    {
        // Needs review and has no parent: the row with all eight action buttons.
        var tag = new Tag { Name = $"E2ELAYOUT{spacing}", NeedsReview = true };
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, $"E2E-LAYOUTTAG-{spacing}");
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
            var page = await OpenAsync("/movies/tags", 1440, spacing);
            await page.GetByPlaceholder("Search tags…").FillAsync(tag.Name);
            var row = page.Locator(".movie-tags-table tbody tr", new() { HasText = tag.Name });
            await Expect(row.Locator(".movie-tags-actions button")).ToHaveCountAsync(8);
            await Expect(row.Locator(".movie-tags-scene-count")).ToHaveTextAsync("· 12 scenes");

            Assert.Equal(1, await row.Locator(".movie-tags-scene-count").EvaluateAsync<int>("e => e.getClientRects().length"));
            Assert.Equal(1, await row.Locator(".movie-tags-actions").EvaluateAsync<int>("e => new Set([...e.querySelectorAll('button')].map(b => Math.round(b.getBoundingClientRect().top))).size"));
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
            // MoviesFilterPersistenceFlowTests counts the missing movies.
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            db.Movies.Remove(await db.Movies.SingleAsync(m => m.Id == movie.Id));
            await db.SaveChangesAsync();
        }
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
