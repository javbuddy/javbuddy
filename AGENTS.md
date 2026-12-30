# Javbuddy

A .NET Blazor Server app for tracking wanted/owned JAV movies, modeled on Sonarr/Radarr's UX.
- Metadata provider: javinizer-go (real API contract: https://github.com/javinizer/javinizer-go — see "Verify against the real thing" below)
- User-facing overview and setup: **README.md**.

## Feature development

- Implement what the user asked for — no more, no less. For anything beyond a trivial fix, follow the full request → plan → verify → implement → verify workflow in **docs/feature-workflow.md**.
- If the request is ambiguous or silent on a detail you need, ask rather than guess.
- README.md is ordinary user-facing documentation (features, setup, docs index): when a change makes something it states wrong (a renamed route, setting, or doc), fix it in the same change.
- Don't build ahead of the request. No speculative features, no gold-plating an in-scope feature with things that weren't asked for — pulling in an unrequested idea while implementing a scoped change is scope creep even when it seems like a natural next step.

## Tech stack & conventions

- .NET Blazor Server, EF Core with two first-class providers: SQLite (default) and PostgreSQL 18+ (`Database:Provider`). Write every query, test and schema change for both; the differences that matter (case-insensitive text via `DbText`, NULL ordering, timestamp precision) are in **docs/database-workflow.md**.
- Always inject and use `IDbContextFactory<AppDbContext>`, never a scoped `DbContext` — Blazor Server circuits are long-lived, and a scoped context goes stale/thread-unsafe across renders and background tasks.
- Get the current time from an injected `TimeProvider` (`timeProvider.GetUtcNow().UtcDateTime` where a `DateTime` is stored or compared), in services, components and endpoints alike; never read `DateTime.UtcNow`, `DateTime.Now` or `DateTimeOffset.UtcNow` in the app project. A static helper takes `DateTime now` or `DateOnly today` from its caller. The only exceptions are types nothing injects into: the entities' timestamp defaults (`CreatedAt = DateTime.UtcNow` in `Models/`) and `ActorCardModel.Age`. No analyzer checks this; tests may read the clock directly.
- Settings are configured via environment variables.
- Schema changes must preserve existing user data: ship an EF Core migration that upgrades an existing database in place, for **both** providers (`Migrations/Sqlite` for `AppDbContext`, `Migrations/Postgres` for `PostgresAppDbContext`, same name). Recreating the DB from scratch is no longer an acceptable fallback.
- Blazor CSS isolation: `.razor.css` files are scoped per component. Identical class names in two different `.razor.css` files do **not** share styles — copy the needed rules into the new component's own `.razor.css` rather than assuming reuse across components.
- EF Core migrations: always inspect a freshly generated migration for spurious column renames before applying it.
- Verify against the real thing, not assumptions: when a change touches an external API (javinizer-go, Prowlarr, Jellyfin) or the UI, check the real contract (read the actual source, or run the app and exercise the feature) rather than guessing field names or claiming a UI works from reading the code alone.
- Database roadmap and migration workflow: **docs/database-workflow.md**.

## Do's and Don'ts

- Don't write raw SQL against the app's own database (`AppDbContext`) — use EF Core. The only permitted exceptions are encapsulated atomic upsert helpers for image cache metadata (`Data/AppDbContextImageCacheExtensions.cs`), where EF Core lacks native upsert and an atomic `INSERT … ON CONFLICT DO UPDATE`, the same statement on SQLite and PostgreSQL, prevents unique constraint concurrency races without noisy error logging, the connection PRAGMAs (WAL, `synchronous`, `busy_timeout`, cache and journal size) in `Data/SqlitePragmaInterceptor.cs`, the whole-database upkeep (`PRAGMA optimize`, `VACUUM`, WAL checkpoint, size) in `Data/SqliteMaintenance.cs`, which EF Core has no API for, its Postgres counterparts in `Data/PostgresMaintenance.cs` (`VACUUM (ANALYZE)`, size, and the `TRUNCATE`/identity-sequence reset around a restore), reading and writing SQLite's `sqlite_sequence` (`Data/SqliteMaintenance.cs`) and reading Postgres's `pg_sequences` (`Data/PostgresMaintenance.cs`), both only to carry the id counters through a backup and restore, reading and clearing EF Core's own SQLite migration lock (`__EFMigrationsLock`, `Data/SqliteMaintenance.cs`) when a killed upgrade left it behind, and, in `Services/Backups/BackupDatabase.cs`, `PRAGMA integrity_check` on an extracted copy of a backup and `PRAGMA busy_timeout` on the two connections of a SQLite snapshot (the snapshot itself uses SQLite's online backup API, not SQL). A migration may also use `migrationBuilder.Sql` for a data fix-up its schema change needs (e.g. resolving duplicates before a unique index is built). Raw SQL is also fine against the separate r18.dev dump DB (`Javbuddy.r18dev.db`), since it's an imported reference dataset, not app data. `Services/R18Dev/R18DevDumpStore.cs` and `R18DevDumpStore.Catalog.cs` only query it; `R18DevDumpImporter.cs`, with `R18DevCatalogFacets.cs` for the catalog's extra columns and indexes, writes each import to a new file and then replaces the old one with it.
- Don't create, edit, or delete anything in a real media library (a configured library root outside the repo).
- Before committing/pushing, run `dotnet format Javbuddy.slnx --verify-no-changes --include <files>` on just the files you changed or added (`git status --short`), not the whole solution. Use the full-solution form only when asked or when a change is broad (e.g. `.editorconfig`, `Directory.Build.props`).

