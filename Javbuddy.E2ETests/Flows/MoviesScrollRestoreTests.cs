using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>The shared VirtualizedGrid remembers the scroll position for a back-navigation. The
/// position is written on a throttle, so leaving the page right after scrolling must still keep the
/// last position, which a real browser history round trip is the only way to check.</summary>
[Collection(E2ECollection.Name)]
public class MoviesScrollRestoreTests(E2EFixture fixture)
{
    [Fact]
    public async Task LeavingRightAfterScrolling_RestoresTheLastPositionOnBack()
    {
        await DbSeeding.SeedManyMoviesAsync(fixture.DbFactory, 300, "E2E-RESTORE", MovieStatus.Got);
        var page = await fixture.NewPageAsync();
        await page.SetViewportSizeAsync(1280, 720);

        await page.GotoInteractiveAsync("/");
        await Expect(page.Locator(".poster-card").First).ToBeVisibleAsync();
        await page.WaitForFunctionAsync("() => !!document.querySelector('.virtualized-grid > .virtualized-grid-spacer:last-child')?.style.height");

        // Scroll and leave (a full page load, which discards the page and its timers) in the same
        // task, well inside the persistence throttle: only a flush on 'pagehide' can save the position.
        var target = await page.EvaluateAsync<double>(
            """
            () => {
                window.scrollTo({ top: 4000, behavior: 'instant' });
                const y = window.scrollY;
                location.assign('/activity/queue');
                return y;
            }
            """);
        Assert.True(target > 1000, $"The page should have been tall enough to scroll, but scrolled to {target}px.");

        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/activity/queue$"));
        await page.GoBackAsync();

        await page.WaitForFunctionAsync("t => Math.abs(window.scrollY - t) < 5", target, new() { Timeout = 10000 });
    }

