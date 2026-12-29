---
name: wrapperspike
description: Use when validating Javbuddy logic against real local data. Runs disposable probes against the real database and media library.
---

# The wrapperspike scratch-test workflow

Unit tests (in-memory SQLite via `TestDbContextFactory`, a `TempRoot` temp
folder) prove logic is correct in the abstract. They don't prove it survives
contact with the real `Javbuddy.db` and the real media libraries (below as
`/srv/media/jav` / `/srv/media/vr`) — real file permission quirks, real `.nfo`
encodings, a real corrupted file, thousands of real rows. This skill is a
disposable console project ("wrapperspike") that references the actual
`Javbuddy.csproj` and lets you call real service methods directly against
real data, without going through the Blazor app or a browser.

Use it to expose real-data behavior that synthetic tests miss, such as corrupt
media hanging a native parser, inaccessible directories, unusual encodings,
or library-wide metadata gaps.

## When to reach for this vs. other verification

- **Pure logic, no real file-system/DB quirks involved** → unit test is
  enough, skip this.
- **New/changed code that reads or writes real files, or needs to be proven
  safe against the real `Javbuddy.db` before it runs unattended (a scheduled
  task, a bulk backfill)** → wrapperspike first, live browser run second.
- **UI rendering/interaction** → the `debug-ui` skill instead; wrapperspike
  has no browser involved at all.

## 1. Scaffold the project

The scratch project is disposable. Recreate it for each investigation, or
reuse it only while the current investigation is active. Put it at
`<repo-root>/.scratch/wrapperspike/`; the directory is ignored.

`WrapperSpike.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../../Javbuddy/Javbuddy.csproj" />
    <!-- For the service builders in TestSupport. -->
    <ProjectReference Include="../../Javbuddy.Tests/Javbuddy.Tests.csproj" />
  </ItemGroup>
</Project>
```

## 2. `Program.cs` template

```csharp
using Javbuddy.Data;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.MediaInfo;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Scenes;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection; // needed for ServiceCollection

var databaseProvider = DatabaseProvider.Sqlite;
// Mode=ReadWrite: a wrong path fails instead of creating an empty database.
var connectionString = "Data Source=../../Javbuddy/Javbuddy.db;Mode=ReadWrite";

// The app's own interceptors, in its order (Startup/ServiceRegistration.cs; check it for new ones). Without
// ClipActorStaleInterceptor a save that changes a clip or a cast leaves Movie.ClipActorsStale unset, and the
// stored actors stay wrong.
var staleActors = new ClipActorStaleInterceptor(new ClipActorRefreshSignal());
var facets = new LibraryFacetsInvalidationInterceptor(
    new MovieLibraryOptionsCache(TimeProvider.System, TestServices.MovieChangeNotifier()),
    new SceneWallOptionsCache(TimeProvider.System, TestServices.MovieChangeNotifier()));
var maintenance = new DatabaseMaintenanceInterceptor(new DatabaseMaintenanceGate());

var services = new ServiceCollection();
services.AddAppDbContextFactory(databaseProvider, connectionString, (_, options) =>
{
    if (databaseProvider == DatabaseProvider.Sqlite) options.AddInterceptors(new SqlitePragmaInterceptor());
    options.AddInterceptors(staleActors, facets);
    if (databaseProvider == DatabaseProvider.Sqlite) options.AddInterceptors(maintenance);
});
var serviceProvider = services.BuildServiceProvider();
var dbFactory = serviceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();

// Apply any pending migration — this bypasses Program.cs's own startup
// MigrateAsync() call, so the DB may be behind if you just added one. There is
// no way back down, so copy the database file first.
await using (var migrateDb = await dbFactory.CreateDbContextAsync())
{
    await migrateDb.Database.MigrateAsync();
}

// The real local library services over the real folders, with the real prober.
var prober = new MediaInfoProber(dbFactory, TestServices.MediaProbeGate());
var library = TestLocalLibrary.Over(dbFactory, ["/srv/media/jav", "/srv/media/vr"], prober);

// ... call the real method(s) under test, print what happened ...
```