## Structure & conventions

- Solution file is `Javbuddy.slnx`, covering the web project (`Javbuddy/Javbuddy.csproj`), the unit/component test project (`Javbuddy.Tests/Javbuddy.Tests.csproj`), the E2E test project (`Javbuddy.E2ETests/Javbuddy.E2ETests.csproj`), the benchmark harness (`Javbuddy.Benchmarks/Javbuddy.Benchmarks.csproj`) and the tool that takes the docs' screenshots (`Javbuddy.Screenshots/Javbuddy.Screenshots.csproj`), both run by hand, not in CI, as sibling project folders. `dotnet build Javbuddy.slnx` builds all five. For tests, run the two test projects separately (see "Testing") rather than `dotnet test Javbuddy.slnx` — that would also run the slow, browser-driven E2E suite.
- Razor pages/components should not inject `IDbContextFactory<AppDbContext>` or an integration client (`IJavinizerClient`, `IJellyfinClient`, etc.) directly for anything beyond a single read-only display query. Data mutation and any non-trivial or cross-cutting query belongs in a service, called from the component.
- `Services/Infrastructure/` holds generic, domain-agnostic infrastructure (`ApiClientBase<TSettings>`, `EffectiveSettingsResolver<TSettings>`, `SingleRowSettingsRepository<TSettings>`, `IHasConnectionUrls`) — extend it for a new integration rather than hand-rolling HTTP/settings boilerplate again. Concrete services and per-integration clients (`Services/<Integration>/*Client.cs`) stay in `Services/` itself. Full layering detail: **docs/architecture.md**.
- A UI pattern (markup + logic) used in 2+ places belongs in `Components/Shared/`, not copy-pasted between pages. Full UI/reuse guidelines: **docs/ui-guidelines.md**.
- `.editorconfig` at the repo root encodes the project's actual formatting conventions (verified against the existing codebase, not aspirational) plus the built-in .NET analyzers (`EnableNETAnalyzers`/`AnalysisLevel` in `Directory.Build.props`).
- Declare an interface in the same file as its implementation (`Foo.cs` holds `IFoo` then `Foo`), not in a dedicated `IFoo.cs`. An interface with several implementations, or one implemented across layers or by a base type (e.g. `IScheduledTask`, `IHasConnectionUrls`, `IActorMetadataSource`), keeps its own file.
- Seal every class and record in the app project that nothing derives from; public test classes needn't be sealed. CA1852 (an error in `.editorconfig`) enforces it for types that aren't visible outside their assembly; the analyzer has no option for public ones and doesn't see a class declared in a `.razor` file, so `SealedTypesTests` checks every class. Leave a class open only when something really derives from it (`AppDbContext`, `OperationResult`).
- Primary constructors (C# 12) are the enforced style (`csharp_style_prefer_primary_constructors`) for classes/records whose constructor body is trivial (field assignment or a pure base-call forward) — don't add a traditional constructor+field pair where one would do. A constructor with real logic in its body (e.g. building a field from a lambda) is correctly left traditional.

## Testing

- Test project: `Javbuddy.Tests` (xUnit + bUnit for Razor component rendering + NSubstitute for mocking). Run with `dotnet test Javbuddy.Tests/Javbuddy.Tests.csproj`. While developing, run only the tests related to the change with `--filter` (e.g. `--filter "FullyQualifiedName~ActorService"`, matching the changed class or namespace and its tests); run the full suite only when asked, before a release, or when the change is cross-cutting (shared infrastructure, DB schema, DI registration).
- DB-backed tests use `Javbuddy.Tests/TestSupport/TestDbContextFactory.cs`, an `IDbContextFactory<AppDbContext>` backed by an in-memory SQLite connection — this exercises the real provider (constraints, indexes, conversions), unlike EF Core's `InMemory` provider. Reuse it rather than adding a second DB test double. With `JAVBUDDY_TEST_POSTGRES` set to a server connection string the same tests run on PostgreSQL (CI runs both); bUnit component tests use `TestDbContextFactory.ForComponents()`, which stays on SQLite. When a change touches queries or the schema, run its tests on both providers — see **docs/database-workflow.md**.
- A test class that can't run next to others (it touches process-wide state) goes in a named collection (`Javbuddy.Tests/TestSupport/*Collection.cs`) and gets `[Trait(SerialTests.Trait, SerialTests.Value)]`, which sends it to CI's serial job; `SerialTestsTests` checks the two go together.
- Tests never depend on files on a developer's machine. `test-jav/`, `test-jav-nfo/` and the dev databases exist only for running the app by hand; a test builds its own fixture in a temp dir (or uses `TestDbContextFactory`) instead of reading a real local path.
- New non-trivial service method → add an xUnit test. New non-trivial shared component (`Components/Shared/`) → add a bUnit test. Pure-function static helpers (mappers, normalizers, formatters) are the cheapest to test — no mocking needed — so don't skip them.
- E2E test project: `Javbuddy.E2ETests` (xUnit + Playwright, real headless Chromium against a real Kestrel socket — not bUnit's in-process render). Run with `dotnet test Javbuddy.E2ETests/Javbuddy.E2ETests.csproj`. Reuses one shared app+browser fixture (`Javbuddy.E2ETests/Fixtures/E2EFixture.cs`) with an isolated, throwaway SQLite file per run, never a developer's real database — see the `playwright-blazor` skill for the fixture details and first-run browser-download notes.
- E2E tests are for what needs a real browser/SignalR circuit to catch (page actually renders and hydrates, a component's real CSS/JS, playback, scrolling, focus, a WebSocket reconnect). There are about 100 classes: page loads in `SmokeTests/`, user flows in `Flows/`. bUnit stays the default for component-level testing; don't repeat bUnit coverage here.

## Versioning

- Javbuddy follows Semantic Versioning (`MAJOR.MINOR.PATCH`); the current version is shared by all projects through `<Version>` in `Directory.Build.props`.
- `CHANGELOG.md` (Keep a Changelog format) is the source of truth for shipped history. Every user-facing change adds an entry under `## [Unreleased]` as part of the same change, not a follow-up step — see `docs/feature-workflow.md` step 6.
- For releases before `1.0.0`, breaking changes may increment the minor version, as stated in `CHANGELOG.md`. After `1.0.0`, use a major increment for breaking changes, a minor increment for backward-compatible features, and a patch increment for backward-compatible fixes.
- What SemVer protects (and what it doesn't) is defined in **docs/compatibility.md**; a change to anything it covers follows its rules (additive-only within a major version, deprecate before removing, `Breaking:` CHANGELOG entry).
- A release bump = move `[Unreleased]`'s entries under a new dated `## [x.y.z]` heading, and update `<Version>` in `Directory.Build.props` to match.

## Git hygiene

- Don't bundle an unrelated README edit into a feature commit.
- Don't commit unless explicitly asked.
- Use the Conventional Commits format for commit messages: `<type>[optional scope][!]: <description>` (for example, `feat(movies): add actor filter`). Use a concise imperative description.
  - Common types: `feat`, `fix`, `docs`, `refactor`, `perf`, `test`, `build`, `ci`, `chore`, and `revert`.
  - `feat` indicates a minor release and `fix` indicates a patch release. Add `!` after the type or scope for a breaking change and explain it in a `BREAKING CHANGE:` footer. Breaking changes indicate a major release after `1.0.0`; before `1.0.0`, this project permits them in a minor release. Other types do not by themselves determine the version bump.
  - Use a prose body to explain the reason for the change and how it was verified. Add issue references such as `Refs #<n>` or `Closes #<n>` when relevant.
  - Trailers: `Co-Authored-By: <current model name> <noreply@anthropic.com>`, naming whichever model actually made the change — not a hardcoded name. No agent-specific session metadata line.
  - Full request-to-commit workflow: **docs/feature-workflow.md**.

## Parallel work / worktrees

- Use a subagent for independent research, testing, or review work that would flood the main context. Every brief must include the repository path, relevant context, constraints, expected evidence, and required output; subagents do not inherit the conversation and cannot ask the user questions.
- For read-only codebase research, ask the child to read `AGENTS.md`, consult `docs/codebase-map.md`, verify findings against real files, avoid all writes, and cite `path:line` evidence. Keep small single-file lookups in the main session.
- Worktrees live as sibling directories to the repo, e.g. `../javbuddy-worktrees/<branch-name>/`, not nested inside it — keeps `bin`/`obj` and any running app instance isolated per worktree.
- Worktree directory name matches the branch name.
- Use a worktree when independent parallel agent sessions each need their own working build; a plain branch + `git switch` is enough for normal sequential work.
