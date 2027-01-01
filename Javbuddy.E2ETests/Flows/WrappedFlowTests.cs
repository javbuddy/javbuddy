using System.Buffers.Binary;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Javbuddy.Services.Images;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Statistics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

/// <summary>The yearly recap in a real browser: opening it, turning its cards, that each one fits its canvas, that a picture
/// that comes late is held back, saving a card, and what stands in for a year without a recap.</summary>
[Collection(E2ECollection.Name)]
public sealed class WrappedFlowTests : IAsyncLifetime
{
    private const string Prefix = "E2E-WRAP";
    private const int Movies = 12;

    private static readonly string[] Cards =
        ["opening", "time", "calendar", "clock", "months", "movies", "actors", "birthday", "clips", "taste", "discoveries", "library", "records", "viewer", "summary"];

    // The last one that is over, so the tests don't depend on the day they run on.
    private static readonly int Year = DateTime.Now.Year - 1;

    private const string Picture = "<svg xmlns='http://www.w3.org/2000/svg' width='60' height='90'><path fill='#789' d='M0 0h60v90H0z'/></svg>";

    private readonly E2EFixture fixture;

    public WrappedFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    /// <summary>A year with enough in it for every card.</summary>
    public async Task InitializeAsync()
    {
        static DateTime At(int year, int month, int day, int hour = 20) => new DateTime(year, month, day, hour, 0, 0, DateTimeKind.Local).ToUniversalTime();

        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        var actors = Enumerable.Range(1, 6).Select(i => new Actor { FirstName = $"{Prefix}{i}", LastName = "Sample", BirthDate = new DateTime(1995, 3, 10) }).ToList();
        var tags = new[] { "Drama", "Comedy" }.Select(name => new Tag { Name = $"{Prefix} {name}" }).ToList();
        var movies = Enumerable.Range(1, Movies).Select(i => new Movie
        {
            Code = $"{Prefix}-{i:00}",
            Status = MovieStatus.Got,
            LocalFileSizeBytes = 1000,
            FileAddedAt = At(Year, 1 + i % 6, i),
            MetaStudio = "Studio North",
            MediaDurationSeconds = 7200,
        }).ToList();
        db.AddRange([.. actors, .. tags, .. movies]);
        await db.SaveChangesAsync();
        db.AddRange(movies.Select((m, i) => new MovieActor { MovieId = m.Id, ActorId = actors[i % actors.Count].Id }));
        db.AddRange(movies.Select((m, i) => new MovieTag { MovieId = m.Id, TagId = tags[i % tags.Count].Id }));
        var scene = new Scene { MovieId = movies[0].Id, StartSeconds = 0, EndSeconds = 60, Title = "Opening scene" };
        db.Add(scene);
        await db.SaveChangesAsync();

        static MoviePlayback Play(Movie movie, DateTime at) => new() { MovieId = movie.Id, MovieCode = movie.Code, MovieSeconds = 7200, StartedAt = at, SecondsPlayed = 4000 };
        // The year before is recorded, too: without a history nothing could be called new.
        db.Add(new MoviePlayback { MovieCode = $"{Prefix}-OLD", MovieSeconds = 7200, StartedAt = At(Year - 1, 1, 2), SecondsPlayed = 4000 });
        db.AddRange(movies.SelectMany((m, i) => new[] { Play(m, At(Year, 1 + i, 5)), Play(m, At(Year, 1 + i, 6, 22)) }));
        // The birthday, which is also the day with the most movies.
        db.AddRange(movies.Take(4).Select((m, i) => Play(m, At(Year, 3, 10, 14 + 2 * i))));
        db.AddRange(Enumerable.Range(0, 12).Select(i => new MoviePlayback
        {
            MovieId = movies[0].Id,
            MovieCode = movies[0].Code,
            Kind = PlaybackKind.Scene,
            SceneId = scene.Id,
            ClipSeconds = 60,
            SecondsPlayed = 60,
            StartedAt = At(Year, 7, 1 + i),
        }));
        await db.SaveChangesAsync();
        await ForgetAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        await db.CachedImages.Where(i => i.Code.StartsWith(Prefix)).ExecuteDeleteAsync();
        await db.MoviePlaybacks.Where(p => p.MovieCode.StartsWith(Prefix)).ExecuteDeleteAsync();
        await db.Movies.Where(m => m.Code.StartsWith(Prefix)).ExecuteDeleteAsync();
        await db.Actors.Where(a => a.FirstName!.StartsWith(Prefix)).ExecuteDeleteAsync();
        await db.Tags.Where(t => t.Name.StartsWith(Prefix)).ExecuteDeleteAsync();
        await ForgetAsync();
    }

    private Task ForgetAsync() => fixture.App.Services.GetRequiredService<LibraryStatisticsCache>().ResetWatchedAsync(default);

