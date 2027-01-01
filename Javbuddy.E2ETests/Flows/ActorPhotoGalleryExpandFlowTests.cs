using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>"Show all" in an actor's photo gallery, which shares its grid with the Photos page
/// (<see cref="ActorPhotosLoadingTests"/>) but is cut to five rows before and has other sections around it.</summary>
[Collection(E2ECollection.Name)]
public class ActorPhotoGalleryExpandFlowTests(E2EFixture fixture)
{
    private const int PhotoCount = 1400;

    // The page is as tall as the whole gallery at once, whatever part of it is scrolled to.
    [Theory]
    [InlineData(1280, 900)]
    [InlineData(400, 800)]
    public Task ShowAll_HasItsFullHeightAtOnce_AndKeepsIt(int width, int height) => WithGalleryAsync(async page =>
    {
        await page.SetViewportSizeAsync(width, height);
        var collapsed = await GridHeightAsync(page);
        await ExpandAsync(page);
        var expanded = await GridHeightAsync(page);
        Assert.True(expanded > collapsed * 10);

        foreach (var position in new[] { 1, 0.4, 0.8 })
        {
            var scrolledTo = await ScrollInGalleryAsync(page, position);
            await WaitForTilesOnScreenAsync(page);
            Assert.Equal(expanded, await GridHeightAsync(page), 1.0);
            Assert.Equal(scrolledTo, await page.EvaluateAsync<double>("() => window.scrollY"), 1.0);
            Assert.InRange(await page.Locator(".actor-photo-gallery .actor-photo-tile").CountAsync(), 10, 400);
        }

        await page.GetByRole(AriaRole.Button, new() { Name = "Show fewer photos" }).ClickAsync();
        await page.WaitForFunctionAsync(
            "height => Math.abs(document.querySelector('.actor-photo-gallery .actor-photos-timeline').getBoundingClientRect().height - height) < 1", collapsed);
    });

    // The server renders the gallery as it was left, or the page would be too short to scroll back to where it was.
    [Theory]
    [InlineData(0)]
    [InlineData(40)] // the filmography restores the page's scroll position
    public Task Reload_KeepsTheGalleryExpanded_AndThePlace(int movies) => WithGalleryAsync(async page =>
    {
        await ExpandAsync(page);
        var expanded = await GridHeightAsync(page);
        foreach (var position in new[] { 0.6, 0.2 })
        {
            await ScrollInGalleryAsync(page, position);
            await WaitForTilesOnScreenAsync(page);
            await page.WaitForTimeoutAsync(600); // The place is saved every 250 ms.
            var left = await page.EvaluateAsync<string>(TopPhoto);

            await page.ReloadAsync();
            await page.Locator(".actor-photos-timeline[data-grid-running]").WaitForAsync();
            await page.WaitForTimeoutAsync(300);

            Assert.Equal(expanded, await GridHeightAsync(page), 1.0);
            Assert.Equal(left, await page.EvaluateAsync<string>(TopPhoto));
        }

        await page.GetByRole(AriaRole.Button, new() { Name = "Show fewer photos" }).ClickAsync();
        await Expect(page.Locator(".actor-photo-gallery .is-limited")).ToHaveCountAsync(1);
        await page.WaitForTimeoutAsync(600);
        await page.ReloadAsync();
        await page.Locator(".actor-photos-timeline[data-grid-running]").WaitForAsync();
        await Expect(page.Locator(".actor-photo-gallery .is-limited")).ToHaveCountAsync(1);
    }, movies: movies);

    // From one actor's page to another the circuit stays, unlike on the way to any other page.
    [Fact]
    public async Task GoingBackFromAnotherActor_KeepsTheGalleryExpanded_AndThePlace()
    {
        var other = await DbSeeding.SeedActorAsync(fixture.DbFactory, "GalleryOther");
        await DbSeeding.SeedActorPhotosAsync(fixture.DbFactory, other.Id, 60, [(Guid.NewGuid(), 1)]);
        try
        {
            await WithGalleryAsync(async page =>
            {
                await ExpandAsync(page);
                await ScrollInGalleryAsync(page, 0.6);
                await WaitForTilesOnScreenAsync(page);
                await page.WaitForTimeoutAsync(600); // The place is saved every 250 ms.
                var left = await page.EvaluateAsync<string>(TopPhoto);

                await page.EvaluateAsync("Blazor.navigateTo('/actors/GalleryOther')");
                await Expect(page.Locator(".actor-photo-count")).ToHaveTextAsync("(60)");
                await page.Locator(".actor-photo-gallery .is-limited[data-grid-running]").WaitForAsync();
                await page.WaitForTimeoutAsync(600);
                await page.GoBackAsync();

                await Expect(page.Locator(".actor-photo-count")).ToHaveTextAsync($"({PhotoCount})");
                await Expect(page.Locator(".actor-photo-gallery .actor-photos-timeline:not(.is-limited)")).ToHaveCountAsync(1);
                await page.WaitForFunctionAsync($"left => ({TopPhoto})() === left", left, new() { Timeout = 5000 });
            }, movies: 40);
        }
        finally
        {
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            await db.Actors.Where(a => a.Id == other.Id).ExecuteDeleteAsync();
        }
    }

