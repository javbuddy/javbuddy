using Javbuddy.Data;
using Javbuddy.E2ETests.Fixtures.FakeServices;
using Javbuddy.E2ETests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;

namespace Javbuddy.E2ETests.Fixtures;

/// <summary>
/// One app instance + one headless Chromium browser + one fake server per external integration,
/// shared across every test in the "E2E" collection (see <see cref="E2ECollection"/>) — all
/// expensive to start, and nothing about them needs to be per-test as long as each test gets its
/// own <see cref="IPage"/> and calls <see cref="ResetFakes"/> to clear prior arrangements.
/// </summary>
public sealed class E2EFixture : IAsyncLifetime
{
    private IPlaywright _playwright = null!;

    public JavbuddyAppFactory App { get; private set; } = null!;
    public IBrowser Browser { get; private set; } = null!;

    public FakeJavinizerServer FakeJavinizer { get; } = new();
    public FakeProwlarrServer FakeProwlarr { get; } = new();
    public FakeJellyfinServer FakeJellyfin { get; } = new();
    public FakeQBittorrentServer FakeQBittorrent { get; } = new();

    /// <summary>How long an <c>Expect(...)</c> assertion keeps polling before it fails. Playwright retries
    /// the check until it passes, so this is a ceiling, not a wait: a fast run continues as soon as the
    /// condition holds. Playwright's 5 s default was too short for a SignalR round trip on a loaded machine
    /// (a "Play all" click took 6.7 s to open the player at load ~60), which failed tests whose condition
    /// was right. An explicit <c>Timeout</c> on a call still wins.</summary>
    public const float ExpectTimeoutMs = 15_000;