    private async Task<IPage> NewPageAsync(bool phone = false, Func<string, Task>? beforePicture = null)
    {
        var page = phone ? await fixture.NewPhonePageAsync() : await fixture.NewPageAsync();
        await page.RouteAsync("**/image-cache/**", async route =>
        {
            if (beforePicture is not null) await beforePicture(route.Request.Url);
            await route.FulfillAsync(new() { ContentType = "image/svg+xml", Body = Picture });
        });
        return page;
    }

    private static async Task OpenAsync(IPage page, string card)
    {
        await page.GotoAsync($"/system/wrapped/{Year}?card={card}");
        await Expect(page.Locator($".wr-stage.wr-theme-{card} article")).ToBeVisibleAsync();
    }

    private static ILocator Shown(IPage page, string card) => page.Locator($".wr-stage.wr-theme-{card} article");

    [Fact]
    public async Task FromStatistics_TheStoryOpens_TurnsAndCloses()
    {
        var page = await NewPageAsync();
        await page.GotoInteractiveAsync("/system/statistics?view=watched");
        // The one featured depends on what other tests left in the current year.
        await page.Locator($".wrapped-banner a[href='/system/wrapped/{Year}']").ClickAsync();
        await Expect(Shown(page, "opening")).ToBeVisibleAsync();

        await page.Keyboard.PressAsync("ArrowRight");
        await Expect(Shown(page, "time")).ToBeVisibleAsync();
        // Clicked with the mouse, it doesn't keep the focus, which an arrow key would then outline.
        var segments = page.Locator(".gallery-progress-segment");
        await Expect(segments).ToHaveCountAsync(Cards.Length);
        await segments.Nth(3).ClickAsync();
        await Expect(Shown(page, Cards[3])).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("ArrowRight");
        await Expect(Shown(page, Cards[4])).ToBeVisibleAsync();
        Assert.Equal(0, await page.Locator(".gallery-progress-segment:focus").CountAsync());
        await Expect(page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex($"card={Cards[4]}$"));

        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator("#stats-panel-watched")).ToBeVisibleAsync();
        await page.GoBackAsync();
        await Expect(page.Locator(".wr-stage article")).ToBeVisibleAsync();
        await page.AssertNoBlazorErrorAsync();
    }

    // The words and pictures that stick out of the card, by name. Only the opening's wall of covers and the glow behind a card are meant to.
    private const string Outside = """
        () => {
            const card = document.querySelector('.wr-stage article');
            const room = card.getBoundingClientRect();
            const found = [];
            const check = (box, name) => {
                if (box.width && box.height && (box.left < room.left - 1 || box.right > room.right + 1 || box.top < room.top - 1 || box.bottom > room.bottom + 1)) found.push(name);
            };
            const walker = document.createTreeWalker(card, NodeFilter.SHOW_ELEMENT | NodeFilter.SHOW_TEXT);
            for (let node = walker.nextNode(); node; node = walker.nextNode()) {
                const element = node.parentElement;
                if (element.closest('.wr-wall, .wr-glows, .visually-hidden, svg') || !element.checkVisibility({ visibilityProperty: true })) continue;
                if (node.nodeType === Node.TEXT_NODE && node.data.trim()) {
                    const range = document.createRange();
                    range.selectNodeContents(node);
                    // A line is higher than its letters.
                    const { left, right, width, height, top, bottom } = range.getBoundingClientRect();
                    check({ left, right, width, height, top: top + height * 0.2, bottom: bottom - height * 0.2 }, node.data.trim());
                } else if (node.nodeName === 'IMG') check(node.getBoundingClientRect(), node.src);
            }
            return found;
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryCard_FitsItsCanvas(bool phone)
    {
        var page = await NewPageAsync(phone);
        // Without the animations each card stands as it ends up at once.
        await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
        await OpenAsync(page, "opening");
        await Expect(page.Locator(phone ? "article.wr-tall" : "article.wr-wide")).ToBeVisibleAsync();

        foreach (var card in Cards)
        {
            await Expect(Shown(page, card)).ToBeVisibleAsync();
            await Expect(page.Locator(".wr-entrance-waits")).ToHaveCountAsync(0);
            Assert.True(await page.EvaluateAsync<string[]>(Outside) is { Length: 0 }, $"{card} has something outside: {string.Join(", ", await page.EvaluateAsync<string[]>(Outside))}");
            await page.Keyboard.PressAsync("ArrowRight");
        }
        await page.AssertNoBlazorErrorAsync();
    }

    /// <summary>What is wider than its tile is cut off.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Summary_LongAndWideWords_FitTheirTile(bool phone)
    {
        var page = await NewPageAsync(phone);
        await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
        await OpenAsync(page, "summary");
        await Expect(page.Locator(phone ? "article.wr-tall" : "article.wr-wide")).ToBeVisibleAsync();

        var cut = await page.Locator(".wr-sum-tile.wr-theme-months b").EvaluateAsync<string[]>("""
            b => ['November', 'September', 'Romance', 'Hamamoto', 'Amane'].filter(word => {
                b.textContent = word;
                b.style.setProperty('--wr-letters', word.length);
                const text = document.createRange();
                text.selectNodeContents(b);
                return text.getBoundingClientRect().width > b.getBoundingClientRect().width;
            })
            """);

        Assert.Empty(cut);
    }

    /// <summary>Its colored tile would flash up otherwise, and then turn into the picture.</summary>
    [Fact]
    public async Task APictureThatComesLate_KeepsItsPlaceCovered_WhileTheOthersGoAhead()
    {
        var arrived = new TaskCompletionSource();
        var late = $"{Prefix}-05";
        var page = await NewPageAsync(beforePicture: url => url.Contains(late, StringComparison.Ordinal) ? arrived.Task : Task.CompletedTask);
        try
        {
            await OpenAsync(page, "months");
            var covers = page.Locator(".wr-month-cover");
            var held = covers.Filter(new() { Has = page.Locator($"[aria-label='{late}']") });
            // The others are all there, after the longest that the card waits.
            await page.WaitForFunctionAsync("late => [...document.querySelectorAll('.wr-month-cover')].every(c => c.querySelector(`[aria-label='${late}']`) || (c.querySelector('.wr-drawn') && getComputedStyle(c).clipPath === 'none'))", late);
            Assert.Equal("inset(-2px -2px 100%)", await held.EvaluateAsync<string>("c => getComputedStyle(c).clipPath"));

            arrived.SetResult();

            await Expect(held).ToHaveCSSAsync("clip-path", "none");
            await Expect(held.Locator(".wr-drawn")).ToHaveCountAsync(1);
        }
        finally
        {
            arrived.TrySetResult();
        }
    }

    [Theory]
    [InlineData(false, 1920, 1080)]
    [InlineData(true, 1080, 2160)]
    public async Task ACard_IsSavedAsAnImage_WithTheLogoOnIt(bool phone, int width, int height)
    {
        var page = await NewPageAsync(phone);
        await OpenAsync(page, "library");

        var download = await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { Name = "Save as image" }).ClickAsync());

        Assert.Equal($"wrapped-{Year}-library.png", download.SuggestedFilename);
        var image = await File.ReadAllBytesAsync(await download.PathAsync());
        Assert.Equal((width, height), (BinaryPrimitives.ReadInt32BigEndian(image.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(image.AsSpan(20))));
        // The page doesn't show the logo; the corner it is in would be empty without it.
        await Expect(page.Locator(".wr-saved-logo")).ToBeHiddenAsync();
        var colors = await page.EvaluateAsync<int>(
            """
            async ([data, share]) => {
                const image = new Image();
                image.src = `data:image/png;base64,${data}`;
                await image.decode();
                const canvas = new OffscreenCanvas(image.width * share, image.height * 0.1);
                const context = canvas.getContext('2d');
                context.drawImage(image, canvas.width - image.width, 0);
                const pixels = new Uint32Array(context.getImageData(0, 0, canvas.width, canvas.height).data.buffer);
                return new Set(pixels).size;
            }
            """, new object[] { Convert.ToBase64String(image), 0.3 });
        Assert.True(colors > 20, $"The corner has {colors} colors");
        // The covers went in with it.
        var covers = await page.EvaluateAsync<double>(
            """
            async data => {
                const image = new Image();
                image.src = `data:image/png;base64,${data}`;
                await image.decode();
                const context = new OffscreenCanvas(image.width, image.height).getContext('2d');
                context.drawImage(image, 0, 0);
                const pixels = context.getImageData(0, 0, image.width, image.height).data;
                let found = 0;
                for (let i = 0; i < pixels.length; i += 4) if (pixels[i] === 0x77 && pixels[i + 1] === 0x88 && pixels[i + 2] === 0x99) found++;
                return found / (image.width * image.height);
            }
            """, Convert.ToBase64String(image));
        Assert.True(covers > 0.02, $"The covers take {covers:P1} of the image");
    }

    /// <summary>The focus is lost with a button that goes away with its card, or is disabled for a moment.</summary>
    [Fact]
    public async Task TheKeys_GoOnWorking_AfterAButtonOnACardWasPressed()
    {
        var page = await NewPageAsync();
        await OpenAsync(page, "months");
        await page.Locator(".wr-month-name").First.ClickAsync();
        await Expect(page.Locator(".wr-month-name").First).ToBeFocusedAsync();

        await page.Keyboard.PressAsync("ArrowRight");
        await Expect(Shown(page, "movies")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("ArrowRight");
        await Expect(Shown(page, "actors")).ToBeVisibleAsync();
        await page.RunAndWaitForDownloadAsync(() => page.GetByRole(AriaRole.Button, new() { Name = "Save as image" }).ClickAsync());
        await page.Keyboard.PressAsync("Control+ArrowRight");
        await page.WaitForTimeoutAsync(300);
        await Expect(Shown(page, "actors")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("ArrowRight");
        await Expect(Shown(page, "birthday")).ToBeVisibleAsync();

        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator("#stats-panel-watched")).ToBeVisibleAsync();
    }

    /// <summary>In a high window a click on the card turns it.</summary>
    /// <summary>The cards have rules of their own for the video, so what ScenePreviewMedia.razor.css says doesn't reach it.</summary>
    [Theory]
    [InlineData("clips", ".wr-clips .wr-still")]
    [InlineData("calendar", ".wr-picked-item .wr-still")]
    public async Task ARestingPointer_PlaysAClipsPreview_OffTheHardwareOverlay(string card, string clip)
    {
        await SavePreviewAsync();
        var page = await NewPageAsync();
        await OpenAsync(page, card);
        if (card == "calendar") await page.GetByRole(AriaRole.Button, new() { NameRegex = new(@"^1\sJul:") }).ClickAsync();
        await page.WaitForSelectorAsync("[data-hover-bound]", new() { State = WaitForSelectorState.Attached });

        await page.Locator(clip).First.HoverAsync();

        var video = page.Locator($"{clip} video");
        await Expect(video).ToHaveCountAsync(1);
        await Expect(video).ToHaveCSSAsync("filter", "opacity(0.999)");
    }

    /// <summary>Its bytes don't matter: only the element is looked at.</summary>
    private async Task SavePreviewAsync()
    {
        await using var db = await fixture.DbFactory.CreateDbContextAsync();
        var scene = await db.Scenes.Include(s => s.Movie).SingleAsync(s => s.Movie!.Code.StartsWith(Prefix));
        var window = SceneMediaService.Window(scene.StartSeconds, scene.EndSeconds, default);
        var row = new CachedImage
        {
            Code = scene.Movie!.Code,
            Role = SceneMediaService.Role,
            Index = scene.Id,
            Variant = SceneMediaService.VariantPreview,
            StorageId = Guid.NewGuid(),
            SceneStartMs = window.StartMs,
            SceneEndMs = window.EndMs,
            PreviewCodec = ClipMediaGenerator.PreviewCodec,
            UpdatedAt = DateTime.UtcNow,
        };
        var path = fixture.App.Services.GetRequiredService<ILocalImageCache>().GetStoragePath(row);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, "x");
        db.Add(row);
        await db.SaveChangesAsync();
        await ForgetAsync();
    }

    [Fact]
    public async Task SelectingText_DoesNotTurnTheCard()
    {
        var page = await NewPageAsync();
        await page.SetViewportSizeAsync(800, 1200);
        await OpenAsync(page, "months");
        var title = (await page.Locator("article.wr-tall h2").BoundingBoxAsync())!;

        await page.Mouse.MoveAsync(title.X + 2, title.Y + 10);
        await page.Mouse.DownAsync();
        await page.Mouse.MoveAsync(title.X + 200, title.Y + 10, new() { Steps = 5 });
        await page.Mouse.UpAsync();
        Assert.NotEqual("", await page.EvaluateAsync<string>("getSelection().toString()"));
        await page.WaitForTimeoutAsync(300);
        await Expect(Shown(page, "months")).ToBeVisibleAsync();

        await page.Mouse.ClickAsync(title.X + title.Width - 5, title.Y + 10);
        await Expect(Shown(page, "movies")).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData(100, "future", "hasn't happened yet")]
    [InlineData(-20, "empty", "Nothing was watched in")]
    public async Task AYearWithoutARecap_IsOneFromTheFirstMoment(int away, string theme, string title)
    {
        var page = await NewPageAsync();
        var year = Year + away;

        var response = await page.GotoAsync($"/system/wrapped/{year}");

        // What the server sends, before any script ran.
        var sent = await response!.TextAsync();
        Assert.Contains($"wr-theme-{theme}", sent);
        Assert.DoesNotContain("wr-theme-opening", sent);
        await Expect(page.Locator(".wr-stage article h2")).ToContainTextAsync(title);
        await Expect(page.Locator(".gallery-progress-segment")).ToHaveCountAsync(0);
        // The latest recap instead, on the same page.
        await page.Locator(".wr-stage article .wr-other-year").ClickAsync();
        await Expect(page.Locator(".wr-stage.wr-theme-opening article")).ToBeVisibleAsync();
        await page.AssertNoBlazorErrorAsync();
    }
}
