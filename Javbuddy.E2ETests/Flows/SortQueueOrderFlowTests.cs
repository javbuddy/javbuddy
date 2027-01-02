using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>The waiting sorts on Activity &gt; Queue are put in order by dragging, with the keyboard and with a finger. The
/// worker that sorts them is stopped meanwhile, so they keep waiting.</summary>
[Collection(E2ECollection.Name)]
public sealed class SortQueueOrderFlowTests : IAsyncLifetime
{
    private const int Count = 30;
    private readonly E2EFixture fixture;

    public SortQueueOrderFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    private IHostedService Worker => fixture.App.Services.GetServices<IHostedService>().OfType<SortQueueWorker>().Single();

    private static string Code(int i) => $"E2EORDER-{i:00}";

    public async Task InitializeAsync()
    {
        await Worker.StopAsync(CancellationToken.None);
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        for (var i = 0; i <= Count; i++)
        {
            var hash = $"e2eorder{i:00}";
            fixture.FakeQBittorrent.Torrents.Add(new QBittorrentTorrentDto { Hash = hash, Name = Code(i), State = "stoppedUP", Progress = 1, Tags = Code(i) });
            db.QueuedSorts.Add(new QueuedSort
            {
                TorrentDownload = new TorrentDownload
                {
                    Movie = new Movie { Code = Code(i), MetaTitle = $"Movie {i}", Status = MovieStatus.Missing },
                    MovieCode = Code(i),
                    ReleaseTitle = $"{Code(i)} 1080p",
                    Hash = hash,
                    Status = TorrentDownloadStatus.Completed,
                },
                JavinizerJobId = $"e2eorder-{i}",
                Destination = "/media",
                Position = 1000 + i,
                Stage = i == 0 ? SortStage.Organizing : SortStage.Waiting,
            });
        }
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        await db.QueuedSorts.Where(s => s.TorrentDownload!.MovieCode.StartsWith("E2EORDER-")).ExecuteDeleteAsync();
        await db.TorrentDownloads.Where(d => d.MovieCode.StartsWith("E2EORDER-")).ExecuteDeleteAsync();
        await db.Movies.Where(m => m.Code.StartsWith("E2EORDER-")).ExecuteDeleteAsync();
        fixture.App.Services.GetRequiredService<TorrentChangeNotifier>().NotifyChanged();
        await Worker.StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task LeavingBeforeTheListIsBound_KeepsTheCircuitAlive() =>
        await LeavingWhileAScriptStartsFlowTests.AssertCircuitSurvivesLeavingAsync(await fixture.NewPageAsync(), "/activity/queue", "bindWaitingSorts");

    private async Task ExpectOrderAsync(IPage page, params int[] first)
    {
        for (var i = 0; i < first.Length; i++) await Expect(page.Locator(".waiting-sort").Nth(i)).ToHaveAttributeAsync("aria-label", Code(first[i]));
        await Expect(page.Locator(".waiting-sort[style*='transform'], .dragging")).ToHaveCountAsync(0);
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        for (var attempt = 0; ; attempt++)
        {
            var saved = await db.QueuedSorts.Where(s => s.Stage == SortStage.Waiting).OrderBy(s => s.Position).Select(s => s.TorrentDownload!.MovieCode).Take(first.Length).ToListAsync();
            if (saved.SequenceEqual(first.Select(Code))) return;
            Assert.True(attempt < 50, $"Saved order: {string.Join(", ", saved)}");
            await Task.Delay(100);
        }
    }

    private static async Task<(float X, float Y)> GripAsync(IPage page, int i)
    {
        var box = (await page.Locator($".waiting-sort[aria-label='{Code(i)}'] .waiting-sort-grip").BoundingBoxAsync())!;
        return (box.X + box.Width / 2, box.Y + box.Height / 2);
    }

    private static async Task<IPage> OpenAsync(IPage page)
    {
        await page.GotoInteractiveAsync("/activity/queue");
        await Expect(page.Locator(".waiting-sort")).ToHaveCountAsync(Count);
        // The script that listens for the drag loads after the first render.
        await Expect(page.Locator(".waiting-sorts[data-sortable]")).ToHaveCountAsync(1, new() { Timeout = 5000 });
        return page;
    }

    [Fact]
    public async Task ARow_IsMovedByDragging_WithTheKeyboard_AndToTheTop()
    {
        var page = await OpenAsync(await fixture.NewPageAsync());

        var from = await GripAsync(page, 1);
        var to = await GripAsync(page, 3);
        await page.Mouse.MoveAsync(from.X, from.Y);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(to.X, to.Y, new() { Steps = 6 });
        await Expect(page.Locator(".waiting-sort.dragging")).ToHaveAttributeAsync("aria-label", Code(1));
        await page.Mouse.UpAsync();
        await ExpectOrderAsync(page, 2, 3, 1, 4);

        // Escape puts it back.
        from = await GripAsync(page, 2);
        await page.Mouse.MoveAsync(from.X, from.Y);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(from.X, from.Y + 150, new() { Steps = 4 });
        await page.Keyboard.PressAsync("Escape");
        await page.Mouse.UpAsync();
        await ExpectOrderAsync(page, 2, 3, 1, 4);

        var grip = page.Locator($".waiting-sort[aria-label='{Code(3)}'] .waiting-sort-grip");
        await grip.FocusAsync();
        await page.Keyboard.PressAsync("ArrowDown");
        await ExpectOrderAsync(page, 2, 1, 3, 4);
        await Expect(grip).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("ArrowUp");
        await ExpectOrderAsync(page, 2, 3, 1, 4);

        // Faster than each can be saved.
        await grip.FocusAsync();
        for (var i = 0; i < 4; i++) await page.Keyboard.PressAsync("ArrowDown");
        await ExpectOrderAsync(page, 2, 1, 4, 5, 6, 3);
        await Expect(grip).ToBeFocusedAsync();

        var toTop = page.GetByRole(AriaRole.Button, new() { Name = $"Move {Code(4)} to top" });
        await toTop.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        await ExpectOrderAsync(page, 4, 2, 1, 5);
        await Expect(toTop).ToBeFocusedAsync();
        await page.AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task DraggingToTheEdgeOfTheWindow_ScrollsThePage()
    {
        var page = await OpenAsync(await fixture.NewPageAsync(new() { ViewportSize = new() { Width = 1200, Height = 600 } }));

        var from = await GripAsync(page, 1);
        await page.Mouse.MoveAsync(from.X, from.Y);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(from.X, 595, new() { Steps = 6 });
        await page.WaitForFunctionAsync("() => { const r = [...document.querySelectorAll('.waiting-sort')].at(-1).getBoundingClientRect(); return scrollY > 300 && r.bottom <= innerHeight; }", null, new() { Timeout = 8000 });
        await page.Mouse.UpAsync();

        await Expect(page.Locator(".waiting-sort").Last).ToHaveAttributeAsync("aria-label", Code(1));
        await ExpectOrderAsync(page, 2, 3);
    }

    /// <summary>Blazor scrolled to the focused handle while the row still had the shift of the drag, added to its new place.</summary>
    [Fact]
    public async Task DroppingARow_LeavesAScrolledPageWhereItIs()
    {
        var page = await OpenAsync(await fixture.NewPageAsync(new() { ViewportSize = new() { Width = 1200, Height = 600 } }));
        var from = await GripAsync(page, 2);
        await page.Mouse.MoveAsync(from.X, from.Y);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(from.X, 595, new() { Steps = 6 });
        await page.WaitForFunctionAsync("() => scrollY > 200", null, new() { Timeout = 8000 });
        // Away from the edge, so that it stops scrolling.
        await page.Mouse.MoveAsync(from.X, 500, new() { Steps = 3 });
        await page.EvaluateAsync("async () => { for (let i = 0; i < 5; i++) await new Promise(requestAnimationFrame); }");
        var place = await page.EvaluateAsync<double>("() => scrollY");

        await page.Mouse.UpAsync();

        await Expect(page.Locator(".visually-hidden[role=status]").Filter(new() { HasText = $"{Code(2)} is now number" })).ToHaveCountAsync(1);
        await ExpectOrderAsync(page, 1, 3);
        await page.EvaluateAsync("async () => { for (let i = 0; i < 10; i++) await new Promise(requestAnimationFrame); }");
        Assert.Equal(place, await page.EvaluateAsync<double>("() => scrollY"), 2.0);
        await Expect(page.Locator($".waiting-sort[aria-label='{Code(2)}'] .waiting-sort-grip")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task HoldingARowPickedUpNearTheEdge_DoesNotScroll()
    {
        var page = await OpenAsync(await fixture.NewPageAsync(new() { ViewportSize = new() { Width = 1200, Height = 480 } }));
        var from = await GripAsync(page, 2);
        Assert.True(from.Y > 400, $"The row should be near the edge, but is at {from.Y}.");

        await page.Mouse.MoveAsync(from.X, from.Y);
        await page.Mouse.DownAsync();
        await Expect(page.Locator(".waiting-sort.dragging")).ToHaveCountAsync(1);
        await page.EvaluateAsync("async () => { for (let i = 0; i < 20; i++) await new Promise(requestAnimationFrame); }");

        Assert.Equal(0, await page.EvaluateAsync<double>("() => scrollY"));
        await page.Mouse.UpAsync();
        await ExpectOrderAsync(page, 1, 2, 3);
    }

    [Fact]
    public async Task OnAPhone_AFingerOnTheHandleMovesTheRow()
    {
        var page = await OpenAsync(await fixture.NewPhonePageAsync());
        await page.Locator(".waiting-sort").First.ScrollIntoViewIfNeededAsync();
        await page.EvaluateAsync("scrollTo(0, document.querySelector('.waiting-sorts').getBoundingClientRect().top + scrollY - 200)");
        var from = await GripAsync(page, 1);
        var to = await GripAsync(page, 2);

        var cdp = await page.Context.NewCDPSessionAsync(page);
        Task Touch(string type, float? y) => cdp.SendAsync("Input.dispatchTouchEvent", new Dictionary<string, object>
        {
            ["type"] = type,
            ["touchPoints"] = y is null ? Array.Empty<object>() : new object[] { new Dictionary<string, object> { ["x"] = from.X, ["y"] = y } },
        });
        await Touch("touchStart", from.Y);
        for (var i = 1; i <= 5; i++) await Touch("touchMove", from.Y + (to.Y - from.Y) * i / 5);
        await Touch("touchEnd", null);

        await ExpectOrderAsync(page, 2, 1, 3);
        Assert.False(await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth > innerWidth"));
    }

    [Fact]
    public async Task AFoldedGroup_StaysFoldedAfterAReload()
    {
        var page = await OpenAsync(await fixture.NewPageAsync());
        var toggle = page.Locator(".queue-group-sorting .queue-group-toggle");

        await toggle.ClickAsync();
        await Expect(page.Locator(".waiting-sort")).ToHaveCountAsync(0);
        await Expect(toggle).ToContainTextAsync($"{Code(0)} moving the files, {Count} waiting");

        await page.WaitForFunctionAsync("() => document.cookie.includes('activity-queue-view')");
        await page.ReloadAsync();
        await toggle.WaitForInteractiveAsync();
        await Expect(toggle).ToHaveAttributeAsync("aria-expanded", "false");
        await Expect(page.Locator(".waiting-sort")).ToHaveCountAsync(0);
    }
}
