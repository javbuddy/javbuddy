using System.Text.Json;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>An image viewer hides the page's scrollbar, which must not make the page behind it wider (#493): the
/// card grids would reflow and the scroll position would be lost. Playwright hides scrollbars in headless Chromium, so
/// these tests launch a browser of their own that shows them.</summary>
[Collection(E2ECollection.Name)]
public class ImageViewerScrollPositionFlowTests(E2EFixture fixture)
{
    private const string CodePrefix = "E2E-VIEWER";

    // A card moves up 2px while the pointer is over it.
    private const double Tolerance = 3;

    [Fact]
    public async Task OpeningAndClosingTheViewer_KeepsThePageWhereItWas()
    {
        await SeedCandidatesAsync(1200, sources: 6);
        try
        {
            await using var browser = await LaunchBrowserWithScrollbarsAsync();
            // At this width, the scrollbar's 15px are what keeps a sixth column from fitting.
            var page = await OpenDiscoverAsync(browser);
            await page.EvaluateAsync("() => window.scrollTo({ top: document.documentElement.scrollHeight * 0.9, behavior: 'instant' })");
            var card = await WaitForCardOnScreenAsync(page);

            var before = await MeasureAsync(page, card.Code);
            Assert.True(before.InnerWidth > before.ClientWidth, "The page's scrollbar should take up space.");

            await page.Mouse.ClickAsync(card.X, card.Y);
            await Expect(page.Locator(".gallery-lightbox")).ToBeVisibleAsync();
            var open = await MeasureAsync(page, card.Code);
            Assert.Equal(open.InnerWidth, open.ClientWidth);
            Assert.Equal(open.InnerWidth, open.ViewerWidth);
            AssertSamePlace(before, open);

            await page.Locator(".gallery-close-btn").ClickAsync();
            await Expect(page.Locator(".gallery-lightbox")).ToHaveCountAsync(0);
            var closed = await MeasureAsync(page, card.Code);
            Assert.Equal(before.ClientWidth, closed.ClientWidth);
            AssertSamePlace(before, closed);
            await Expect(page.Locator("#blazor-error-ui")).Not.ToBeVisibleAsync();
        }
        finally
        {
            await DeleteCandidatesAsync();
        }
    }

    [Fact]
    public async Task PageWithoutAScrollbar_ReservesNothing()
    {
        await SeedCandidatesAsync(1, sources: 1);
        try
        {
            await using var browser = await LaunchBrowserWithScrollbarsAsync();
            // Tall enough for the one card with room to spare.
            var page = await OpenDiscoverAsync(browser, height: 1300);
            var card = await WaitForCardOnScreenAsync(page);
            var before = await MeasureAsync(page, card.Code);
            Assert.Equal(before.InnerWidth, before.ClientWidth);

            await page.Mouse.ClickAsync(card.X, card.Y);
            await Expect(page.Locator(".gallery-lightbox")).ToBeVisibleAsync();
            var open = await MeasureAsync(page, card.Code);
            Assert.Equal("0px", await page.EvaluateAsync<string>("() => getComputedStyle(document.body).paddingRight"));
            AssertSamePlace(before, open);
        }
        finally
        {
            await DeleteCandidatesAsync();
        }
    }

    private static void AssertSamePlace(PageState expected, PageState actual)
    {
        Assert.True(
            actual.CardTop is { } top
            && Math.Abs(top - expected.CardTop!.Value) <= Tolerance
            && Math.Abs(actual.ScrollY - expected.ScrollY) <= Tolerance
            && Math.Abs(actual.ContentWidth - expected.ContentWidth) < 0.5
            && actual.Columns == expected.Columns,
            $"The page should not move.\nExpected: {expected}\nActual:   {actual}");
    }

