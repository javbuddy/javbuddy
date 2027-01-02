---
name: playwright-blazor
description: Use when writing Javbuddy browser tests with Playwright. Covers the real fixture, Blazor waits, selectors, and CI.
---

# Browser Tests with Playwright (Javbuddy)

## When to Use This Skill

Use this skill when writing or changing a test in `Javbuddy.E2ETests`: behavior that needs a real browser or SignalR circuit, such as real CSS, a script, touch input or a reconnect. Component behavior that bUnit can check belongs in `Javbuddy.Tests` (see the `bunit-component-testing` skill). Tests are xUnit; don't add `Microsoft.Playwright.MSTest`.

## Installation

`Javbuddy.E2ETests` downloads its pinned Chromium itself. It doesn't install the OS packages Chromium needs (that takes root, so leave it to the machine's owner): on a new Linux machine, run `pwsh Javbuddy.E2ETests/bin/Debug/net11.0/playwright.ps1 install-deps chromium` once.

## The Fixture

Don't write a fixture from scratch for `Javbuddy.E2ETests` — `Javbuddy.E2ETests/Fixtures/E2EFixture.cs` already provides one app instance + one headless Chromium browser + one fake server per external integration (`FakeJavinizerServer`, `FakeProwlarrServer`, `FakeJellyfinServer`, `FakeQBittorrentServer`), shared across every test in the `[Collection(E2ECollection.Name)]` collection via `Javbuddy.E2ETests/Fixtures/JavbuddyAppFactory.cs` (a `WebApplicationFactory`-based host with an isolated, throwaway SQLite file and temp data folder per run; settings shared with the unit tests' `ApiAppFactory` in `Javbuddy.Tests/TestSupport/IsolatedAppSettings.cs`). The suite runs Playwright's pinned Chromium; set `PLAYWRIGHT_CHROMIUM_EXECUTABLE_PATH` to use a system one. Each test gets its own `IPage` via `fixture.NewPageAsync()` and calls `ResetFakes()` to clear prior arrangements — see `AGENTS.md`'s Testing section for the full rule set.

Get pages from the fixture, not from `fixture.Browser`: its pages have the app's base URL (so `GotoInteractiveAsync("/missing")` works) and record a trace when tracing is on.

- `fixture.NewPageAsync()`: a desktop page. It closes the pages opened before it, so for two tabs in one test use `page.Context.NewPageAsync()` for the second.
- `fixture.NewPageAsync(new() { ViewportSize = new() { Width = 700, Height = 800 } })`: a page with other browser options.
- `fixture.NewPhonePageAsync()`: a phone viewport with touch.

All tests share one app and one database, and `E2ECollection.cs` turns test parallelization off. Leave it off. Seed rows with codes and names no other test uses, filter a list down to them before asserting on it, and undo what would get in other tests' way (settings, hundreds of rows).

## A Test

Seed with `DbSeeding` (`Support/DbSeeding.cs`) instead of clicking through a flow the test isn't about:

```csharp
using Javbuddy.E2ETests.Fixtures;
using Javbuddy.E2ETests.Support;
using Javbuddy.Models;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Javbuddy.E2ETests.Flows;

[Collection(E2ECollection.Name)]
public sealed class DeleteDialogFlowTests
{
    private readonly E2EFixture fixture;

    public DeleteDialogFlowTests(E2EFixture fixture)
    {
        this.fixture = fixture;
        fixture.ResetFakes();
    }

    [Fact]
    public async Task Escape_ClosesTheDeleteDialog()
    {
        var movie = await DbSeeding.SeedMovieAsync(fixture.DbFactory, "E2E-DELDLG-1", MovieStatus.Got);
        var page = await fixture.NewPageAsync();
        await page.GotoInteractiveAsync($"/movies/{movie.Code}");

        var dialog = page.GetByRole(AriaRole.Dialog);
        await page.GetByRole(AriaRole.Button, new() { Name = "Delete", Exact = true }).ClickUntilVisibleAsync(dialog);
        await Expect(dialog).ToBeVisibleAsync();
        // Focus lands a moment after the dialog renders.
        await Expect(page.Locator(".modal-shell-backdrop")).ToBeFocusedAsync();

        await page.Keyboard.PressAsync("Escape");

        await Expect(dialog).ToBeHiddenAsync();
        await page.AssertNoBlazorErrorAsync();
    }
}
```

## Helpers

In `Javbuddy.E2ETests/Support/PlaywrightExtensions.cs`:

- `page.GotoInteractiveAsync(url)`: opens a page and waits until its circuit has attached the event handlers. A prerendered page shows its controls earlier, and a click in that window is silently lost. It needs a control with an event handler inside `<main>`; for a page without one, use plain `GotoAsync`.
- `element.WaitForInteractiveAsync()`: the same wait after in-app navigation or going back, on an element that has a handler.
- `button.ClickUntilVisibleAsync(expected)`: clicks, and clicks again if `expected` doesn't appear. It doesn't fail by itself, so assert afterwards.
- `page.AssertNoBlazorErrorAsync()`: checks that no unhandled exception has broken the circuit (`#blazor-error-ui`).

`CircuitConnection` (`Support/CircuitConnection.cs`) drops or slows the SignalR connection, or holds back what the server sends from a given JS call on; attach it before opening the page. See `Flows/VirtualizedGridReconnectTests.cs`.

## Waiting

Wait with `Expect(...)`, which retries until the condition holds or 15 seconds have passed (`E2EFixture.ExpectTimeoutMs`). A one-time read such as `IsVisibleAsync()` in an `Assert` races the render.

```csharp
await page.GotoInteractiveAsync("/");
await page.GetByPlaceholder("Filter by code or title…").FillAsync("E2E-WAIT");
await Expect(page.Locator(".poster-card")).ToHaveCountAsync(2);
```

- Don't wait for network idle or a fixed delay to see a render: in-app navigation and updates arrive over the open SignalR connection.
- For a state only a script can see, use `page.WaitForFunctionAsync("() => ...")`.

## Selectors

Use roles, labels, placeholders and text first, then the CSS classes already in the markup. Don't add `data-test`/`data-testid` attributes for tests.

```csharp
page.GetByRole(AriaRole.Button, new() { Name = "Delete", Exact = true });
page.GetByPlaceholder("Filter by code or title…");
page.Locator(".poster-card", new() { HasText = movie.Code });
```

Scope a name that appears twice, for example with `page.Locator(".page-toolbar").GetByRole(...)`: an actor page and the sidebar both have a "Missing" link.

## Debugging

- Set `E2E_TRACE_DIR` to a folder to record a trace of every page, and open one with `pwsh Javbuddy.E2ETests/bin/Debug/net11.0/playwright.ps1 show-trace <file>`. CI records them and uploads those of failed tests.
- Run one class: `dotnet test Javbuddy.E2ETests/Javbuddy.E2ETests.csproj --filter "FullyQualifiedName~DeleteDialogFlowTests"`.
- To watch it, set `Headless = false` in `E2EFixture.cs` for the moment; don't commit that.
