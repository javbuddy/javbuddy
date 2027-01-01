using System.Text.RegularExpressions;
using Javbuddy.Components.Pages.MoviesSections;
using Javbuddy.E2ETests.Support;
using Microsoft.Playwright;

namespace Javbuddy.Screenshots;

/// <summary>Takes pictures of the app's pages, each in the light and in the dark theme.</summary>
internal sealed class ScreenshotBrowser(IBrowser browser, string address, string outputFolder, Func<string, bool> isWanted)
{
    private const int Width = 1600, Height = 1000;

    private static readonly MoviePosterOptions TitleOnly = new(ShowStatus: false, ShowSize: false, ShowQuality: false);

    private static readonly Dictionary<string, DemoMovie> ByCode =
        DemoData.Owned.Concat(DemoData.Wanted).Concat(DemoData.Untracked).Concat(DemoData.Discovered).ToDictionary(m => m.Code);

    private static readonly Regex CodeInAddress = new(@"(?<code>[A-Z]{4}-\d{3})(-still-(?<still>\d+))?", RegexOptions.Compiled);

    private static readonly string[] LocalPaths = [Path.GetTempPath().TrimEnd('/'), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)];

    public List<string> Failed { get; } = [];

    /// <summary>Opens the page, gets it ready, and saves the picture as <c>name.png</c> and <c>name-dark.png</c>.</summary>
    /// <param name="prepare">Brings the page into the state to show. What it returns is the part to show; null for the whole
    /// window.</param>
    /// <param name="whole">Makes the window as high as the page.</param>
    /// <param name="oneTheme">For what looks the same in both themes: only <c>name.png</c>.</param>
    /// <param name="phone">In a phone's window.</param>
    public async Task TakeAsync(string name, string path, Func<IPage, Task<Clip?>>? prepare = null, bool whole = false, bool oneTheme = false, bool phone = false)
    {
        if (!isWanted(name)) return;
        await Task.WhenAll((oneTheme ? ["light"] : new[] { "light", "dark" }).Select(theme => TakeAsync(name, theme, path, prepare, whole, phone)));
    }

    private async Task TakeAsync(string name, string theme, string path, Func<IPage, Task<Clip?>>? prepare, bool whole, bool phone)
    {
        var file = Path.Combine(outputFolder, theme == "dark" ? $"{name}-dark.png" : $"{name}.png");
        await using var context = await OpenAsync(theme, phone);
        // The Movies page shows only the title under a poster.
        if (path == "/") await context.AddCookiesAsync([new() { Name = MoviePosterOptions.CookieName, Value = Uri.EscapeDataString(TitleOnly.ToJson()), Url = address }]);
        var page = await context.NewPageAsync();
        page.SetDefaultTimeout(15_000);
        try
        {
            await page.GotoInteractiveAsync(path);
            await SettleAsync(page);
            var part = prepare is null ? null : await prepare(page);
            if (whole)
            {
                var height = await page.EvaluateAsync<int>("Math.ceil(document.documentElement.scrollHeight)");
                await page.SetViewportSizeAsync(Width, Math.Max(Height, height));
            }
            await SettleAsync(page);
            await page.AssertNoBlazorErrorAsync();
            var text = await page.EvaluateAsync<string>("document.body.innerText");
            if (LocalPaths.FirstOrDefault(path => text.Contains(path, StringComparison.Ordinal)) is { } local) throw new PlaywrightException($"The page shows a folder of this machine: {local}");
            await page.ScreenshotAsync(new() { Path = file, Clip = part, Caret = ScreenshotCaret.Hide });
            Console.WriteLine($"  {Path.GetFileName(file)}");
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            lock (Failed) Failed.Add(Path.GetFileName(file));
            Console.WriteLine($"  {Path.GetFileName(file)} FAILED: {ex.Message}");
            await page.ScreenshotAsync(new() { Path = Path.Combine(Path.GetTempPath(), $"failed-{name}-{theme}.png") });
        }
    }

    private async Task<IBrowserContext> OpenAsync(string theme, bool phone)
    {
        var context = await browser.NewContextAsync(new()
        {
            BaseURL = address,
            ViewportSize = phone ? new() { Width = 390, Height = 780 } : new() { Width = Width, Height = Height },
            DeviceScaleFactor = phone ? 2 : 1,
            HasTouch = phone,
            ColorScheme = theme == "dark" ? ColorScheme.Dark : ColorScheme.Light,
            Locale = "en-US",
        });
        await context.AddCookiesAsync([new() { Name = "ls-theme", Value = theme, Url = address }]);
        // Around New Year the sidebar would point out the recap.
        await context.AddCookiesAsync([new() { Name = "wrapped-opened", Value = $"{DemoData.Today.Year}", Url = address }]);
        // Nothing leaves this machine, and the covers of movies without a folder are drawn here.
        await context.RouteAsync("**/*", async route =>
        {
            var url = route.Request.Url;
            if (route.Request.ResourceType == "image" && CodeInAddress.Match(Uri.UnescapeDataString(url)) is { Success: true } match
                && ByCode.TryGetValue(match.Groups["code"].Value, out var movie) && (!url.StartsWith(address, StringComparison.Ordinal) || !DemoData.Owned.Contains(movie)))
            {
                var picture = match.Groups["still"] is { Success: true } still ? DemoArt.Still(movie, int.Parse(still.Value))
                    : url.Contains("-wide", StringComparison.Ordinal) ? DemoArt.Fanart(movie)
                    : DemoArt.Poster(movie);
                await route.FulfillAsync(new() { ContentType = "image/jpeg", BodyBytes = picture });
            }
            else if (url.StartsWith(address, StringComparison.Ordinal) || url.StartsWith("data:", StringComparison.Ordinal) || url.StartsWith("blob:", StringComparison.Ordinal))
            {
                await route.ContinueAsync();
            }
            else
            {
                Console.WriteLine($"  Blocked {url}");
                await route.AbortAsync();
            }
        });
        return context;
    }

    /// <summary>Waits until nothing in the window is still loading.</summary>
    public static async Task SettleAsync(IPage page)
    {
        await page.WaitForFunctionAsync("""
            () => document.fonts.status === 'loaded'
                && !document.querySelector('[aria-busy="true"], .skeleton')
                && [...document.images].every(i => {
                    const box = i.getBoundingClientRect();
                    return box.width === 0 || box.bottom < 0 || box.top > innerHeight || (i.complete && i.naturalWidth > 0);
                })
            """, null, new() { PollingInterval = 100 });
        // Fades and the debounced filters.
        await page.WaitForTimeoutAsync(700);
    }
}
