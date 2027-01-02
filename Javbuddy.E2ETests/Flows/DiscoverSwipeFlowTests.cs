using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.MovieDiscovery;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>Discover's swipe view in a real browser: dragging with the mouse and a finger, the keys, what fits a phone's
/// window, and that the last decision is saved when the page is left.</summary>
[Collection(E2ECollection.Name)]
public sealed class DiscoverSwipeFlowTests : IAsyncLifetime
{
    private const string Prefix = "E2ESWIPE";
    private const string LongTitle = "The Long Winter Journey Through Every Small Harbor Town on the Northern Coast, Extended Edition with Two Different Endings";
    private const string Picture = "<svg xmlns='http://www.w3.org/2000/svg' width='300' height='200'><path fill='#a35' d='M0 0h150v200H0z'/><path fill='#357' d='M150 0h150v200H150z'/></svg>";

    private readonly E2EFixture fixture;

    public DiscoverSwipeFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    /// <summary>Four releases, in the order of their codes; the second has the most to show.</summary>
    public async Task InitializeAsync()
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        db.DiscoveredMovieCandidates.AddRange(Enumerable.Range(1, 4).Select(i => new DiscoveredMovieCandidate
        {
            Code = Code(i),
            Title = i == 2 ? LongTitle : $"Release {i}",
            Studio = "Swipe Studio",
            SourceName = Prefix,
            CoverImageUrl = $"https://covers.example/{i}.svg",
            GalleryImageUrls = [.. Enumerable.Range(1, i == 3 ? 0 : i == 2 ? 20 : 10).Select(n => $"https://covers.example/{i}-{n}.svg")],
            ActressNames = i == 2 ? [.. Enumerable.Range(1, 8).Select(n => $"Sample Actress {n}")] : [],
            // Ahead of what other tests leave behind.
            ReleaseDate = new DateTime(2099, 12, 30 - i),
            FirstSeenAt = DateTime.UtcNow,
            LastSeenAt = DateTime.UtcNow,
        }));
        await db.SaveChangesAsync();
        // Off, its notice would take the cover's place on a phone.
        await SwitchDiscoveryAsync(true);
    }

    public async Task DisposeAsync()
    {
        // Leaving the page saves what it still holds: not while the rows go.
        await fixture.CloseOpenPagesAsync();
        await SwitchDiscoveryAsync(false);
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        await db.DiscoveredMovieCandidates.Where(c => c.Code.StartsWith(Prefix)).ExecuteDeleteAsync();
        await db.Movies.Where(m => m.Code.StartsWith(Prefix)).ExecuteDeleteAsync();
    }

    private async Task SwitchDiscoveryAsync(bool enabled)
    {
        using var scope = fixture.App.Services.CreateScope();
        var discovery = scope.ServiceProvider.GetRequiredService<IDiscoverySettingsService>();
        await discovery.SaveAsync((await discovery.GetSourcesAsync()).ToDictionary(source => source.SourceName, _ => enabled));
    }

    private static string Code(int number) => $"{Prefix}-{number:000}";

    [Fact]
    public async Task LeavingBeforeTheDeckIsBound_KeepsTheCircuitAlive()
    {
        // A phone starts with the swipe view.
        var page = await fixture.NewPhonePageAsync();
        await page.RouteAsync("https://covers.example/**", route => route.FulfillAsync(new() { ContentType = "image/svg+xml", Body = Picture }));
        await LeavingWhileAScriptStartsFlowTests.AssertCircuitSurvivesLeavingAsync(page, "/movies/discover", "bind");
    }

    private async Task<IPage> OpenAsync(bool phone, Action<string>? onImage = null)
    {
        var page = phone ? await fixture.NewPhonePageAsync() : await fixture.NewPageAsync(new() { ViewportSize = new() { Width = 1440, Height = 900 } });
        await page.RouteAsync("https://covers.example/**", route =>
        {
            onImage?.Invoke(new Uri(route.Request.Url).AbsolutePath);
            return route.FulfillAsync(new() { ContentType = "image/svg+xml", Body = Picture });
        });
        await page.GotoInteractiveAsync("/movies/discover");
        if (!phone) await page.Locator(".discover-view-toggle").GetByRole(AriaRole.Button, new() { Name = "Swipe" }).ClickAsync();
        await ExpectCurrentAsync(page, 1);
        return page;
    }

    private static Task ExpectCurrentAsync(IPage page, int number) =>
        Expect(page.Locator(".deck-details-code")).ToHaveTextAsync(Code(number));

    private async Task ExpectStatusAsync(int number, DiscoveredMovieStatus expected)
    {
        var code = Code(number);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        DiscoveredMovieStatus status;
        do
        {
            await Task.Delay(50);
            await using var db = await fixture.DbFactory.CreateDbContextAsync();
            status = (await db.DiscoveredMovieCandidates.AsNoTracking().SingleAsync(c => c.Code == code)).Status;
        } while (status != expected && DateTime.UtcNow < deadline);
        Assert.Equal(expected, status);
    }

    [Fact]
    public async Task OnADesktop_TheButtonsStayPutAndInView_WhateverTheRelease()
    {
        var page = await OpenAsync(phone: false);
        var cover = (await page.Locator(".deck-stage").BoundingBoxAsync())!;
        var toolbar = (await page.Locator(".discover-toolbar").BoundingBoxAsync())!;
        // As large as on the movie's page, and no gap beside the sidebar.
        Assert.Equal((340f, 510f, toolbar.X), (cover.Width, cover.Height, cover.X));
        var undo = page.Locator(".deck-undo-row .deck-undo");
        var message = page.Locator(".deck-undo-row span");
        var before = (await undo.BoundingBoxAsync())!;
        float? textEnd = null;
        Assert.True(before.Y + before.Height < cover.Y + cover.Height, "Undo should be in view wherever the cover is.");

        // 20 stills under a long title and cast, none, and 10.
        for (var number = 2; number <= 4; number++)
        {
            await page.Keyboard.PressAsync(number == 3 ? "ArrowLeft" : "ArrowUp");
            await ExpectCurrentAsync(page, number);
            var now = (await undo.BoundingBoxAsync())!;
            Assert.Equal((before.X, before.Y), (now.X, now.Y));
            var text = (await message.BoundingBoxAsync())!;
            Assert.Equal(textEnd ??= text.X + text.Width, text.X + text.Width);
            Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollHeight <= innerHeight"), $"Release {number} should fit the window.");
            Assert.False(await page.EvaluateAsync<bool>("() => [...document.querySelectorAll('.deck-stills, .deck-details')].some(e => /auto|scroll/.test(getComputedStyle(e).overflowY))"));
        }
    }

    [Fact]
    public async Task ADragLetGoOutsideTheDeck_IsOver()
    {
        var page = await OpenAsync(phone: false);
        var card = (await page.Locator(".deck-card.is-top").BoundingBoxAsync())!;
        var x = card.X + card.Width / 2;

        // Up and out, onto the heading, before it ever went sideways.
        await page.Mouse.MoveAsync(x, card.Y + 60);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(x, card.Y - 80, new() { Steps = 8 });
        await page.Mouse.UpAsync();

        // Nothing follows the pointer any more, and a click is only a click.
        await page.Mouse.MoveAsync(x + 250, card.Y + 60, new() { Steps = 8 });
        await page.Mouse.DownAsync();
        await page.Mouse.UpAsync();
        await Expect(page.Locator(".deck-card.is-top")).ToHaveCSSAsync("transform", "none");

        // The next drag still works, and doesn't make the page wider at the window's edge.
        await page.Mouse.MoveAsync(card.X + 10, card.Y + 60);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(1435, card.Y + 60, new() { Steps = 8 });
        Assert.Equal(1440, await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth"));
        await ExpectCurrentAsync(page, 1);
        await page.Mouse.UpAsync();
        await ExpectCurrentAsync(page, 2);
    }

    [Fact]
    public async Task ADraggedCard_GoesOverTheDetails()
    {
        var page = await OpenAsync(phone: false);
        var card = (await page.Locator(".deck-card.is-top").BoundingBoxAsync())!;
        var still = (await page.Locator(".deck-stills .fanart-thumb-btn").First.BoundingBoxAsync())!;
        var (x, y) = (card.X + card.Width / 2, still.Y + 20);

        await page.Mouse.MoveAsync(x, y);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(x + still.X - card.X, y, new() { Steps = 5 });

        Assert.True(await page.EvaluateAsync<bool>($"() => !!document.elementFromPoint({(int)still.X + 40}, {(int)y}).closest('.deck-card')"));
        await page.Mouse.UpAsync();
        await ExpectCurrentAsync(page, 2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhatComesNext_IsLoadedAhead_AndStillsOnlyWhereTheyShow(bool phone)
    {
        var requests = new System.Collections.Concurrent.ConcurrentBag<string>();
        var page = await OpenAsync(phone, requests.Add);

        // Every cover, with the first release still in front.
        await Expect(page.Locator(".deck-card img")).ToHaveCountAsync(4);
        await page.WaitForFunctionAsync("() => [...document.querySelectorAll('.deck-card img')].every(i => i.complete && !i.classList.contains('deck-pending'))");
        if (phone)
        {
            Assert.DoesNotContain(requests, url => url.Contains('-', StringComparison.Ordinal));
            await page.Locator(".deck-caption").ClickAsync();
        }

        // Then the second release's 20 stills, so they are there at once when it is its turn.
        for (var i = 0; i < 200 && requests.Count(url => url.Contains("/2-", StringComparison.Ordinal)) < 20; i++) await Task.Delay(50);
        Assert.Equal(20, requests.Count(url => url.Contains("/2-", StringComparison.Ordinal)));
        await ExpectCurrentAsync(page, 1);
        await Expect(page.Locator(".deck-pending")).ToHaveCountAsync(0);
    }

    private static async Task DragCardAsync(IPage page, float by)
    {
        var card = (await page.Locator(".deck-card.is-top").BoundingBoxAsync())!;
        var (x, y) = (card.X + card.Width / 2, card.Y + card.Height / 2);
        await page.Mouse.MoveAsync(x, y);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(x + by, y + 5, new() { Steps = 8 });
        await page.Mouse.UpAsync();
    }

    [Fact]
    public async Task TheMouseAndTheKeys_Decide_AndLeavingSavesTheLastOne()
    {
        var page = await OpenAsync(phone: false);

        // Not far enough: the card goes back.
        await DragCardAsync(page, 60);
        await Expect(page.Locator(".deck-card.is-top")).ToHaveCSSAsync("transform", "none");
        await ExpectCurrentAsync(page, 1);

        await DragCardAsync(page, 180);
        await ExpectCurrentAsync(page, 2);
        await ExpectStatusAsync(1, DiscoveredMovieStatus.New);

        await page.Keyboard.PressAsync("ArrowLeft");
        await ExpectCurrentAsync(page, 3);
        await ExpectStatusAsync(1, DiscoveredMovieStatus.Added);

        await page.Keyboard.PressAsync("z");
        await ExpectCurrentAsync(page, 2);
        await page.Keyboard.PressAsync("ArrowUp");
        await ExpectCurrentAsync(page, 3);
        // Typing isn't deciding.
        await page.GetByLabel("Filter by code, title or actress").PressAsync("ArrowLeft");
        await ExpectCurrentAsync(page, 3);
        await page.Locator(".deck-dismiss").ClickAsync();
        await ExpectCurrentAsync(page, 4);
        await page.AssertNoBlazorErrorAsync();

        await page.GotoAsync("/missing");

        await ExpectStatusAsync(3, DiscoveredMovieStatus.Dismissed);
        await ExpectStatusAsync(2, DiscoveredMovieStatus.New);

        // The view is remembered.
        await page.GotoInteractiveAsync("/movies/discover");
        await ExpectCurrentAsync(page, 2);
    }

    [Fact]
    public async Task OnAPhone_ItOpensByItself_AndAFingerSwipes()
    {
        var page = await OpenAsync(phone: true);

        await TouchDragAsync(page, -170);
        await ExpectCurrentAsync(page, 2);
        await TouchDragAsync(page, 170);
        await ExpectCurrentAsync(page, 3);
        await ExpectStatusAsync(1, DiscoveredMovieStatus.Dismissed);

        await page.GetByRole(AriaRole.Button, new() { Name = "Undo last" }).First.ClickAsync();
        await ExpectCurrentAsync(page, 2);
        await page.GetByRole(AriaRole.Button, new() { Name = "Show as grid" }).ClickAsync();
        await Expect(page.Locator(".discover-candidate-card").First).ToContainTextAsync(Code(2));
        await page.AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task OnAPhone_CoverAndButtonsFitTheWindow_AndStayPutWithALongTitle()
    {
        var page = await OpenAsync(phone: true);
        var before = await BoxesAsync(page);
        Assert.True(before[1] <= 844, $"The buttons should be in the window, but end at {before[1]}.");
        Assert.True(before[0] >= 280, $"The cover should use the window, but is {before[0]} wide.");

        await page.Locator(".deck-bar [data-deck-move='Skip']").ClickAsync();
        await ExpectCurrentAsync(page, 2);

        Assert.Equal(before, await BoxesAsync(page));
        Assert.Equal(390, await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth"));
        await Expect(page.Locator(".deck-caption-more")).ToHaveTextAsync("+7");

        Assert.True(await page.EvaluateAsync<bool>("() => document.documentElement.scrollHeight <= innerHeight"), "There is nothing under the buttons to scroll to.");

        // The panel leaves the buttons free, and a still opens over the whole window.
        await page.Locator(".deck-caption").ClickAsync();
        await Expect(page.Locator(".deck-details-title")).ToBeVisibleAsync();
        await Expect(page.Locator(".deck-details-title")).ToHaveTextAsync(LongTitle);
        var panel = (await page.Locator(".deck-details").BoundingBoxAsync())!;
        var add = (await page.Locator(".deck-add").BoundingBoxAsync())!;
        Assert.True(panel.Y + panel.Height <= add.Y + 1, "The panel should end above the buttons.");
        await page.Locator(".deck-stills .fanart-thumb-btn").First.ClickAsync();
        var viewer = (await page.Locator(".gallery-lightbox").BoundingBoxAsync())!;
        Assert.Equal((0f, 0f, 390f, 844f), (viewer.X, viewer.Y, viewer.Width, viewer.Height));
        Assert.True(await page.EvaluateAsync<bool>("() => !!document.elementFromPoint(195, 20).closest('.gallery-lightbox')"), "The viewer should cover the app's header.");
    }

    /// <summary>The cover's width and where it and the buttons end.</summary>
    private static async Task<float[]> BoxesAsync(IPage page)
    {
        var cover = (await page.Locator(".deck-stage").BoundingBoxAsync())!;
        var actions = (await page.Locator(".deck-actions").BoundingBoxAsync())!;
        return [cover.Width, actions.Y + actions.Height, cover.Y + cover.Height];
    }

    private static async Task TouchDragAsync(IPage page, float by)
    {
        var card = (await page.Locator(".deck-card.is-top").BoundingBoxAsync())!;
        var (x, y) = (card.X + card.Width / 2, card.Y + card.Height / 2);
        var cdp = await page.Context.NewCDPSessionAsync(page);
        Task SendAsync(string type, params object[] points) =>
            cdp.SendAsync("Input.dispatchTouchEvent", new Dictionary<string, object> { ["type"] = type, ["touchPoints"] = points });

        await SendAsync("touchStart", new Dictionary<string, object> { ["x"] = x, ["y"] = y });
        for (var i = 1; i <= 8; i++) await SendAsync("touchMove", new Dictionary<string, object> { ["x"] = x + by * i / 8, ["y"] = y });
        Assert.Equal(390, await page.EvaluateAsync<int>("() => document.documentElement.scrollWidth"));
        await SendAsync("touchEnd");
    }
}
