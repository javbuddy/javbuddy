---
name: seed-dev-db
description: Use when seeding Javbuddy with many rows for a UI check, in a throwaway database. Creates disposable EF Core tooling for realistic manual UI testing.
---

# Seeding a throwaway DB for manual testing

Some UI behavior only shows up with enough rows — virtualized-window sliding,
scroll position, filter debounce, pagination. Adding that many movies by hand
through Add Movie is impractical. This skill is a disposable console project
(same shape as the `wrapperspike` skill) that inserts synthetic `Movie`/`Actor`
rows via EF Core into a throwaway database of its own (`seed.db`, next to the
tool), so you can open the app on it in a real browser and see the behavior for
yourself. It never opens `Javbuddy/Javbuddy.db`, which may hold real data.

## When to use this vs. alternatives

- **Writing an automated Playwright test that needs seeded rows** →
  `Javbuddy.E2ETests/Support/DbSeeding.cs` instead. It seeds the E2E fixture's
  isolated, throwaway per-run SQLite DB (see `E2EFixture.DbFactory` and the
  `playwright-blazor` skill); this skill's tool has no place in a committed
  test. Reuse or extend `DbSeeding`'s
  existing helpers (`SeedMovieAsync`, `SeedManyMoviesAsync`, etc.) rather than
  duplicating them.
- **Verifying service/data logic against real files or real production data**
  → the `wrapperspike` skill instead (points at the real `Javbuddy.db` and
  media libraries to catch real-world quirks, not to add rows for a
  UI check).
- **Just want to look at what's currently in the dev DB** → the `debug-ui`
  skill's read-only `sqlite3`/`python3` one-liner is faster than scaffolding
  a project. Reach for *this* skill specifically when you need to insert rows.

## 1. Scaffold the project

Disposable, like `wrapperspike` — recreate it each time, don't commit it.
Put it at `<repo-root>/.scratch/seed-dev-db/`; the directory is ignored.

`SeedDevDb.csproj`:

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
  </ItemGroup>
</Project>
```

## 2. `Program.cs` template

Seeds via `IDbContextFactory<AppDbContext>` — the same pattern the app itself
uses everywhere (see `AGENTS.md`) — never raw SQL against `AppDbContext`.
Every row gets a **distinctive `Code` prefix** so it can be found and deleted
later without guessing which rows were seeded vs. real data, mirroring the
`debug-ui` skill's tag-and-cleanup convention.

```csharp
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

const string prefix = "SEEDTEST"; // change per session so runs don't collide
const int count = 500; // enough to force Movies.razor's virtualized window to slide

var services = new ServiceCollection();
services.AddDbContextFactory<AppDbContext>(o => o.UseSqlite("Data Source=seed.db"));
var dbFactory = services.BuildServiceProvider().GetRequiredService<IDbContextFactory<AppDbContext>>();

await using var db = await dbFactory.CreateDbContextAsync();
await db.Database.MigrateAsync(); // creates seed.db on the first run

var movies = Enumerable.Range(0, count).Select(i => new Movie
{
    Code = $"{prefix}-{i:D4}",
    Status = MovieStatus.Got,
    MetaTitle = $"{prefix} Test Movie {i:D4}",
    MetaReleaseDate = new DateTime(2024, 1, 1),
    MetaRuntimeMinutes = 120,
    MetaActresses = "Test Actress",
    MetaGenres = "Test Genre",
    MetaFetchedAt = DateTime.UtcNow,
}).ToList();

db.Movies.AddRange(movies);
await db.SaveChangesAsync();
Console.WriteLine($"Seeded {movies.Count} movies with prefix '{prefix}'.");
```

Run with `dotnet run` from the project directory (the database path is relative to it). If it fails with
`error CS0246: The type or namespace name 'ServiceCollection' could not be
found`, add `using Microsoft.Extensions.DependencyInjection;` — the most
common first-run error (same as `wrapperspike`).

Then start the app on that database, from the repo root (see the `debug-ui`
skill for the rest), with every folder it writes to under the tool's folder too.
Its cleanup tasks delete files that the database it runs on doesn't know about,
so never point only the database elsewhere:

```bash
d="$PWD/.scratch/seed-dev-db"
ASPNETCORE_ENVIRONMENT=Development \
  Database__Provider=Sqlite \
  ConnectionStrings__Default="Data Source=$d/seed.db" \
  DataProtection__KeysPath="$d/keys" \
  ImageCache__Path="$d/cache" \
  ObjectStore__Path="$d/objects" \
  Backup__Path="$d/backups" \
  LocalLibrary__RootPaths__0= LocalLibrary__RootPaths__1= \
  LocalLibrary__RootPaths__2= LocalLibrary__RootPaths__3= \
  Javinizer__BaseUrl= Prowlarr__BaseUrl= QBittorrent__BaseUrl= Jellyfin__BaseUrl= \
  dotnet run --project Javbuddy --no-launch-profile
```

With no library root, the rescan leaves the seeded `Got` movies alone.

The app doesn't need to be stopped to seed more rows (with another prefix) —
it's a separate process just writing to the SQLite file. The running app's Blazor circuit won't pick
up the new rows on its own; reload the browser tab (or navigate to the page
again) to see them.

## 3. Cleanup

Stop the app and delete `.scratch/seed-dev-db/`; every seeded row is in there.

Only when the user explicitly asks for rows in their own database: point the
connection string at that file with `Mode=ReadWrite` (a wrong path then fails
instead of creating an empty database), drop the `MigrateAsync` call, and
afterwards delete the rows by the same prefix, through the same `DbContext` —
not a raw `DELETE` statement:

```csharp
// DbText.Like, not StartsWith: see docs/database-workflow.md, "Case-insensitive text".
var toRemove = await db.Movies
    .Where(m => DbText.Like(m.Code!, SqlLike.StartsWith(prefix), SqlLike.EscapeChar))
    .ToListAsync();
db.Movies.RemoveRange(toRemove);
await db.SaveChangesAsync();
Console.WriteLine($"Removed {toRemove.Count} seeded movies.");
```
