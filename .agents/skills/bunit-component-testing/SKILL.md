---
name: bunit-component-testing
description: Use when testing Javbuddy Razor components with bUnit. Covers project fixtures, dependency setup, interaction, and async rendering.
---

# bUnit Component Testing (Javbuddy)

`AGENTS.md`'s Testing section requires a bUnit test for every non-trivial new shared component (`Components/Shared/`) and is the default for component-level testing generally — E2E/Playwright is reserved for the handful of flows that need a real browser/SignalR circuit (see `docs/feature-workflow.md` step 5). This skill covers the real patterns already used across `Javbuddy.Tests/Components/`, not generic bUnit documentation — see `Javbuddy.Tests/Components/Layout/NavMenuTests.cs` and `Javbuddy.Tests/Components/Pages/ActorMissingFilterTests.cs` for full worked examples.

## When to Use This Skill

Use this skill when writing a test for a Razor component or page — anything under `Components/Shared/` or `Components/Pages/`.

## Base Class and Setup

Test classes derive from bUnit's `BunitContext` (this project uses bUnit v2's `BunitContext`, not the older `TestContext` name). A component that reads `RendererInfo.IsInteractive`, as many pages do, throws under a plain `BunitContext`: derive from `InteractiveBunitContext` (`Javbuddy.Tests/TestSupport/BunitDefaults.cs`) instead, and set `Interactive = false` before the first render to test the prerender.

