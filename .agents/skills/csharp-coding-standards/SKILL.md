---
name: csharp-coding-standards
description: Use when writing or reviewing C# code in Javbuddy. Covers the C# rules this repo enforces or follows, with examples from the codebase - sealing, primary constructors, interfaces, the clock, async, result records, nullability and style.
---

# C# coding standards (Javbuddy)

Most rules come from `AGENTS.md`, `.editorconfig` and `Directory.Build.props`; the rest are conventions the code follows. This skill shows what they look like in the code. Example paths are relative to `Javbuddy/`. For formatting commands and analyzer failures, see the `dotnet-format-workflow` skill.

## What is checked

| Rule | Checked by |
|---|---|
| Whitespace, indentation and brace placement (`WHITESPACE`), order of usings (`IMPORTS`) | `dotnet format --verify-no-changes`, error |
| No unused usings (`IDE0005`), primary constructors (`IDE0290`) | `dotnet format --verify-no-changes`, error |
| `readonly` fields (`IDE0044`), static local functions (`IDE0062`), expression-bodied lambdas (`IDE0053`) | `dotnet format --verify-no-changes`, warning (fails it too) |
| Seal non-public classes and records (`CA1852`) | `dotnet build` and `dotnet format`, error |
| Seal public classes too, and those declared in a `.razor` file | `SealedTypesTests` (the app project) |
| No compiler warnings, nullable ones included | CI's `format` job, which builds with `-warnaserror` |

Follow the `.editorconfig` options with severity `suggestion` or `silent` too, but nothing fails when you don't. Nothing checks the clock, async and result rules below.

## Types

- **Seal every class and record that nothing derives from.** Leave one open only when something does, like `OperationResult` (`TorrentCleanupResult` derives from it).
- **Primary constructor when the body would be trivial** (field assignment or a base-call forward):

  ```csharp
  // Services/Actors/ActorDetailQueryService.cs
  public sealed class ActorDetailQueryService(IDbContextFactory<AppDbContext> dbFactory, IMovieGridQueryService grid) : IActorDetailQueryService
  ```

  Keep a traditional constructor when its body does real work. The one of `Services/Movies/MovieLibraryOptionsCache.cs` subscribes to `changeNotifier.Changed`.
- **Interface in the same file as its implementation** (`IJavinizerClient` in `Services/Javinizer/JavinizerClient.cs`). One with several implementations, or implemented across layers or by a base type, has its own file (`Services/Tasks/IScheduledTask.cs`).
- **Small values are `readonly record struct`s**, e.g. `TaskProgress` in `Services/Tasks/IScheduledTask.cs`.
- **A new HTTP integration client extends `ApiClientBase<TSettings>`** (`Services/Infrastructure/ApiClientBase.cs`); see `docs/architecture.md`.
- **Map between types by hand in a static class**, e.g. `Services/Javinizer/MovieMetadataMapper.cs`. The app uses no mapping library.
- **Return `IReadOnlyList<T>`, not `List<T>`, when the caller only reads the result**, e.g. `GetAlbumsAsync` in `Services/Actors/ActorPhotoService.cs`.
- **Use a `FrozenSet` or `FrozenDictionary` for a new fixed lookup table** (`static readonly`, filled once, only read). The existing ones are plain `HashSet`s and `Dictionary`s; don't convert them in an unrelated change.

## Reading the clock

Inject `TimeProvider` and never read the system clock directly, so a test can set the time. Use `.UtcDateTime` for a `DateTime` that is stored or compared, `GetUtcNow()` for a `DateTimeOffset`. In a query, read the clock into a local first:

```csharp
// Services/Movies/MovieCleanupService.cs
var now = timeProvider.GetUtcNow().UtcDateTime;
```

A static helper gets the time from its caller, as `DateTime now` or `DateOnly today`:

```csharp
// Services/Jellyfin/JellyfinMetadataMapper.cs
public static void ApplyMatch(Movie movie, MediaServerItemDto item, DateTime now)
```

The only exceptions are the entities' timestamp defaults in `Models/` and `ActorCardModel.Age`, which nothing injects into.

## Async

- Take a `CancellationToken` as the last parameter, named `ct`, and pass it on. Interface methods default it: `CancellationToken ct = default`. An implementation or override keeps the signature it is given: `IScheduledTask.RunAsync` takes `ct` first and without a default, `BackgroundService.ExecuteAsync` calls it `stoppingToken`.
- Don't block on a task with `.Result`, `.Wait()` or `GetResult()`. The one place that does, `Data/SqlitePragmaInterceptor.cs`, implements a synchronous EF Core callback.
- For a timeout, link a token source to the caller's token (`CancellationTokenSource.CreateLinkedTokenSource(ct)`), as in `Services/Infrastructure/ApiClientBase.cs`.

## Error handling: result records

Return an expected failure as a result, not an exception. With nothing else to return, use `OperationResult` (`Services/Common/OperationResult.cs`): `OperationResult.Ok()` or `OperationResult.Fail("...")`. Otherwise declare a sealed record for the operation, with a success flag, the data and an error message:

```csharp
// Services/Javinizer/JavinizerClient.cs
public sealed record JavinizerScrapeResult(bool Success, MovieViewDto? Movie, string? ErrorMessage);
```

Don't add a generic result type or an implicit conversion to a result. `ApiOutcome<T>` is the deliberate exception to both; keep it to `Services/Api` (`docs/architecture.md`, Public API).

## Nullability

Nullable reference types are enabled in all four projects; only the generated EF Core migrations turn them off. Fix a nullable warning instead of suppressing it: CI fails on it.

## Naming and layout

- Private instance fields are camelCase without an underscore (`dbFactory`), called with no `this.` unless a parameter has the same name.
- Constant and `static readonly` fields are PascalCase; local constants are camelCase (`batchSize` in `ImageCacheTask`).
- File-scoped namespaces.
- Usings are sorted with `System` first; `dotnet format` fails on the wrong order. Keep them in one block without blank lines between groups, which it doesn't check.