    /// <summary>A filter clicked on another page opens a new list, so the position left on the previous one must not
    /// come back; the new list's own position still does.</summary>
    [Fact]
    public async Task OpeningAClickedStudio_StartsAtTheTop_AndIsRestoredAfterThat()
    {
        const string studio = "E2E Scroll Studio";
        await DbSeeding.SeedManyMoviesAsync(fixture.DbFactory, 300, "E2E-STUDIOTOP", MovieStatus.Got);
        await using (var db = await fixture.DbFactory.CreateDbContextAsync())
        {
            await db.Movies.Where(m => m.Code.StartsWith("E2E-STUDIOTOP"))
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.MetaStudio, studio));
        }
        // The other flows share the app, and its cached statistics.
        fixture.App.Services.GetRequiredService<MovieChangeNotifier>().NotifyChanged();
        var page = await fixture.NewPageAsync();
        await page.SetViewportSizeAsync(1280, 720);

        await page.GotoInteractiveAsync("/");
        // Less than a window away from the top and far from it: only the latter moves the window's start too.
        foreach (var left in new[] { 700, 6000 })
        {
            await WaitForGridAsync(page);
            await ScrollGridAsync(page, "movies", left);

            await page.EvaluateAsync("Blazor.navigateTo('/system/statistics?view=library')");
            await RecordScrollAsync(page, "/");
            await page.GetByRole(AriaRole.Button, new() { NameRegex = new(studio) }).First.ClickAsync();

            // The address is cleaned once the filter is applied.
            await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/$"));
            await WaitForGridAsync(page);
            await AssertStayedAtTopAsync(page);
        }

        await ScrollGridAsync(page, "movies", 3000);
        await page.EvaluateAsync("Blazor.navigateTo('/activity/queue')");
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/activity/queue$"));
        await page.GoBackAsync();
        await page.WaitForFunctionAsync("() => Math.abs(window.scrollY - 3000) < 5", null, new() { Timeout = 10000 });
    }

    /// <summary>The same search again after scrolling its results, from another page and from the results themselves: the
    /// address alone doesn't tell it from going back to them, which does restore the position.</summary>
    [Fact]
    public async Task ANewHeaderSearch_StartsAtTheTop_AndIsRestoredOnBack()
    {
        const string prefix = "E2ESEARCHTOP";
        await DbSeeding.SeedManyMoviesAsync(fixture.DbFactory, 300, prefix, MovieStatus.Got);
        var page = await fixture.NewPageAsync();
        await page.SetViewportSizeAsync(1280, 720);
        await page.GotoInteractiveAsync("/activity/queue");

        async Task SearchAsync()
        {
            await page.Locator("input.search-input").FillAsync(prefix);
            // The address may match before the search as well as after it.
            await page.RunAndWaitForRequestFinishedAsync(() => page.Locator("input.search-input").PressAsync("Enter"),
                new() { Predicate = r => r.Url.Contains("newSearch=") });
            await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex($@"/\?q={prefix}$"));
            await WaitForGridAsync(page);
        }

        await SearchAsync();
        await ScrollGridAsync(page, "movies", 700);
        await page.EvaluateAsync("Blazor.navigateTo('/activity/queue')");
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/activity/queue$"));
        await page.GoBackAsync();
        await page.WaitForFunctionAsync("() => Math.abs(window.scrollY - 700) < 5", null, new() { Timeout = 10000 });

        await page.EvaluateAsync("Blazor.navigateTo('/activity/queue')");
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/activity/queue$"));
        await RecordScrollAsync(page, "/");
        await SearchAsync();
        await AssertStayedAtTopAsync(page);

        for (var i = 0; i < 3; i++)
        {
            await ScrollGridAsync(page, "movies", 700);
            await SearchAsync();
            await page.WaitForTimeoutAsync(600);
            Assert.Equal(0, await page.EvaluateAsync<double>("window.scrollY"));
        }
    }

    /// <summary>The open grid goes to the top while the page's own request is still running; its answer must not bring the
    /// old position back.</summary>
    [Fact]
    public async Task ASearchOnTheOpenMoviesPage_StaysAtTheTop_WhenTheResponseComesLater()
    {
        const string prefix = "E2ESEARCHOPEN";
        await DbSeeding.SeedManyMoviesAsync(fixture.DbFactory, 300, prefix, MovieStatus.Got);
        var page = await fixture.NewPageAsync();
        await page.SetViewportSizeAsync(1280, 720);
        await page.RouteAsync(url => url.Contains("newSearch="), async route =>
        {
            await Task.Delay(120);
            await route.ContinueAsync();
        });
        await page.GotoInteractiveAsync("/");
        await WaitForGridAsync(page);

        // Another text, then the same one.
        for (var i = 0; i < 2; i++)
        {
            await ScrollGridAsync(page, "movies", 700);
            await page.Locator("input.search-input").FillAsync(prefix);
            await page.RunAndWaitForRequestFinishedAsync(() => page.Locator("input.search-input").PressAsync("Enter"),
                new() { Predicate = r => r.Url.Contains("newSearch=") });
            await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex($@"/\?q={prefix}$"));
            await page.WaitForTimeoutAsync(600);
            Assert.Equal(0, await page.EvaluateAsync<double>("window.scrollY"));
        }
    }

    [Fact]
    public async Task OpeningAClickedCupSize_StartsTheActorsAtTheTop_AndIsRestoredAfterThat()
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        var actors = Enumerable.Range(0, 300).Select(i => new Actor { FirstName = $"Cuptop{i:D3}", LastName = "Zz", CupSize = "Q" }).ToList();
        db.Actors.AddRange(actors);
        await db.SaveChangesAsync();
        try
        {
            var page = await fixture.NewPageAsync();
            await page.SetViewportSizeAsync(1280, 720);
            await page.GotoInteractiveAsync("/actors");
            await WaitForGridAsync(page);
            await ScrollGridAsync(page, "actors", 700);
            await page.EvaluateAsync("Blazor.navigateTo('/system/statistics?view=actors')");
            await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/system/statistics"));

            await RecordScrollAsync(page, "/actors");
            // The address a click on the Cup size chart opens.
            await page.EvaluateAsync("Blazor.navigateTo('/actors?cup=Q')");
            await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/actors$"));
            await WaitForGridAsync(page);
            await AssertStayedAtTopAsync(page);

            await ScrollGridAsync(page, "actors", 900);
            await page.EvaluateAsync("Blazor.navigateTo('/activity/queue')");
            await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/activity/queue$"));
            await page.GoBackAsync();
            await page.WaitForFunctionAsync("() => Math.abs(window.scrollY - 900) < 5", null, new() { Timeout = 10000 });
        }
        finally
        {
            // The other flows share the database.
            db.Actors.RemoveRange(actors);
            await db.SaveChangesAsync();
        }
    }

    // The grid has started by the time its spacers are sized.
    private static Task WaitForGridAsync(IPage page) => page.WaitForFunctionAsync(
        "() => !!document.querySelector('.virtualized-grid > .virtualized-grid-spacer:last-child')?.style.height");

    private static async Task ScrollGridAsync(IPage page, string grid, int y)
    {
        await page.EvaluateAsync("y => window.scrollTo({ top: y, behavior: 'instant' })", y);
        await page.WaitForFunctionAsync($"y => Number(sessionStorage.getItem('javbuddy-{grid}-scroll-y')) === y", y);
    }

    // Every position the page passes through counts: a jump down and back up is visible too.
    private static Task RecordScrollAsync(IPage page, string path) => page.EvaluateAsync(
        """
        path => {
            window.maxGridScroll = 0;
            window.addEventListener('scroll', () => {
                if (location.pathname === path) window.maxGridScroll = Math.max(window.maxGridScroll, window.scrollY);
            });
        }
        """, path);

    private static async Task AssertStayedAtTopAsync(IPage page)
    {
        await page.WaitForTimeoutAsync(1000);
        Assert.Equal(0, await page.EvaluateAsync<double>("window.scrollY"));
        Assert.Equal(0, await page.EvaluateAsync<double>("window.maxGridScroll"));
        Assert.Equal("0", await page.Locator(".virtualized-grid-spacer").First.GetAttributeAsync("data-window-start"));
    }
}
