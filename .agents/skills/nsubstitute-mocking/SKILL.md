---
name: nsubstitute-mocking
description: Use when mocking Javbuddy tests with NSubstitute. Covers substitutes, return values, argument matching, and call verification.
---

# NSubstitute Mocking (Javbuddy)

`AGENTS.md`'s Testing section specifies NSubstitute for mocking in `Javbuddy.Tests`. This skill covers the parts of NSubstitute the test suite uses most, not its full feature surface. Check whether the simpler patterns below already cover the case before reaching for the broader API.

## When to Use This Skill

Use this skill when a test needs a fake for a service interface, integration client, or other dependency — in a plain xUnit service test or inside a bUnit component test (see the `bunit-component-testing` skill for wiring a fake into bUnit's `Services` container).

## Before Creating a Fake

Don't call a service's constructor and fake every dependency yourself. `Javbuddy.Tests/TestSupport/` has builders that follow the current constructors:

- `TestServices` builds a real service from the dependencies the test cares about, e.g. `TestServices.MovieService(factory, nfoSyncService: nfoSync)`. What you leave out gets the real thing if that has no side effects, otherwise a stand-in that does nothing.
- `StandIns` holds fakes that answer as the real service does when its feature isn't set up (`StandIns.NoJavinizer()`, `StandIns.NoLocalLibrary()`, `StandIns.NoFfmpeg()`). A bare substitute answers `""` for a string, which can read as "configured".

## Creating a Fake

```csharp
var javinizerClient = Substitute.For<IJavinizerClient>();
var dumpStore = Substitute.For<IR18DevDumpStore>();
var logger = Substitute.For<ILogger<NavMenu>>();
```

`Substitute.For<T>()` works for interfaces (the common case here — every integration client is behind an interface, per `docs/architecture.md`) and for framework types like `ILogger<T>`.

## Stubbing Return Values with `.Returns()`

```csharp
javinizerClient.ScrapeAsync("ABC-123", Arg.Any<CancellationToken>())
    .Returns(new JavinizerScrapeResult(true, new MovieViewDto { Title = "Scraped Title" }, null));

localLibraryClient.TryGetMetadataAsync("ABC-123", Arg.Any<CancellationToken>(), Arg.Any<bool>())
    .Returns(new LocalLookupResult(false, null, null, null));

pathMappingService.GetAllAsync(Arg.Any<CancellationToken>()).Returns(new List<PathMapping>());
```

Note the return values are this codebase's own domain-specific result records (`JavinizerScrapeResult`, `LocalLookupResult`, etc. — see the `csharp-coding-standards` skill's error-handling section) — stub the same flag/data/`ErrorMessage` shape the real client returns (the flag is `Success` on most, `Found` on `LocalLookupResult`), including the failure case:

```csharp
javinizerClient.ScrapeAsync("ABC-123", Arg.Any<CancellationToken>())
    .Returns(new JavinizerScrapeResult(false, null, "javinizer-go is not configured."));
```

`.Returns()` also accepts a `Task<T>` directly for methods returning an in-flight operation to control timing (e.g. `localLibraryClient.ListMovieFoldersAsync(Arg.Any<CancellationToken>()).Returns(foldersTcs.Task)` with a `TaskCompletionSource` when a test needs to control exactly when an async call completes).

## Matching Arguments: `Arg.Any<T>()` and `Arg.Is<T>()`

`Arg.Any<T>()` is used pervasively for parameters the test doesn't care about pinning to an exact value — most commonly `CancellationToken`:

```csharp
jellyfinClient.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(true);
```

Pin the arguments that matter (a specific code, id, or path) as literal values in the same call, and use `Arg.Any<T>()` only for the ones that don't:

```csharp
sortService.ScanAsync(Arg.Any<int>(), "/scratch/ABC-123", Arg.Any<bool>(), Arg.Any<CancellationToken>())
    .Returns(new TorrentScanResult(true, files, null));
```

Give every parameter a matcher or a value, optional ones too: one left out is matched against its default.

Use `Arg.Is<T>(predicate)` when the argument can't be compared by equality, such as a list:

```csharp
await dumpStore.Received(1).GetFilmographyForActorAsync(
    Arg.Is<IReadOnlyCollection<string>>(names => names.Contains("Test Actress")),
    Arg.Any<string?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
```

`Arg.Do<T>(...)` captures an argument for later asserts (`Javbuddy.Tests/Components/Pages/TorrentSortResultTests.cs`).

## Throwing from a Fake

`ThrowsAsync` (in `NSubstitute.ExceptionExtensions`) makes an async method fail:

```csharp
using NSubstitute.ExceptionExtensions;

pathMappingService.GetAllAsync(Arg.Any<CancellationToken>())
    .ThrowsAsync(new InvalidOperationException("database is locked"));
```

Clients that report failure in their result record don't throw for it, so stub the failure result there instead.

## Verifying Calls: `Received()` / `DidNotReceive()`

Use these to assert a fake *was* or *wasn't* called, when the observable effect isn't otherwise visible through a return value or DB state:

```csharp
// Called exactly twice
await javinizer.Received(2).TestConnectionAsync(Arg.Any<CancellationToken>());

// Called exactly once, for one specific id, but not for another
await client.Received(1).RefreshMediaInfoOnlyAsync(gotId, Arg.Any<CancellationToken>());
await client.DidNotReceive().RefreshMediaInfoOnlyAsync(missingId, Arg.Any<CancellationToken>());
```

Real example — a safety-guard test verifying a task does nothing when it detects an unreachable library root, rather than wrongly treating it as an empty library (`Javbuddy.Tests/Services/Tasks/LibraryRescanTaskTests.cs`):

```csharp
// If this were treated as "an empty library", the Got movie above would be wrongly reverted.
var client = CreateLocalLibraryClient(anyRootReachable: false, folderCodes: []);
var task = TestServices.LibraryRescanTask(factory, client, client, client, NullLogger<LibraryRescanTask>.Instance);
var summary = await task.RunAsync(CancellationToken.None, NoopProgress);

await using var verifyDb = await factory.CreateDbContextAsync();
Assert.Equal(MovieStatus.Got, (await verifyDb.Movies.SingleAsync()).Status);
Assert.Contains("no configured local library root is currently reachable", summary);
await client.DidNotReceive().ListMovieFoldersAsync(Arg.Any<CancellationToken>());
```

`CreateLocalLibraryClient` is that test class's own helper around `Substitute.For<ITestLocalLibrary>()`, one substitute for all the local library's services (`TestSupport/TestLocalLibrary.cs`).

Note the pattern here: the DB-state assertion (`Status` unchanged) and the message assertion prove the *outcome*; `DidNotReceive()` additionally proves *why* — the task bailed out before ever calling the client, not just that it happened to leave the DB alone. Reach for `Received`/`DidNotReceive` when a call's absence or count is itself the thing under test, not as a replacement for asserting observable state when that's available.

When the order of calls matters, use `Received.InOrder` (`Javbuddy.Tests/Components/Shared/PlaybackRecorderTests.cs`).

## Not Moq

Don't introduce Moq (`Mock<T>`) even in a new test file — NSubstitute is the established convention for this project, and mixing mocking libraries within the same test suite adds a second API to learn for no benefit.
