---
name: playwright-blazor
description: Use when writing Javbuddy browser tests with Playwright. Covers the real fixture, Blazor waits, selectors, and CI.
---

# Testing Blazor Applications with Playwright

## When to Use This Skill

Use this skill when:
- Writing end-to-end UI tests for Blazor Server or WebAssembly applications
- Testing interactive components, forms, and user workflows
- Testing SignalR-based real-time updates in Blazor Server
- Capturing screenshots for visual regression testing
- Testing responsive designs and mobile emulation
- Debugging UI issues with browser developer tools

## Core Principles

1. **Wait for Rendering** - Blazor renders asynchronously; use proper wait strategies
2. **Existing Selectors** - Use roles, labels, text and the CSS classes already in the markup; this codebase doesn't add `data-test`/`data-testid` attributes for tests
3. **Headless by Default** - Run tests headless in CI, headed for local debugging
4. **Handle Error UI** - Always check for `#blazor-error-ui` to catch unhandled exceptions
5. **Avoid Network Wait States** - Blazor navigation doesn't trigger network loads; wait for DOM changes
6. **One Pinned Browser** - The suite runs the Chromium build Playwright pins

## Required NuGet Packages

This project's `Javbuddy.E2ETests` is xUnit-only — don't add `Microsoft.Playwright.MSTest`:

```xml
<ItemGroup>
  <PackageReference Include="Microsoft.Playwright" Version="*" />
  <PackageReference Include="xunit" Version="*" />
  <PackageReference Include="xunit.runner.visualstudio" Version="*" />
</ItemGroup>
```

## Installation

`Javbuddy.E2ETests` downloads its pinned Chromium itself. It doesn't install the OS packages Chromium needs (that takes root, so leave it to the machine's owner): on a new Linux machine, run `pwsh Javbuddy.E2ETests/bin/Debug/net11.0/playwright.ps1 install-deps chromium` once.

## This Project's Real Fixture

Don't write a fixture from scratch for `Javbuddy.E2ETests` — `Javbuddy.E2ETests/Fixtures/E2EFixture.cs` already provides one app instance + one headless Chromium browser + one fake server per external integration (`FakeJavinizerServer`, `FakeProwlarrServer`, `FakeJellyfinServer`, `FakeQBittorrentServer`), shared across every test in the `[Collection(E2ECollection.Name)]` collection via `Javbuddy.E2ETests/Fixtures/JavbuddyAppFactory.cs` (a `WebApplicationFactory`-based host with an isolated, throwaway SQLite file and temp data folder per run; settings shared with the unit tests' `ApiAppFactory` in `Javbuddy.Tests/TestSupport/IsolatedAppSettings.cs`). The suite runs Playwright's pinned Chromium; set `PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH` to use a system one. Each test gets its own `IPage` via `fixture.NewPageAsync()` and calls `ResetFakes()` to clear prior arrangements — see `AGENTS.md`'s Testing section for the full rule set. The generic patterns below (Pattern 2 onward) are still directly applicable against that real fixture; Pattern 1 below is generic background for how such a fixture works, not something to duplicate in this project.

## Pattern 1: Basic Playwright Setup (generic background — see above for this project's actual fixture)

```csharp
using Microsoft.Playwright;

public class PlaywrightFixture : IAsyncLifetime
{
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public IBrowser Browser => _browser
        ?? throw new InvalidOperationException("Browser not initialized");

    public async Task InitializeAsync()
    {
        _playwright = await Playwright.CreateAsync();

        _browser = await _playwright.Chromium.LaunchAsync(new()
        {
            Headless = true,
            // For CI/debugging, you might want:
            // Headless = Environment.GetEnvironmentVariable("CI") != null,
            // SlowMo = 100 // Slow down actions for debugging
        });
    }

    public async Task DisposeAsync()
    {
        if (_browser is not null)
            await _browser.DisposeAsync();

        _playwright?.Dispose();
    }
}
```

## Pattern 2: Navigation in Blazor Apps

### Initial Page Load (Classic Navigation)

```csharp
[Fact]
public async Task InitialPageLoad()
{
    var page = await _fixture.Browser.NewPageAsync();

    // First load is classic HTTP navigation
    await page.GotoAsync("https://localhost:5001");

    // Wait for Blazor to initialize
    await page.WaitForSelectorAsync("h1:has-text('Welcome')");

    Assert.True(await page.IsVisibleAsync("h1:has-text('Welcome')"));
}
```

### In-App Navigation (No Page Reload)

Blazor uses client-side routing, so subsequent navigations don't trigger page reloads:

```csharp
[Fact]
public async Task InternalNavigation()
{
    var page = await _fixture.Browser.NewPageAsync();
    await page.GotoAsync("https://localhost:5001");

    // Method 1: Click a navigation link
    await page.GetByRole(AriaRole.Link, new() { Name = "Counter" })
        .ClickAsync();

    // Wait for the new page content (NOT network idle!)
    await page.WaitForSelectorAsync("h1:has-text('Counter')");

    // Method 2: Programmatic navigation (Blazor 8+)
    await page.EvaluateAsync("window.Blazor.navigateTo('/fetchdata')");
    await page.WaitForSelectorAsync("h1:has-text('Weather')");

    // Method 3: Direct URL navigation (causes full reload)
    await page.GotoAsync("https://localhost:5001/counter");
    await page.WaitForSelectorAsync("h1:has-text('Counter')");
}
```

### Wait Strategies for Blazor

```csharp
// ❌ DON'T: Wait for network idle (Blazor doesn't reload pages)
await page.WaitForLoadStateAsync(LoadState.NetworkIdle);

// ✅ DO: Wait for specific DOM elements
await page.WaitForSelectorAsync("h1:has-text('My Page')");

// ✅ DO: Wait for element visibility
await page.Locator(".poster-title").First.WaitForAsync();

// ✅ DO: Wait for URL change
await page.WaitForURLAsync("**/counter");
```

## Pattern 3: Click Events and Touch Interactions

```csharp
[Fact]
public async Task ClickInteractions()
{
    var page = await _fixture.Browser.NewPageAsync();
    await page.GotoAsync(baseUrl);

    // Standard click
    await page.GetByText("Click Me").ClickAsync();

    // Right-click
    await page.ClickAsync(".context-menu-target", new()
    {
        Button = MouseButton.Right
    });

    // Double-click
    await page.DblClickAsync(".item");

    // Hover then click dropdown
    var menu = page.Locator("#profile-menu");
    await menu.HoverAsync();
    await menu.GetByText("Settings").ClickAsync();

    // Touch events (mobile emulation)
    await page.EmulateMediaAsync(new() { Media = Media.Screen });
    await page.Touchscreen.TapAsync(150, 300);
}
```

## Pattern 4: Form Handling

```csharp
[Fact]
public async Task ComplexForm()
{
    var page = await _fixture.Browser.NewPageAsync();
    await page.GotoAsync($"{baseUrl}/form");

    // Text input
    await page.FillAsync("#name", "John Doe");

    // Select dropdown
    await page.SelectOptionAsync("#country", "US");

    // Checkbox
    await page.CheckAsync("#terms");

    // Radio button
    await page.CheckAsync("#option-a");

    // File upload
    await page.SetInputFilesAsync("input[type='file']",
        "/path/to/test-file.pdf");

    // Submit
    await page.ClickAsync("button[type='submit']");

    // Wait for success message
    await page.WaitForSelectorAsync(".alert-success");
}
```

## Pattern 5: Handling Blazor Error UI

Blazor shows an error overlay when unhandled exceptions occur. Always check for this:

```csharp
public static async Task AssertNoBlazorErrors(this IPage page)
{
    var errorUi = page.Locator("#blazor-error-ui");

    if (await errorUi.IsVisibleAsync())
    {
        var errorText = await errorUi.InnerTextAsync();
        Assert.Fail($"Blazor error occurred: {errorText}");
    }
}

[Fact]
public async Task Page_ShouldNotHaveErrors()
{
    var page = await _fixture.Browser.NewPageAsync();
    await page.GotoAsync(baseUrl);

    // Perform some actions
    await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();

    // Verify no errors occurred
    await page.AssertNoBlazorErrors();
}
```

## Pattern 6: Testing Real-Time Updates (SignalR)

Blazor Server uses SignalR for real-time communication:

```csharp
[Fact]
public async Task RealTimeUpdates()
{
    // Open two browser contexts (simulating two users)
    var page1 = await _fixture.Browser.NewPageAsync();
    var page2 = await _fixture.Browser.NewPageAsync();

    await page1.GotoAsync($"{baseUrl}/drawing");
    await page2.GotoAsync($"{baseUrl}/drawing");

    // User 1 changes something
    await page1.GetByRole(AriaRole.Button, new() { Name = "Draw" }).ClickAsync();

    // User 2 should see the update
    await Assertions.Expect(page2.Locator(".stroke")).ToHaveCountAsync(1);
}
```

## Pattern 7: Screenshot and Visual Testing