    // Creating an album selects it, and an empty selection removes the grid. Back in All there is a new one.
    [Fact]
    public Task ShowAll_StillFollowsTheScrolling_AfterTheGridIsRebuilt() => WithGalleryAsync(async page =>
    {
        await ExpandAsync(page);
        var gallery = page.Locator(".actor-photo-gallery");
        await gallery.GetByRole(AriaRole.Button, new() { Name = "Albums", Exact = true }).ClickAsync();
        await gallery.GetByPlaceholder("New album name").FillAsync("Empty");
        await gallery.GetByRole(AriaRole.Button, new() { Name = "Create", Exact = true }).ClickAsync();
        await Expect(gallery.GetByText("No photos in this selection yet.")).ToBeVisibleAsync();

        await gallery.GetByRole(AriaRole.Button, new() { Name = $"All ({PhotoCount})" }).ClickAsync();
        await WaitUntilMeasuredAsync(page);
        await ScrollInGalleryAsync(page, 1);
        await WaitForTilesOnScreenAsync(page);
    });

    // A call to .NET made while the connection is down never gets an answer.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task LostConnection_CatchesUpAfterReconnecting(bool resized)
    {
        var connection = new CircuitConnection();
        return WithGalleryAsync(async page =>
        {
            await ExpandAsync(page);
            var expanded = await GridHeightAsync(page);

            await connection.CloseAsync();
            if (resized) await page.SetViewportSizeAsync(700, 900);
            else await ScrollInGalleryAsync(page, 1);
            await Expect(page.Locator("#components-reconnect-modal")).ToBeVisibleAsync();
            await page.WaitForTimeoutAsync(300);
            connection.Restore();
            await Expect(page.Locator("#components-reconnect-modal")).Not.ToBeVisibleAsync(new() { Timeout = 20000 });

            if (resized)
            {
                // Narrower rows hold fewer photos.
                await page.WaitForFunctionAsync(
                    "height => document.querySelector('.actor-photo-gallery .actor-photos-timeline').getBoundingClientRect().height > height * 1.5", expanded);
                await ScrollInGalleryAsync(page, 0.5);
            }
            await WaitForTilesOnScreenAsync(page);
        }, connection);
    }

    // The movies are below the photos: a resize changes the photos' height above them by thousands of pixels.
    [Theory]
    [InlineData(150)] // just past the gallery
    [InlineData(700)] // among the movies
    public Task Resize_WhileLookingBelowTheGallery_StaysThere(int below) => WithGalleryAsync(async page =>
    {
        await ExpandAsync(page);
        const string gridBottom = "() => document.querySelector('.actor-photo-gallery .actor-photos-timeline').getBoundingClientRect().bottom";
        var bottom = await page.EvaluateAsync<double>(gridBottom);
        await page.EvaluateAsync("top => window.scrollBy({ top, behavior: 'instant' })", bottom + below);
        await page.WaitForTimeoutAsync(300);
        Assert.Equal(-below, await page.EvaluateAsync<double>(gridBottom), 1.0);
        var expanded = await GridHeightAsync(page);

        await page.SetViewportSizeAsync(1000, 900);

        await page.WaitForFunctionAsync(
            "height => document.querySelector('.actor-photo-gallery .actor-photos-timeline').getBoundingClientRect().height > height * 1.1", expanded);
        await page.WaitForTimeoutAsync(300);
        Assert.Equal(-below, await page.EvaluateAsync<double>(gridBottom), 5.0);
    }, movies: 40);