    private Task<IBrowser> LaunchBrowserWithScrollbarsAsync()
    {
        var executablePath = Environment.GetEnvironmentVariable("PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH");
        return fixture.Browser.BrowserType.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            ExecutablePath = string.IsNullOrWhiteSpace(executablePath) ? null : executablePath,
            IgnoreDefaultArgs = ["--hide-scrollbars"],
        });
    }

    private async Task<IPage> OpenDiscoverAsync(IBrowser browser, int height = 900)
    {
        var page = await browser.NewPageAsync(new BrowserNewPageOptions
        {
            BaseURL = fixture.App.ServerAddress,
            ViewportSize = new ViewportSize { Width = 1366, Height = height },
        });
        await page.GotoInteractiveAsync("/movies/discover");
        // The grid's script has measured the live list once it has sized its spacers.
        await page.WaitForFunctionAsync("() => !!document.querySelector('.virtualized-grid > .virtualized-grid-spacer:last-child')?.style.height");
        return page;
    }

    /// <summary>A card whose cover is on screen, and where to click it. By position, because Playwright's own click
    /// may scroll the page first.</summary>
    private static async Task<CardOnScreen> WaitForCardOnScreenAsync(IPage page)
    {
        await SettleAsync(page);
        var card = await page.WaitForFunctionAsync("""
            () => {
                for (const card of document.querySelectorAll('.discover-candidate-card')) {
                    const cover = card.querySelector('.discover-candidate-cover');
                    const box = cover.getBoundingClientRect();
                    const x = box.left + box.width / 2, y = box.top + box.height / 2;
                    if (y > 0 && y < innerHeight && cover.contains(document.elementFromPoint(x, y))) {
                        return JSON.stringify({ Code: card.querySelector('.discover-candidate-code').textContent, X: x, Y: y });
                    }
                }
                return null;
            }
            """);
        return JsonSerializer.Deserialize<CardOnScreen>(await card.JsonValueAsync<string>())!;
    }

    private static async Task<PageState> MeasureAsync(IPage page, string code)
    {
        await SettleAsync(page);
        var state = await page.EvaluateAsync<string>("""
            code => {
                const card = [...document.querySelectorAll('.discover-candidate-card')]
                    .find(c => c.querySelector('.discover-candidate-code').textContent === code);
                return JSON.stringify({
                    InnerWidth: innerWidth,
                    ClientWidth: document.documentElement.clientWidth,
                    ContentWidth: document.querySelector('main').getBoundingClientRect().width,
                    ViewerWidth: document.querySelector('.gallery-lightbox')?.getBoundingClientRect().width ?? null,
                    ScrollY: scrollY,
                    CardTop: card?.getBoundingClientRect().top ?? null,
                    Columns: getComputedStyle(document.querySelector('.virtualized-grid .poster-grid')).gridTemplateColumns.split(' ').length,
                });
            }
            """, code);
        return JsonSerializer.Deserialize<PageState>(state)!;
    }

    /// <summary>Waits until the page has kept its height, scroll position and cards for 20 frames: a grid loads the
    /// cards for a new position or width over the circuit.</summary>
    private static Task SettleAsync(IPage page) => page.EvaluateAsync("""
        async () => {
            let last = '', same = 0;
            for (let frame = 0; frame < 600 && same < 20; frame++) {
                await new Promise(requestAnimationFrame);
                const first = document.querySelector('.discover-candidate-card');
                const now = [scrollY, document.documentElement.scrollHeight, first?.getBoundingClientRect().left,
                    ...[...document.querySelectorAll('.virtualized-grid-spacer')].map(s => s.dataset.windowStart + s.style.height)].join();
                same = now === last ? same + 1 : 0;
                last = now;
            }
        }
        """);

    private async Task SeedCandidatesAsync(int count, int sources)
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        var now = DateTime.UtcNow;
        db.DiscoveredMovieCandidates.AddRange(Enumerable.Range(0, count).Select(i => new DiscoveredMovieCandidate
        {
            Code = $"{CodePrefix}-{i:D4}",
            Title = $"Viewer release {i}",
            Studio = $"Viewer studio {i % sources}",
            SourceName = $"{CodePrefix}-{i % sources}",
            GalleryImageUrls = ["/icon-192.png"],
            ReleaseDate = now.Date.AddDays(-i),
            FirstSeenAt = now,
            LastSeenAt = now,
        }));
        await db.SaveChangesAsync();
    }

    private async Task DeleteCandidatesAsync()
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        await db.DiscoveredMovieCandidates.Where(c => c.Code.StartsWith(CodePrefix)).ExecuteDeleteAsync();
    }

    private sealed record CardOnScreen(string Code, float X, float Y);

    private sealed record PageState(
        double InnerWidth, double ClientWidth, double ContentWidth, double? ViewerWidth, double ScrollY, double? CardTop, int Columns);
}