Register fakes/test doubles into `Services` (bUnit's built-in DI container) before rendering. Build the app's own services and notifiers with `TestServices` rather than calling their constructors:

```csharp
using Bunit;
using Javbuddy.Components.Layout;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Tasks;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Javbuddy.Tests.Components.Layout;

public sealed class NavMenuBadgeTests : BunitContext
{
    private TestDbContextFactory SetUpServices(TorrentChangeNotifier? notifier = null)
    {
        var factory = TestDbContextFactory.ForComponents();
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);

        // Everything else NavMenu and its services inject.
        var taskNotifier = TestServices.ScheduledTaskChangeNotifier();
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton(notifier ?? TestServices.TorrentChangeNotifier());
        Services.AddSingleton(taskNotifier);
        Services.AddSingleton(TestServices.TaskActivityTracker(taskNotifier));
        Services.AddSingleton(TestServices.BackgroundJobRunner());
        Services.AddSingleton<DatabaseMaintenanceGate>();
        Services.AddSingleton<SortQueueSignal>();
        Services.AddSingleton<ScheduledTaskRunTracker>();
        Services.AddSingleton<ScheduledTaskLauncher>();
        Services.AddSingleton(Substitute.For<IDiscoverySettingsService>());
        Services.AddSingleton(Substitute.For<IQBittorrentClient>());
        Services.AddSingleton(Substitute.For<ILogger<NavMenu>>());
        Services.AddScoped<ITorrentQueueService, TorrentQueueService>();
        Services.AddScoped<IScheduledTaskOverviewService, ScheduledTaskOverviewService>();
        return factory;
    }
}
```

What a component injects changes over time, so start from the setup in its current tests (here `NavMenuTests.cs`) rather than from this list. Keep the test's namespace under `Javbuddy.Tests`: that is what picks up the event helpers below.

Create the factory with `TestDbContextFactory.ForComponents()`, never `new TestDbContextFactory()`: the constructor follows `JAVBUDDY_TEST_POSTGRES`, and component tests must stay on SQLite. They assert right after an event handler returns, which relies on SQLite completing async calls synchronously; Npgsql's really are asynchronous, so such a test fails or flakes on PostgreSQL. If the code under test uses several contexts at once, use `TestDbContextFactory.ForComponentsWithConnectionPerContext()`.

## Database-Backed Components

Reuse `Javbuddy.Tests/TestSupport/TestDbContextFactory.cs` (for component tests an `IDbContextFactory<AppDbContext>` backed by an in-memory SQLite connection — exercises real provider behavior, unlike EF Core's `InMemory` provider) exactly as `AGENTS.md` requires. Its underlying connection must stay open for the test's lifetime, so `using`/`await using` the factory and dispose it when the test is done:

```csharp
[Fact]
public async Task QueuedTorrent_ShowsInTheBadge()
{
    using var factory = SetUpServices();
    var movie = new Movie { Code = "AAA-001" };
    await factory.AddAsync(new TorrentDownload { Movie = movie, MovieCode = movie.Code, Status = TorrentDownloadStatus.Queued });

    var cut = Render<NavMenu>();

    Assert.Equal("1", cut.Find(".nav-badge").TextContent);
}
```

Seed rows with `AddAsync`/`AddRangeAsync` (`Add`/`AddRange` in a synchronous test) from `Javbuddy.Tests/TestSupport/DbSeedingExtensions.cs`. They save through a context of their own and leave the entities detached, with their ids set; open a context yourself only for a tracked entity or several saves in one context. When a helper keeps the factory instead of returning it, hold it in a field and dispose it in the class's `Dispose(bool)`.

For services with a fakeable dependency (an integration client, `IR18DevDumpStore`, etc.), register an `NSubstitute` fake into `Services` alongside the DB factory — see the `nsubstitute-mocking` skill for the mocking conventions themselves.

## Rendering and Passing Parameters

```csharp
private IRenderedComponent<ActorMissing> RenderPage() =>
    Render<ActorMissing>(p => p.Add(x => x.RouteName, ActorName));
```

`Render<T>()` returns an `IRenderedComponent<T>` — use `cut` (component-under-test) as the conventional variable name, matching the rest of the suite.

## Finding and Interacting with Elements

Prefer CSS-class selectors that already exist in the component's markup (this codebase doesn't use `data-test`/`data-testid` attributes — don't introduce them for bUnit tests unless the component already has one for another reason):

```csharp
var badge = cut.Find(".nav-badge").TextContent;
var titles = cut.FindAll(".poster-title").Select(e => e.TextContent.Trim()).ToList();
cut.FindAll("button").First(b => b.TextContent.TrimStart().StartsWith("Filter")).Click();
```

`Click`, `Change`, `Submit` and `KeyDown` are the project's own versions (`Javbuddy.Tests/TestSupport/UiEventExtensions.cs`), not bUnit's: they return once the handler has finished, so the next line can assert its result. A handler the test holds up on purpose (a `TaskCompletionSource`) is waited for half a second, then the call returns. `Input` is still bUnit's, since those handlers wait for a pause in the typing: follow it with `WaitForAssertion`.

## JavaScript Calls and Modals

bUnit's JSInterop is strict: a JavaScript call the test didn't set up throws. The helpers in `BunitDefaults.cs` allow the ones the shared components make; call them in the test class's constructor:

- `JSInterop.AllowModalShell()` for anything that opens a `ModalShell` dialog.
- `JSInterop.AllowEscapeKeys()` for a dropdown menu, toolbar menu or slide-over drawer (`AllowModalShell` includes it).
- `JSInterop.AllowKeepFocus()` for `KeepFocus`.

```csharp
public sealed class OptionsModalSampleTests : BunitContext
{
    public OptionsModalSampleTests() => JSInterop.AllowModalShell();

    [Fact]
    public void TheCloseButton_Closes()
    {
        var closed = 0;
        var cut = Render<OptionsModal>(p => p
            .Add(x => x.Title, "Actor Options")
            .Add(x => x.OnClose, () => closed++));

        cut.Find(".modal-shell-close-btn").Click();

        Assert.Equal(1, closed);
    }
}
```

Escape is heard by a script, not by a Blazor key handler, so press it with `await cut.PressEscapeInModalAsync()`.

## Async Re-Renders: `WaitForAssertion` and `InvokeAsync`

A state change triggered from outside the component's own render cycle — a `ChangeNotifier` event (see the `blazor-server-components` skill), a background task, `NavigationManager.NavigateTo` — needs to be driven through the component the same way it would happen in the real circuit, then waited on:

```csharp
// Triggering a cross-circuit notification (must marshal via InvokeAsync, matching the
// real component's own handler — see blazor-server-components skill)
await cut.InvokeAsync(notifier.NotifyChanged);
cut.WaitForAssertion(() => Assert.Equal("1", cut.Find(".nav-badge").TextContent));

// Triggering real navigation
var nav = Services.GetRequiredService<NavigationManager>();
nav.NavigateTo("actors");
cut.WaitForAssertion(() => Assert.Contains("actors/add/new", cut.Markup));
```

`WaitForAssertion` retries the assertion until it passes or times out — don't `Assert` immediately after an action that triggers an async re-render; it will race the render and flake.

## When There's No Pure-Function Seam

Some component logic (private filter/sort/dedup pipelines, for example) has no static-method seam to unit test directly. In that case, drive the real component end-to-end instead of trying to extract the logic just to make it testable: seed the DB/fakes with curated data, render, interact with the actual controls, and assert on rendered output — see `ActorMissingFilterTests.cs`'s `ApplyFiltersAndSort` coverage for the full pattern. Don't force a refactor purely to create a testing seam if the component's actual structure doesn't call for one otherwise.