    public async Task InitializeAsync()
    {
        Assertions.SetDefaultExpectTimeout(ExpectTimeoutMs);

        await Task.WhenAll(
            FakeJavinizer.StartAsync(),
            FakeProwlarr.StartAsync(),
            FakeJellyfin.StartAsync(),
            FakeQBittorrent.StartAsync());

        App = new JavbuddyAppFactory
        {
            // Prowlarr is deliberately left unconfigured here (not env-configured) so its
            // Settings > Connections form stays DB-backed and editable — env config disables
            // that form entirely (see ProwlarrConnectionSection.razor's envConfigured flag),
            // which SettingsConnectionsFlowTests needs to actually drive. Tests that need Prowlarr
            // working seed ProwlarrSettings via DbSeeding.SeedProwlarrSettingsAsync instead.
            IntegrationSettings = new Dictionary<string, string>
            {
                ["Javinizer:BaseUrl"] = FakeJavinizer.Address,
                ["Javinizer:ApiKey"] = FakeJavinizerServer.ApiToken,
                ["Javinizer:DestinationAliases:0:Name"] = "jav",
                ["Javinizer:DestinationAliases:0:Path"] = "/synthetic-library",
                // The tests look their downloads up themselves.
                ["AutomaticSorting:PrepareFinished"] = "false",
                ["Jellyfin:BaseUrl"] = FakeJellyfin.Address,
                ["Jellyfin:ApiKey"] = FakeJellyfinServer.ApiKey,
                ["QBittorrent:BaseUrl"] = FakeQBittorrent.Address,
                ["QBittorrent:ApiKey"] = FakeQBittorrentServer.ApiKey,
                // Both on, so System > Status shows them.
                ["Api:Key"] = "e2e-api-key-0123456789",
                ["Mcp:Key"] = "e2e-mcp-key-0123456789",
                // Where DbSeeding writes the pictures it seeds.
                ["ObjectStore:Path"] = DbSeeding.ObjectStoreRoot,
            },
        };

        // WebApplicationFactory starts the host lazily; force it now so App.ServerAddress is
        // populated before any test navigates to it.
        App.StartServer();

        // A system Chromium is an opt-in through PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH. Otherwise, as on CI, the suite
        // runs the browser build Playwright pins.
        var chromiumExecutablePath = Environment.GetEnvironmentVariable("PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH");
        if (string.IsNullOrWhiteSpace(chromiumExecutablePath))
        {
            chromiumExecutablePath = null;
            // Downloads that build on first run (cached under PLAYWRIGHT_BROWSERS_PATH / the default user cache dir
            // afterwards). Without --with-deps, which runs apt through sudo every time: a test run must not change
            // the machine's packages. CI installs them in a step of its own; elsewhere, a launch that fails for a
            // missing library names what to install.
            var installExitCode = Microsoft.Playwright.Program.Main(["install", "chromium"]);
            if (installExitCode != 0)
            {
                throw new InvalidOperationException($"Playwright browser install failed with exit code {installExitCode}.");
            }
        }

        _playwright = await Playwright.CreateAsync();
        Browser = await _playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            ExecutablePath = chromiumExecutablePath,
        });
        Console.WriteLine($"E2E browser: Chromium {Browser.Version} ({chromiumExecutablePath ?? "Playwright's build"})");
    }

    private readonly List<(IPage Page, string? TracePath)> _openPages = [];

    public Task<IPage> NewPageAsync() => NewPageAsync(new BrowserNewContextOptions());

    /// <summary>A page with these options (e.g. a phone's viewport and touch); the base URL is always the app's.</summary>
    public async Task<IPage> NewPageAsync(BrowserNewContextOptions options)
    {
        await CloseOpenPagesAsync();

        options.BaseURL = App.ServerAddress;
        // An explicit context (not Browser.NewPageAsync's own), so a test that closes its page keeps its trace.
        var context = await Browser.NewContextAsync(options);
        if (TestTrace.Directory is not null)
        {
            await context.Tracing.StartAsync(new TracingStartOptions { Screenshots = true, Snapshots = true });
        }

        var page = await context.NewPageAsync();
        _openPages.Add((page, TestTrace.NextPath()));
        return page;
    }

    /// <summary>A touch-screen phone page, <paramref name="width"/> × <paramref name="height"/> CSS pixels.</summary>
    public Task<IPage> NewPhonePageAsync(int width = 390, int height = 844) => NewPageAsync(new BrowserNewContextOptions
    {
        ViewportSize = new ViewportSize { Width = width, Height = height },
        HasTouch = true,
        IsMobile = true,
    });

    public async Task CloseOpenPagesAsync()
    {
        foreach (var (page, tracePath) in _openPages)
        {
            try
            {
                if (tracePath is not null)
                {
                    await page.Context.Tracing.StopAsync(new TracingStopOptions { Path = tracePath });
                }

                await page.Context.CloseAsync();
            }
            catch
            {
                // Ignore disposal errors if the browser or page is already closed
            }
        }

        _openPages.Clear();
    }

    /// <summary>The running app's own <see cref="IDbContextFactory{TContext}"/> — for
    /// <see cref="Support.DbSeeding"/> to seed rows directly, bypassing the UI, exactly as the
    /// app itself accesses the database (see CLAUDE.md's IDbContextFactory rule).</summary>
    public IDbContextFactory<AppDbContext> DbFactory => App.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();

    /// <summary>Clears every fake server's arranged responses/captured requests back to
    /// defaults. Call from a test class's constructor (xUnit constructs the class fresh per test
    /// method even though this fixture instance is shared across the whole collection), so one
    /// test's arrangements can't leak into the next.</summary>
    public void ResetFakes()
    {
        FakeJavinizer.Reset();
        FakeProwlarr.Reset();
        FakeJellyfin.Reset();
        FakeQBittorrent.Reset();
    }

    public async Task DisposeAsync()
    {
        await CloseOpenPagesAsync();

        if (Browser is not null)
        {
            await Browser.DisposeAsync();
        }

        _playwright?.Dispose();

        if (App is not null)
        {
            await App.DisposeAsync();
        }

        await FakeJavinizer.DisposeAsync();
        await FakeProwlarr.DisposeAsync();
        await FakeJellyfin.DisposeAsync();
        await FakeQBittorrent.DisposeAsync();

        foreach (var root in new[] { DbSeeding.PlayableLibraryRoot, DbSeeding.ObjectStoreRoot })
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