Adjust the constructed service(s) to whatever you're verifying. Build them with
`TestServices` (`Javbuddy.Tests/TestSupport/TestServices.cs`), which follows the
current constructors, e.g. `TestServices.MovieService(dbFactory, folderResolver:
library, nfoStore: library)`. A parameter you leave out may be a stand-in that
does nothing, so read the builder and pass the real service for every dependency
whose behavior you're checking: the whole point is exercising real behavior.
`TestLocalLibrary.Over` likewise fakes its trickplay trigger and main-video
handler unless you pass them. For a class without a builder, look at how its
tests construct it.

Run it with `dotnet run` from the wrapperspike directory (the database path is
relative to it).

On a PostgreSQL dev setup, set `databaseProvider` to `DatabaseProvider.Postgres`
and `connectionString` to the app's Npgsql connection string. As in the app, the
pragma and maintenance interceptors are then left out: they are for SQLite only.

The spike is a process of its own, so a running app isn't signalled about what it
writes. Movies it marks stale stay so until the app's `ClipActorRefreshWorker`
next runs (at startup, or when the app itself marks a movie), and the app's caches
and open pages don't notice the change. Restart the app after a mutating spike.

## 2a. Fix the "type not found" build error

The scratch project's `dotnet run` builds standalone from a template — if it
fails with `error CS0246: The type or namespace name 'ServiceCollection'
could not be found`, add the missing `using
Microsoft.Extensions.DependencyInjection;` shown above. This is the single
most common first-run error.

## 3. Verification discipline — cheapest and safest first

1. **Read-only dry run before any mutation.** Before calling a method that
   writes to `Javbuddy.db`, first write a version that only *computes* what
   it would do (e.g. compare the real folder listing against tracked DB rows)
   and prints the result. Confirm the numbers look sane against a known
   quantity (e.g. "3627 folders, 3627 tracked Got movies, 0 drift") before
   trusting the real mutation.
2. **One known row before the whole library.** Once the dry run looks safe,
   call the real mutating method against a single, specific, already-understood
   row chosen and understood for the current investigation, and print its
   before/after state. Only after
   that looks correct do you trust a full-library run through the actual app.
3. **Idempotency check.** Call the same method a second time immediately
   after the first and confirm the state doesn't change further — this catches
   "first observation establishes a baseline" logic silently re-triggering
   every run instead of only once.

## 4. Hazards specific to touching the real DB

- **The real libraries are read-only here** (`AGENTS.md`: never create, edit or
  delete anything in a real media library). To try a call that writes, renames
  or deletes files, copy a sample folder into a temp directory and configure
  that as the only root, on a copy of the database.
- **Never revert an applied migration on the real DB once code depends on
  the data it wrote.** `dotnet ef database update <earlier-migration>` runs
  every migration's `Down()` between the current state and the target — which
  drops columns/tables, destroying whatever was just backfilled into them.
  Reverting can also drop unrelated columns populated by expensive probes.
  If a migration needs to change, prefer `dotnet ef migrations remove`
  **before** it's ever applied anywhere, or a new additive migration —
  never a revert once real data depends on it.
- **Stop the running dev server before `dotnet build`/`dotnet run --project
  Javbuddy`** — as in the `debug-ui` skill
  (a running app keeps serving the old build). The
  wrapperspike project itself doesn't lock anything, but if a live task
  triggered through the app (e.g. a scheduled rescan) is still running,
  wait for it to finish before rebuilding — killing the process mid-run
  loses its progress.
- **A long-running real backfill is normal, not a hang.** Native probes
  (MediaInfo) or thousands-of-rows loops can legitimately take many minutes
  against a real network-share library. Poll for completion (`ScheduledTaskRuns`
  table, or the specific row's state) with a background command and
  bounded polling rather than blocking synchronously or assuming something's
  stuck.
- **To just *inspect* rows**, use the read-only `sqlite3 -readonly` command from
  the `debug-ui` skill; reach for wrapperspike specifically
  when you need to invoke real C# business logic, not just read data.

## 5. Cleanup

Wrapperspike's `Program.cs` is throwaway — overwrite it freely for the next
verification task, no need to preserve history between checks. If a check
inserted scratch rows into the real DB, delete them the same way the
`debug-ui` skill recommends (tag with an identifiable value, clean up after).
