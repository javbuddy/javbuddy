using System.Text.RegularExpressions;
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Fixtures.FakeServices;
using Javbuddy.E2ETests.Support;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

[Collection(E2ECollection.Name)]
public class SystemStatusHealthFlowTests
{
    private readonly E2EFixture fixture;

    public SystemStatusHealthFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    /// <summary>Locates a Sub-services row by its bolded service name (a &lt;strong&gt; tag,
    /// only used in that table) rather than page-wide text, since the "Health" messages table
    /// above it can also mention a service name in plain text (e.g. "Prowlarr is not
    /// configured...") and would otherwise collide.</summary>
    private static ILocator SubServiceRow(IPage page, string serviceName) =>
        page.Locator(".health-row", new() { Has = page.Locator("strong", new() { HasText = serviceName }) });

    [Fact]
    public async Task SubServiceHealth_ReflectsFakeServersGoingDownAfterRefresh()
    {
        // Prowlarr isn't env-configured for this suite (see E2EFixture) — seed its DB-backed
        // settings explicitly rather than relying on whatever another test left behind in this
        // shared single-row table.
        await DbSeeding.SeedProwlarrSettingsAsync(fixture.App.Services, fixture.FakeProwlarr.Address, FakeProwlarrServer.ApiKey);
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/system/status");

        await Expect(SubServiceRow(page, "javinizer-go").Locator(".status-icon-ok")).ToBeVisibleAsync();
        await Expect(SubServiceRow(page, "Prowlarr").Locator(".status-icon-ok")).ToBeVisibleAsync();
        await Expect(SubServiceRow(page, "qBittorrent").Locator(".status-icon-ok")).ToBeVisibleAsync();
        await Expect(SubServiceRow(page, "Jellyfin").Locator(".status-icon-ok")).ToBeVisibleAsync();

        await Expect(SubServiceRow(page, "javinizer-go")).ToContainTextAsync($"({FakeJavinizerServer.Version})");
        await Expect(SubServiceRow(page, "Prowlarr")).ToContainTextAsync($"({FakeProwlarrServer.Version})");
        await Expect(SubServiceRow(page, "qBittorrent")).ToContainTextAsync($"({FakeQBittorrentServer.Version})");
        await Expect(SubServiceRow(page, "Jellyfin")).ToContainTextAsync($"({FakeJellyfinServer.Version})");

        var javinizerLink = SubServiceRow(page, "javinizer-go").GetByRole(AriaRole.Link, new() { Name = "javinizer-go" });
        await Expect(javinizerLink).ToHaveAttributeAsync("href", fixture.FakeJavinizer.Address.TrimEnd('/'));
        await Expect(SubServiceRow(page, "javinizer-go")).Not.ToContainTextAsync("Connected successfully.");

        fixture.FakeProwlarr.ConnectionSucceeds = false;
        await page.GetByRole(AriaRole.Button, new() { Name = "Refresh" }).ClickAsync();

        await Expect(SubServiceRow(page, "Prowlarr").Locator(".status-icon-warning")).ToBeVisibleAsync();
        await Expect(SubServiceRow(page, "Prowlarr")).ToContainTextAsync("API key was rejected");
        // The other three stay healthy — confirms the page reflects per-service state, not a
        // single global "something is down" flag.
        await Expect(SubServiceRow(page, "javinizer-go").Locator(".status-icon-ok")).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData(1280)]
    [InlineData(390)]
    public async Task TheAboutSection_StaysWhereItIs_WhenTheDiskSpaceComesIn(int width)
    {
        // Two library roots, one long enough to wrap, next to the data, image cache and object store folders.
        var roots = new[] { "a", string.Join('-', Enumerable.Repeat("long-folder-name", 12)) }
            .Select(name => Directory.CreateDirectory(Path.Combine(DbSeeding.PlayableLibraryRoot, name)).FullName).ToList();
        await DbSeeding.SeedLocalLibraryRootPathAsync(fixture.App.Services, string.Join('\n', roots));
        var page = await fixture.NewPageAsync(new() { ViewportSize = new() { Width = width, Height = 900 } });
        // The section's height at every change of the page, with whether it was still waiting for its figures.
        // Not before the stylesheets are in: the browser shows nothing until then, but would measure the bare page.
        // Nor before both headings are: the page is still being parsed, and there is no height to measure yet.
        await page.AddInitScriptAsync("""
            window.diskSpaceHeights = [];
            const record = () => {
                if ([...document.querySelectorAll('link[rel=stylesheet]')].some(link => !link.sheet)) return;
                const table = document.querySelector('.disk-space-table');
                const headings = [...document.querySelectorAll('main h2')];
                const top = text => headings.find(h => h.textContent === text)?.getBoundingClientRect().top;
                const [start, end] = [top('Disk Space'), top('About')];
                if (!table || start === undefined || end === undefined) return;
                window.diskSpaceHeights.push({ waiting: table.hasAttribute('aria-busy'), height: end - start });
            };
            new MutationObserver(record).observe(document, { childList: true, subtree: true, attributes: true });
            """);

        await page.GotoInteractiveAsync("/system/status");
        await Expect(page.Locator(".disk-space-table[aria-busy]")).ToHaveCountAsync(0);
        // The header and at least the data folder and the two roots.
        Assert.InRange(await page.Locator(".disk-space-row").CountAsync(), 4, 6);

        Assert.NotEqual(0, await page.EvaluateAsync<int>("() => window.diskSpaceHeights.filter(h => h.waiting).length"));
        var heights = await page.EvaluateAsync<double[]>("() => [...new Set(window.diskSpaceHeights.map(h => Math.round(h.height)))]");
        Assert.True(heights.Length == 1, $"The Disk Space section was {string.Join(", ", heights)} px high.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // as on plain http:// under any name but localhost
    public async Task TheMcpAddress_IsTheBrowsers_AndCopies(bool hasClipboardApi)
    {
        var page = await fixture.NewPageAsync();
        await page.Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        if (!hasClipboardApi)
        {
            await page.AddInitScriptAsync("""
                window.testClipboard = navigator.clipboard;
                Object.defineProperty(navigator, 'clipboard', { value: undefined });
                """);
        }
        await page.GotoInteractiveAsync("/system/status");
        var address = $"{fixture.App.ServerAddress.TrimEnd('/')}/mcp";
        var copy = page.GetByTitle("Copy the MCP address");
        await Expect(page.Locator(".api-access-mcp code").First).ToHaveTextAsync(address);

        var status = page.Locator(".api-access-mcp .copyable-text").First.GetByRole(AriaRole.Status);
        var widthBefore = (await copy.BoundingBoxAsync())!.Width;

        await copy.ClickAsync();

        // A check mark as wide as the icon it replaces, so the line can't wrap differently meanwhile.
        await Expect(copy).ToHaveAttributeAsync("data-copied", "");
        await Expect(status).ToHaveTextAsync("Copied");
        Assert.Equal(widthBefore, (await copy.BoundingBoxAsync())!.Width);
        Assert.Equal(address, await page.EvaluateAsync<string>("() => (window.testClipboard ?? navigator.clipboard).readText()"));
        await Expect(status).ToHaveTextAsync("");
        await Expect(copy).Not.ToHaveAttributeAsync("data-copied", "");
        await Expect(copy.Locator(".copyable-text-icon")).ToBeVisibleAsync();

        var setup = page.GetByText("Claude Code setup");
        var panel = page.Locator(".api-access-panel");
        await Expect(panel).ToBeHiddenAsync();
        await setup.ClickAsync();
        await Expect(panel).ToBeVisibleAsync();
        // The button stays on the address's line, with the panel below both.
        var (copyBox, setupBox, panelBox) = (await copy.BoundingBoxAsync(), await setup.BoundingBoxAsync(), await panel.BoundingBoxAsync());
        Assert.InRange(setupBox!.Y, copyBox!.Y - 5, copyBox.Y + 5);
        Assert.True(panelBox!.Y >= setupBox.Y + setupBox.Height);
        await page.GetByTitle("Copy the Claude Code command").ClickAsync();
        await Expect(page.GetByTitle("Copy the Claude Code command")).ToHaveTextAsync("Copied");
        Assert.Equal(
            $"claude mcp add --transport http javbuddy {address} --header \"X-Api-Key: <Mcp__Key value>\"",
            await page.EvaluateAsync<string>("() => (window.testClipboard ?? navigator.clipboard).readText()"));
        await page.AssertNoBlazorErrorAsync();
    }

    [Fact]
    public async Task TheMcpAddress_StaysSelected_WhenTheBrowserRefusesToCopy()
    {
        var page = await fixture.NewPageAsync();
        await page.AddInitScriptAsync("""
            Object.defineProperty(navigator, 'clipboard', { value: undefined });
            document.execCommand = () => false;
            """);
        await page.GotoInteractiveAsync("/system/status");
        var copy = page.GetByTitle("Copy the MCP address");

        await copy.ClickAsync();

        await Expect(copy).ToHaveTextAsync("Selected");
        Assert.Equal($"{fixture.App.ServerAddress.TrimEnd('/')}/mcp", await page.EvaluateAsync<string>("() => getSelection().toString()"));
    }

    [Fact]
    public async Task Uptime_KeepsTickingOnItsOwn()
    {
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync("/system/status");

        var uptime = page.Locator(".uptime-clock");
        await Expect(uptime).ToHaveTextAsync(new Regex(@"^(\d+d )?\d{2}:\d{2}:\d{2}$"));
        var first = await uptime.TextContentAsync();

        await Expect(uptime).Not.ToHaveTextAsync(first!);
        await page.AssertNoBlazorErrorAsync();
    }
}