```csharp
[Fact]
public async Task CaptureScreenshots()
{
    var page = await _fixture.Browser.NewPageAsync();
    await page.GotoAsync(baseUrl);

    // Full page screenshot
    await page.ScreenshotAsync(new()
    {
        Path = "screenshots/homepage.png",
        FullPage = true
    });

    // Element screenshot
    var header = page.Locator("header");
    await header.ScreenshotAsync(new()
    {
        Path = "screenshots/header.png"
    });

    // Screenshot with viewport size
    await page.SetViewportSizeAsync(1920, 1080);
    await page.ScreenshotAsync(new()
    {
        Path = "screenshots/desktop.png"
    });

    // Mobile viewport
    await page.SetViewportSizeAsync(375, 667);
    await page.ScreenshotAsync(new()
    {
        Path = "screenshots/mobile.png"
    });
}
```

## Pattern 8: Running Against HTTPS with Dev Certs

```csharp
public async Task InitializeAsync()
{
    _playwright = await Playwright.CreateAsync();

    _browser = await _playwright.Chromium.LaunchAsync(new()
    {
        Headless = true,
        // Ignore certificate errors for local dev certs
        Args = new[] { "--ignore-certificate-errors" }
    });
}
```

For stricter setups, export and trust the dev certificate:

```bash
dotnet dev-certs https --export-path cert.pfx -p YourPassword
```

## Common Selectors for Blazor Components

```csharp
// By role (best for accessibility)
await page.GetByRole(AriaRole.Button, new() { Name = "Submit" });
await page.GetByRole(AriaRole.Link, new() { Name = "Home" });
await page.GetByRole(AriaRole.Heading, new() { Name = "Welcome" });

// By text content
await page.GetByText("Hello, World!");

// By label (for inputs)
await page.GetByLabel("Email Address");

// By placeholder
await page.GetByPlaceholder("Enter your name");

// CSS selectors (use sparingly)
await page.Locator(".mud-button-primary");
await page.Locator("#login-form");

// XPath (use as last resort)
await page.Locator("xpath=//button[contains(text(), 'Submit')]");
```

## Parallelization Considerations

Blazor Server uses SignalR websockets. Multiple Playwright tests can saturate connections:

```csharp
// Limit parallel execution for Blazor Server tests
[Collection("Blazor Server")]
public class BlazorServerTests { }

// In AssemblyInfo.cs or test startup
[assembly: CollectionBehavior(MaxParallelThreads = 2)]
```

Blazor WebAssembly doesn't have this limitation and can run fully parallel.

## Debugging Tips

1. **Run Headed** - Set `Headless = false` to watch tests execute
2. **Slow Motion** - Add `SlowMo = 500` to slow down actions
3. **Pause Execution** - Call `await page.PauseAsync()` to open Playwright Inspector
4. **Console Logs** - Capture browser console: `page.Console += (_, msg) => Console.WriteLine(msg.Text);`
5. **Network Traffic** - Monitor requests: `page.Request += (_, req) => Console.WriteLine(req.Url);`
6. **Screenshots on Failure** - Always capture screenshots in catch blocks

## Best Practices

1. **Prefer semantic selectors** - Use roles, labels, and text content
2. **Then existing CSS classes** - Don't add test-only attributes
3. **Wait for specific elements** - Don't use blanket delays
4. **Check for Blazor errors** - Always verify `#blazor-error-ui` is not visible
5. **Test with multiple viewports** - Verify responsive design
6. **Reuse browser contexts** - Faster than creating new browsers
7. **Clean up resources** - Always dispose pages and browsers
8. **Use collections for Blazor Server** - Avoid SignalR connection saturation
9. **Capture screenshots on failure** - Essential for debugging CI failures
10. **Keep the pinned Chromium** - `PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH` overrides it only when you need a system one

## Advanced: Custom Wait Helpers

```csharp
public static class PlaywrightExtensions
{
    public static async Task WaitForBlazorAsync(this IPage page)
    {
        // Wait for Blazor to finish rendering
        await page.EvaluateAsync(@"
            () => new Promise(resolve => {
                if (typeof Blazor !== 'undefined') {
                    resolve();
                } else {
                    const interval = setInterval(() => {
                        if (typeof Blazor !== 'undefined') {
                            clearInterval(interval);
                            resolve();
                        }
                    }, 100);
                }
            })
        ");
    }

    public static async Task WaitForNoSpinnersAsync(
        this IPage page,
        int timeout = 5000)
    {
        var locator = page.Locator(".spinner, .loading");
        await locator.WaitForAsync(new()
        {
            State = WaitForSelectorState.Hidden,
            Timeout = timeout
        });
    }

    public static async Task FillWithValidationAsync(
        this IPage page,
        string selector,
        string value)
    {
        await page.FillAsync(selector, value);

        // Trigger blur to activate validation
        await page.Locator(selector).BlurAsync();

        // Wait a bit for validation to complete
        await Task.Delay(100);
    }
}
```