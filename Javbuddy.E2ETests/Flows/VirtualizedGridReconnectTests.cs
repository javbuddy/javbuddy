using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>The shared VirtualizedGrid after the circuit's connection was lost and came back (#475), on the Missing
/// page. A call the connection drops under never gets an answer, neither one in flight nor one sent before Blazor
/// notices.</summary>
[Collection(E2ECollection.Name)]
public class VirtualizedGridReconnectTests(E2EFixture fixture)
{
    private const string CodePrefix = "E2E-RECONNECT";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LostConnection_LoadsTheCurrentPosition_AfterReconnecting(bool duringACall)
    {
        fixture.ResetFakes();
        await DbSeeding.SeedManyMoviesAsync(fixture.DbFactory, 1500, CodePrefix, MovieStatus.Missing);
        try
        {
            var connection = new CircuitConnection();
            var page = await fixture.NewPageAsync();
            await connection.AttachAsync(page);
            await page.SetViewportSizeAsync(1280, 720);
            await page.GotoInteractiveAsync("/missing");
            await page.WaitForFunctionAsync("() => !!document.querySelector('.virtualized-grid > .virtualized-grid-spacer:last-child')?.style.height");
            await WaitForRowsOnScreenAsync(page);

            if (duringACall)
            {
                var sent = connection.DropRepliesUntilSent("SetVisibleRange");
                await ScrollToAsync(page, 0.3);
                await sent;
            }
            await connection.CloseAsync();
            await Expect(page.Locator("#components-reconnect-modal")).ToBeVisibleAsync();
            await ScrollToAsync(page, 0.8);
            // The grid looks at the scroll position a frame later; it has to do that while the connection is still down.
            await page.EvaluateAsync("() => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(() => setTimeout(r, 100))))");
            connection.Restore();
            await Expect(page.Locator("#components-reconnect-modal")).Not.ToBeVisibleAsync(new() { Timeout = 20000 });

            await WaitForRowsOnScreenAsync(page);
            // And it goes on loading from there.
            await ScrollToAsync(page, 0.1);
            await WaitForRowsOnScreenAsync(page);
        }
        finally
        {
            await fixture.CloseOpenPagesAsync();
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            await db.Movies.Where(m => m.Code!.StartsWith(CodePrefix)).ExecuteDeleteAsync();
        }
    }

    // The script's answer is lost, so it never starts by itself.
    [Fact]
    public async Task ConnectionLostWhileTheGridStarts_StartsItAfterReconnecting()
    {
        fixture.ResetFakes();
        await DbSeeding.SeedManyMoviesAsync(fixture.DbFactory, 1500, CodePrefix, MovieStatus.Missing);
        try
        {
            var connection = new CircuitConnection();
            var page = await fixture.NewPageAsync();
            await connection.AttachAsync(page);
            await page.SetViewportSizeAsync(1280, 720);
            var requested = new TaskCompletionSource();
            var release = new TaskCompletionSource();
            await page.RouteAsync(url => url.Contains("/VirtualizedGrid.", StringComparison.Ordinal) && url.EndsWith(".js", StringComparison.Ordinal), async route =>
            {
                requested.TrySetResult();
                await release.Task;
                await route.ContinueAsync();
            });
            await page.GotoInteractiveAsync("/missing");
            await requested.Task.WaitAsync(TimeSpan.FromSeconds(10));

            await connection.CloseAsync();
            await Expect(page.Locator("#components-reconnect-modal")).ToBeVisibleAsync();
            release.SetResult();
            // Long enough for the script to load and its answer to go nowhere.
            await Task.Delay(500);
            connection.Restore();
            await Expect(page.Locator("#components-reconnect-modal")).Not.ToBeVisibleAsync(new() { Timeout = 20000 });

            await page.WaitForFunctionAsync(
                "() => !!document.querySelector('.virtualized-grid > .virtualized-grid-spacer:last-child')?.style.height",
                null, new() { Timeout = 20000 });
            await ScrollToAsync(page, 0.8);
            await WaitForRowsOnScreenAsync(page);
        }
        finally
        {
            await fixture.CloseOpenPagesAsync();
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            await db.Movies.Where(m => m.Code!.StartsWith(CodePrefix)).ExecuteDeleteAsync();
        }
    }

    /// <summary>The real module with a stand-in for .NET, whose answers the test times.</summary>
    [Fact]
    public async Task LateAnswerToAGivenUpRequest_IsIgnored()
    {
        var page = await fixture.NewPageAsync();
        // Any page of this origin without Blazor.
        await page.GotoAsync("/js/app-shell.js");
        var calls = await page.EvaluateAsync<int[]>("""
            async () => {
                const settle = () => new Promise(r => requestAnimationFrame(() => requestAnimationFrame(() => setTimeout(r, 50))));
                const connection = state => document.dispatchEvent(new CustomEvent('components-reconnect-state-changed', { detail: { state } }));
                document.body.innerHTML = `<div id="wrapper"><div id="leading" data-window-start="0" data-window-count="10" data-total-count="5000"></div>
                    <div class="grid" style="display: grid; grid-template-columns: 1fr">${'<div class="card" style="height: 100px"></div>'.repeat(10)}</div><div id="trailing"></div></div>`;
                const answers = [];
                const dotNetRef = { invokeMethodAsync: () => new Promise(resolve => answers.push(resolve)) };
                const counts = [];
                const at = id => document.getElementById(id);
                const grid = await import('/Components/Shared/VirtualizedGrid.razor.js');
                grid.init('test', dotNetRef, at('wrapper'), at('leading'), at('trailing'),
                    { activePath: location.pathname, gridSelector: '.grid', cardSelector: '.card' });
                await settle();
                counts.push(answers.length);

                connection('show');
                window.scrollTo(0, 100000);
                await settle();
                counts.push(answers.length);

                connection('hide');
                await settle();
                counts.push(answers.length);

                // Another position now waits for the second request, and only for that one.
                window.scrollTo(0, 300000);
                await settle();
                answers[0]();
                await settle();
                counts.push(answers.length);

                answers[1]();
                await settle();
                counts.push(answers.length);
                grid.dispose('test');
                return counts;
            }
            """);

        // At the start; nothing while the connection is down; one after it is back; none for the late answer; the next.
        Assert.Equal([1, 1, 2, 2, 3], calls);
    }

    private static Task ScrollToAsync(IPage page, double position) =>
        page.EvaluateAsync("position => window.scrollTo({ top: (document.documentElement.scrollHeight - innerHeight) * position, behavior: 'instant' })", position);

    // Rows from the middle of the screen down, not a spacer.
    private static Task WaitForRowsOnScreenAsync(IPage page) => page.WaitForFunctionAsync("""
        () => {
            const rows = [...document.querySelectorAll('.missing-row-item')].map(row => row.getBoundingClientRect());
            return [0.5, 0.75, 0.95].every(at => rows.some(r => r.top <= innerHeight * at + 5 && r.bottom >= innerHeight * at - 5));
        }
        """, null, new() { Timeout = 15000 });
}
