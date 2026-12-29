---
name: database-performance
description: Use when writing EF Core queries in Javbuddy. Covers DbContext factories, tracking, limits, joins, and N+1 avoidance.
tags: [efcore, performance, patterns]
---

# Database Performance Patterns

Rewritten around this project's actual data access shape: EF Core on SQLite (default) or PostgreSQL via `IDbContextFactory<AppDbContext>`, no Dapper, no CQRS-style per-entity read/write store split. See `docs/architecture.md`'s Data layer section and `docs/database-workflow.md` for the broader picture; this skill is the query-performance detail underneath that.

## When to Use This Skill

Use this skill when:
- Writing a new service method that queries or mutates `AppDbContext`
- Reviewing a query for performance issues (N+1, unbounded results, unnecessary tracking)
- Deciding whether a query belongs in a service at all (see `docs/architecture.md`'s page/component/service boundary)

---

## Core Principles

1. **`IDbContextFactory<AppDbContext>`, always** — never a directly-injected scoped `DbContext`. See below for why.
2. **`AsNoTracking` for reads** — EF Core change tracking is expensive and unneeded for anything you won't `SaveChangesAsync`.
3. **Apply row limits** — don't return unbounded result sets from a query that could grow large.
4. **Avoid N+1 queries** — use `Include`/`Select` projections instead of looping and querying per item.
5. **Do joins in EF Core, not in application code** — let `Include`/navigation properties or a LINQ join generate the SQL join.
6. **Constrain column sizes** — set `[StringLength]`/`HasMaxLength` explicitly rather than leaving strings unbounded.

---

## Both Providers

Every query runs on SQLite and PostgreSQL. Case-insensitive text goes through `DbText` (never `EF.Functions.Like`), and NULL ordering and timestamp precision differ: see "Writing provider-neutral queries" in `docs/database-workflow.md`. A query that loads collections also needs the right split-query handling, below.

---

## `IDbContextFactory<AppDbContext>`, Not a Scoped `DbContext`

A Blazor Server circuit is long-lived — it survives across many renders and background work, unlike a typical web request. A scoped `DbContext` captured once at circuit start goes stale and isn't thread-safe to use from background tasks (timers, SignalR callbacks) running alongside the UI. Every service method that touches the database creates its own short-lived context instead:

```csharp
// A made-up service, to show the shape.
public sealed class ExampleMovieLookup(IDbContextFactory<AppDbContext> dbFactory)
{
    public async Task<Movie?> FindByCodeAsync(string code, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Movies
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.Code == code, ct);
    }
}
```

Razor pages/components should not inject `IDbContextFactory<AppDbContext>` directly beyond a single read-only display query — mutation and any non-trivial or cross-cutting query belongs in a service like the one above (`docs/architecture.md`).

---

## AsNoTracking for Read Queries

```csharp
// DO: Disable tracking for reads
var movies = await db.Movies
    .AsNoTracking()
    .Where(m => m.Status == MovieStatus.Missing)
    .ToListAsync(ct);
```

Track only when you intend to mutate and `SaveChangesAsync` in the same context. An edit of a movie can lose to another save, so it goes through `MovieConcurrency` (`Data/MovieConcurrency.cs`), which runs it again from the start; it must read everything again on a fresh context. See "Editing movies" in `docs/database-workflow.md`; `MovieService.SetStatusAsync` is a real one.

```csharp
var found = await MovieConcurrency.RetryAsync(async () =>
{
    await using var db = await dbFactory.CreateDbContextAsync(ct);
    var movie = await db.Movies.FindAsync([id], ct);   // tracked, on purpose
    if (movie is null) return false;

    movie.Status = MovieStatus.Got;
    await db.SaveChangesAsync(ct);
    return true;
});
```

Use `MovieConcurrency.RunAsync` instead when the method returns an `OperationResult`.

---

## Always Apply Row Limits

Don't return an unbounded result set from a query whose row count can grow with the library. Prefer an explicit `Take`/page size, or a query shaped to the UI's actual need (e.g. filtered by actor, status) rather than "fetch everything and filter in memory."

```csharp
public async Task<IReadOnlyList<MovieSummary>> GetRecentAsync(int limit, CancellationToken ct = default)
{
    await using var db = await dbFactory.CreateDbContextAsync(ct);
    return await db.Movies
        .AsNoTracking()
        .OrderByDescending(m => m.CreatedAt)
        .Take(limit)
        .Select(m => new MovieSummary(m.Id, m.Code, m.Title))
        .ToListAsync(ct);
}
```

---

## Avoid N+1 Queries

```csharp
// BAD: N+1 — one query per movie
var movies = await db.Movies.ToListAsync(ct);
foreach (var movie in movies)
{
    var actors = await db.MovieActors.Where(a => a.MovieId == movie.Id).ToListAsync(ct);
}

// GOOD: Include (one collection joined to another table, so AsSingleQueryOnPostgres: see "Split Queries")
var movies = await db.Movies
    .AsNoTracking()
    .Include(m => m.MovieActors)
        .ThenInclude(ma => ma.Actor)
    .AsSingleQueryOnPostgres(db)
    .ToListAsync(ct);

// GOOD: projection avoids loading full navigation graphs you don't need
var summaries = await db.Movies
    .AsNoTracking()
    .AsSingleQueryOnPostgres(db)
    .Select(m => new MovieWithActorNames(m.Id, m.Code, m.MovieActors.Select(ma => ma.Actor!.DisplayName).ToList()))
    .ToListAsync(ct);
```

---

## Never Do Application-Side Joins

Let EF Core generate the SQL join via navigation properties or a LINQ `join`, instead of fetching two lists and matching them in C#.

```csharp
// BAD: application join — two full-table queries, O(n*m) in memory
var movies = await db.Movies.ToListAsync(ct);
var actors = await db.Actors.ToListAsync(ct);
var links = await db.MovieActors.ToListAsync(ct);
var result = movies.Select(m => new { Movie = m, Cast = actors.Where(a => links.Any(l => l.MovieId == m.Id && l.ActorId == a.Id)) });

// GOOD: EF Core join via navigation property
var result = await db.Movies
    .AsNoTracking()
    .Include(m => m.MovieActors)
        .ThenInclude(ma => ma.Actor)
    .AsSingleQueryOnPostgres(db)
    .ToListAsync(ct);
```

---

## Split Queries

Multiple `Include` calls on collection navigations can multiply row counts, so `JavbuddyDatabase.Configure` makes split queries the default on both providers: one statement per collection. On PostgreSQL a save that lands between two of those statements makes EF Core throw `DbQueryConcurrencyException`. Read [Split queries](../../../docs/database-workflow.md#writing-provider-neutral-queries) in `docs/database-workflow.md` before writing a query that loads a collection, by `Include` or in a projection. In short:

```csharp
// Lookup by primary key, or by a fixed list of them, no collection inside a collection: the default split query is safe.
var movie = await db.Movies
    .Include(m => m.MovieFiles)
    .Include(m => m.MovieTags)
    .FirstOrDefaultAsync(m => m.Id == id, ct);

// A list with one collection straight from its table: AsSingleQuery.
var actors = await db.Actors
    .AsNoTracking()
    .Include(a => a.Aliases)
    .AsSingleQuery()
    .ToListAsync(ct);

// A list with one collection whose rows are joined to further tables: AsSingleQueryOnPostgres (Data/ReadSnapshot.cs).
// Not plain AsSingleQuery: SQLite then builds that join for the whole table before it picks the few rows asked for.
var scenes = await db.Scenes
    .AsNoTracking()
    .Include(s => s.SceneActors)
        .ThenInclude(sa => sa.MovieActor)
        .ThenInclude(ma => ma.Actor)
    .Where(s => movieIds.Contains(s.MovieId))
    .AsSingleQueryOnPostgres(db)
    .ToListAsync(ct);

// Several collections, or one inside another, in a list or a lookup several rows can match: ReadSnapshotAsync
// (Data/ReadSnapshot.cs). It opens a transaction on PostgreSQL, so don't call it inside one.
var wanted = await db.ReadSnapshotAsync(() => db.Movies
    .AsNoTracking()
    .Where(m => m.Status == MovieStatus.Missing)
    .Include(m => m.MovieFiles)
    .Include(m => m.MovieTags)
    .ToListAsync(ct), ct);
```

Real uses: `Services/Scenes/ClipAssignments.cs` (`AsSingleQueryOnPostgres`), `Services/Actors/ActorService.cs` (`ReadSnapshotAsync`). Cover a new `ReadSnapshotAsync` or `AsSingleQueryOnPostgres` query in `SplitQueryConsistencyTests`, and compare its SQLite plan (`EXPLAIN QUERY PLAN`) with the split form's: a list of a few movies must not scan a table. `ClipQueryPlanTests` shows how to test that.

---

## Constrain Column Sizes

Set `[StringLength]` on new model properties rather than leaving them unbounded — matches this codebase's existing convention (e.g. `Models/Torrents/TorrentDownload.cs`). Neither database enforces it (see `docs/database-workflow.md`, "String lengths"): code that needs a hard limit truncates the value itself.

```csharp
public sealed class TorrentDownload
{
    [StringLength(1000)]
    public string? SavePath { get; set; }
}
```

---

## Don't Build a Generic Repository

A generic `IRepository<T>` hides query complexity, can't enforce row limits, and hides N+1 problems. Write purpose-built service methods instead (this is already how `MovieService`, `SearchService`, etc. are structured) — each method's signature says exactly what it fetches and how much.

---

## Quick Reference

| Anti-Pattern | Solution |
|--------------|----------|
| Scoped `DbContext` in a service/component | `IDbContextFactory<AppDbContext>.CreateDbContextAsync` per operation |
| No row limit | Add a `limit`/`Take` to any query whose result can grow unbounded |
| N+1 queries | Use `Include` or a `Select` projection |
| Application joins | Use navigation properties / EF Core `join` |
| Collections loaded without split-query handling | `AsSingleQuery`, `AsSingleQueryOnPostgres` or `ReadSnapshotAsync`: see "Split Queries" |
| Tracking read-only data | Use `AsNoTracking` |
| Generic repository | Purpose-built service methods |
| Unbounded strings | `[StringLength]`/`HasMaxLength` in the model |

---

## Resources

- **EF Core Performance**: https://learn.microsoft.com/en-us/ef/core/performance/
- **AsSplitQuery**: https://learn.microsoft.com/en-us/ef/core/querying/single-split-queries