    private async Task WithGalleryAsync(Func<IPage, Task> test, CircuitConnection? connection = null, int movies = 0)
    {
        const string codePrefix = "GALEXPAND";
        fixture.ResetFakes();
        var actor = await DbSeeding.SeedActorAsync(fixture.DbFactory, "GalleryExpand");
        await DbSeeding.SeedActorPhotosAsync(fixture.DbFactory, actor.Id, PhotoCount,
            [(Guid.NewGuid(), 0.75), (Guid.NewGuid(), 1.5), (Guid.NewGuid(), 1)]);
        if (movies > 0)
        {
            await DbSeeding.SeedManyMoviesAsync(fixture.DbFactory, movies, codePrefix);
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            var movieIds = await db.Movies.Where(m => m.Code.StartsWith(codePrefix + "-")).Select(m => m.Id).ToListAsync();
            db.MovieActors.AddRange(movieIds.Select(id => new MovieActor { MovieId = id, ActorId = actor.Id }));
            await db.SaveChangesAsync();
        }
        try
        {
            var page = await fixture.NewPageAsync();
            if (connection is not null) await connection.AttachAsync(page);
            var errors = new System.Collections.Concurrent.ConcurrentQueue<string>();
            page.PageError += (_, error) => errors.Enqueue(error);
            await page.SetViewportSizeAsync(1280, 900);
            // Above the movies, whatever the default order.
            await page.Context.AddCookiesAsync([new() { Name = "ls-actor-detail-sections", Value = "Photos%2CMovies", Url = fixture.App.ServerAddress }]);
            await page.GotoInteractiveAsync($"/actors/{Uri.EscapeDataString($"{actor.LastName} {actor.FirstName}".Trim())}");
            await WaitUntilMeasuredAsync(page);

            await test(page);

            await page.AssertNoBlazorErrorAsync();
            Assert.Empty(errors);
        }
        finally
        {
            await fixture.CloseOpenPagesAsync();
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            await db.Movies.Where(m => m.Code.StartsWith(codePrefix + "-")).ExecuteDeleteAsync();
            await db.Actors.Where(a => a.Id == actor.Id).ExecuteDeleteAsync();
        }
    }

    private const string TopPhoto = """
        () => {
            const tile = [...document.querySelectorAll('.actor-photo-gallery .actor-photo-tile')].find(t => t.getBoundingClientRect().top >= 0);
            return tile && `${tile.querySelector('img').dataset.src} at ${Math.round(tile.getBoundingClientRect().top)}`;
        }
        """;

    private static Task WaitUntilMeasuredAsync(IPage page) =>
        page.Locator(".actor-photo-gallery .actor-photos-timeline[data-window-top]").WaitForAsync();

    private static async Task ExpandAsync(IPage page)
    {
        var showAll = page.GetByRole(AriaRole.Button, new() { Name = $"Show all {PhotoCount} photos" });
        await showAll.ScrollIntoViewIfNeededAsync();
        var scrolledTo = await page.EvaluateAsync<double>("() => window.scrollY");
        await showAll.ClickAsync();
        await Expect(page.Locator(".actor-photo-gallery .actor-photos-timeline:not(.is-limited)")).ToHaveCountAsync(1);
        // The photos that were on screen stay there; the browser would rather keep the button below them in place.
        await page.WaitForTimeoutAsync(200);
        Assert.Equal(scrolledTo, await page.EvaluateAsync<double>("() => window.scrollY"), 1.0);
    }

    private static Task<double> GridHeightAsync(IPage page) => page.EvaluateAsync<double>(
        "() => document.querySelector('.actor-photo-gallery .actor-photos-timeline').getBoundingClientRect().height");

    private static Task<double> ScrollInGalleryAsync(IPage page, double position) => page.EvaluateAsync<double>("""
        position => {
            const grid = document.querySelector('.actor-photo-gallery .actor-photos-timeline').getBoundingClientRect();
            window.scrollBy({ top: grid.top + (grid.height - innerHeight) * position, behavior: 'instant' });
            return window.scrollY;
        }
        """, position);

    // Tiles at several heights of the screen, not reserved space.
    private static Task WaitForTilesOnScreenAsync(IPage page) => page.WaitForFunctionAsync("""
        () => {
            const tiles = [...document.querySelectorAll('.actor-photo-gallery .actor-photo-tile')].map(tile => tile.getBoundingClientRect());
            return [0.15, 0.5, 0.85].every(at => tiles.some(r => r.top <= innerHeight * at + 5 && r.bottom >= innerHeight * at - 5));
        }
        """);
}
