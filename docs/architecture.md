# Architecture

Consolidates the layering rules already stated piecemeal in `AGENTS.md` — no new architecture invented here, just gathered in one place with more room to explain the "why." For a concrete map of what's actually in each directory today, see **docs/codebase-map.md**.

## Solution layout

`Javbuddy.slnx` covers three sibling project folders:
- `Javbuddy/` — the Blazor Server app itself.
- `Javbuddy.Tests/` — xUnit + bUnit (component rendering) + NSubstitute (mocking) unit/component tests.
- `Javbuddy.E2ETests/` — xUnit + Playwright, driving a real headless Chromium browser against a real Kestrel instance.

`dotnet build Javbuddy.slnx` builds all three; test projects are run separately (`dotnet test <project>.csproj`), not via `dotnet test Javbuddy.slnx`, since that would also run the slow E2E suite.

## Blazor Server constraints

A Blazor Server circuit is long-lived — it survives across many renders and background work, unlike a typical web request. A scoped `DbContext` captured once at circuit start would go stale and isn't safe to use concurrently from background tasks (timers, SignalR callbacks) that can run alongside the UI thread. That's why every service and component injects `IDbContextFactory<AppDbContext>` and creates a fresh, short-lived context per operation, never a directly-injected scoped `DbContext`.

The same long-lived-circuit reasoning is why Blazor CSS isolation (`.razor.css`) matters here more than in a typical SPA: styles are scoped per component file, and identical class names in two different `.razor.css` files do not share rules. Copy the CSS you need into the new component's own file rather than assuming reuse — see `docs/ui-guidelines.md` for the concrete pattern.

## Service layering

`Services/` holds concrete app services and pure-function helpers — anything with knowledge of Javbuddy's domain model. For the current, concrete list of what's in `Services/` (and `Components/Pages/`, `Components/Shared/`, and where each area's tests live), see **docs/codebase-map.md** — kept separate from this file specifically so an added/renamed service doesn't require touching the architectural narrative below.

`Services/Infrastructure/` holds generic, reusable infrastructure with **no** app-domain knowledge:
- `ApiClientBase<TSettings>` — shared HTTP timeout/error handling for integration clients.
- `EffectiveSettingsResolver<TSettings>` — env-var-or-DB settings resolution.
- `SingleRowSettingsRepository<TSettings>` — persistence for the single-row settings pattern.
- `IHasConnectionUrls` — a small contract those settings types implement.
- `ThrottledScrapeClientBase<TSettings>` / `EnrichmentSourceSettingsService<TSettings>` — the shared client plumbing (settings, per-instance request throttle, configured `HttpClient`, connection test) and settings persistence for the scraped actor-metadata sources (minnano-av.com); `TSettings` implements `IEnrichmentSourceSettings`.
- `IChallengeSolverClient` / `FlareSolverrClient` (`ChallengeSolverClient.cs`) and `ScrapeChallenge` — the optional FlareSolverr-compatible `/v1` client (`ApiClientBase`, own single-row settings) and the challenge detection / `ScrapeBlockedException` `ThrottledScrapeClientBase.FetchHtmlAsync` uses: plain request first, repeated through the solver only on a challenge and unless the source's `UseChallengeSolver` (default on, `<Source>__UseChallengeSolver` overrides) is off.
- `BestEffortFile`, `DiskSpaceGuard`, `ScraperDefaults` — small shared helpers: cleanup-only deletes that never throw for routine IO failures, a free-space preflight, and the browser user agent the scrapers send.
- `LinkRepointer` — moves a merged-away entity's join rows onto the survivor without duplicating links the target already has (tag and actor merges).
- `RequestBaseUrl` — the absolute address a request came in on, with the scheme from a reverse proxy's `X-Forwarded-Proto`, for links a client follows back (DeoVR's JSON, the OpenAPI document's server).
- `EnvConfig` — the typed reads (`GetBool`, `GetList`, `AllSet`) behind every integration's `*EnvConfig` class.
- `ApiKeyAuthentication` — a shared-key authentication handler (`X-Api-Key` header or `Authorization: Bearer`, never the query string; compared in constant time; a 401 ProblemDetails challenge; a wrong key is logged at Warning with the remote address). It's registered as a named scheme that only the public API's authorization policy uses, never as the default scheme, so it guards nothing else.
- `IObjectStore` / `IObjectStoreProvider` (`ObjectStore.cs`) — durable storage addressed by string keys and streams, never paths. There's one store, under `ObjectStore:Path`; each `ObjectStoreArea` (actor images, trickplay) is a key prefix in it (`PrefixedObjectStore`), the way one S3 bucket would hold them, so a non-filesystem backend is one more `IObjectStore`. `FileSystemObjectStore` is the only implementation today: keys are relative paths, writes are atomic (temp file + rename). The domain wrappers (`ActorImageDataStore`, `TrickplayStore`) keep their layout and indexes (DB rows) on top; tools that need a real file (ffmpeg, upload staging) use local temp and write the result to the store. The disposable image cache is not an object store.
- `BackgroundJobRunner` — application-owned execution for user-triggered work that must outlive the page that queued it (own DI scope per job, exceptions logged, cancelled and awaited on shutdown). Components queue work through a domain launcher (`ScheduledTaskLauncher`, `ActorBatchEnrichmentLauncher`) instead of a detached `Task.Run`, and pass immutable inputs so a job never retains the component.

`Services/<Integration>/*Client.cs` — one subfolder per external integration, each client extending `ApiClientBase<TSettings>` rather than hand-rolling timeout/error/settings boilerplate again. A few per-subject subfolders (local filesystem scanning, a native library wrapper, a local SQLite dump reader) aren't HTTP integrations and don't extend `ApiClientBase`.

`Services/Tasks/` holds the background task scheduler and individual task implementations (System > Tasks).

Dependency direction: Razor pages/components → concrete services (`Services/<Group>/*Service.cs`) → integration clients / `Infrastructure/` / `IDbContextFactory<AppDbContext>`. Components should not inject `IDbContextFactory<AppDbContext>` or an integration client directly for anything beyond a single read-only display query — mutation and non-trivial or cross-cutting queries belong in a service.

## Public API (adapter layer)

The JSON API under `/api/v1` is a thin adapter over the same services the pages use, with no domain logic of its own:

> endpoint (`Startup/Api/*ApiEndpoints.cs`) → `Services/<Group>/*Service` → clients / `IDbContextFactory<AppDbContext>`

- `Startup/ApiEndpoints.cs` maps one `/api/v1` route group that requires the `Api` policy (the API-key scheme above) and skips antiforgery. Each area's routes are in their own `Startup/Api/*ApiEndpoints.cs` file. Without `Api__Key` configured, nothing under `/api` is mapped, so it all answers 404.
- Endpoints never touch `IDbContextFactory` and never call an integration client. The download routes (`ReleaseApiEndpoints`, `ActivityApiEndpoints`) do take `IProwlarrClient` / `IQBittorrentClient` as parameters, but only to hand them to `ApiDownloadOperations`, which uses them to check the integration is configured (a 503 before any work), run the Prowlarr search and read the live torrent list; the endpoint body is a one-line call. When the API needs a read that doesn't exist yet, it's added as a service method with a test.
- Endpoints never return EF entities. They return the records in `Services/Api/Api*Contracts.cs`, the public contract, built by the pure static `ApiMappers`. The JSON conventions belong to the contract types, not to the app's global JSON options, so Blazor and DeoVR output is unaffected: camelCase, UTC dates, and enums as camelCase names (`wanted`, `got`, `javbuddyChanged`): every enum on the wire is API-owned, carries `ApiEnumConverter` on its type (a body must give the exact name: integers, other casings and comma-joined names are refused; a schema transformer in `ApiDocsEndpoints` puts the names in the OpenAPI document) and spells each name out with `JsonStringEnumMemberName`, and `ApiMappers` maps the app's own enums (`MovieStatus`, `MovieContentType`, `NfoDriftKind`, `DiscoveredMovieStatus`) to them explicitly, so renaming a domain enum member can't change the contract. Errors are RFC 7807 ProblemDetails: 404 for an unknown id or code (checked before the write, never read from a service's message), 400 for a bad body, 409 for a task or .nfo push already running, a code already tracked or a name another actor or tag already has (read from the service's typed result), 422 for a service that refused (its message, with server paths redacted), 502/503 for an integration that failed or isn't configured, and 503 from the r18.dev catalog routes while its dump isn't imported. Writes go through the same services the pages use, and setters are idempotent (`Set*`, not the UI's toggles). A breaking contract change goes to `/api/v2`.
- A call that acts on a large earlier result (applying a javinizer-go fetch, grabbing a Prowlarr release) doesn't take it back from the client: `ApiHandoffCache` holds it in memory under an opaque id for 30 minutes, bound to the movie it was made for, and a miss is 410 Gone. A grab claims the release out of the cache in one atomic step before sending it, so two concurrent or retried grabs of one `releaseId` can't both send it; a grab that is refused (422) puts the release back so the id can be tried again, while one that throws doesn't, since qBittorrent may already have the torrent.
- Naming and shape conventions every route follows (settled before 1.0, #279): a creation time is `addedAt`; a tag's parent is `parentTagId` in requests and responses alike; a list is paged with `skip`/`take` and a short list (search, suggestions, related releases) takes `take` alone, never `limit`; `desc` defaults to true whether or not `sort` is sent; a boolean filter such as `favorite` filters both ways (`true`: only those, `false`: only the others, left out: all); every on/off setter is a `PUT` taking `{"value": bool}` and answering the resource; a bulk operation is a `POST` (`…/bulk`, `/queue/remove`), never a `DELETE` with a body; a `201` carries a `Location` that a `GET` answers; and a value is also given in structured form where its string form packs several (`width`/`height` beside `resolution`, `genreItems` beside the `Parent##Name` genre values).
- `Startup/ApiDocsEndpoints.cs` serves the OpenAPI document (`/api/v1/openapi.json`, built-in `Microsoft.AspNetCore.OpenApi`, limited to `/api/v1`) and the Scalar UI (`/api/docs`). Both are anonymous, and every route declares its tags, summary and responses so the document matches what it returns.
- Logic both adapters need that is more than a service call (validation, caps, resolving a code, paging, choosing the error) lives in `Services/Api/Api*Operations.cs`, static methods that return an `ApiOutcome<T>`: a contract value or an `ApiError` with a kind (invalid, not found, conflict, gone, unprocessable, bad gateway, unavailable). `Startup/Api/ApiOutcomeResults.cs` turns an `ApiError` into the ProblemDetails status above.

### MCP server (second adapter)

`/mcp` is a second adapter over the same layer, built on the `ModelContextProtocol.AspNetCore` SDK:

> tool (`Services/Mcp/*Tools.cs`) → `Services/Api/Api*Operations` / `Services/<Group>/*Service` → clients / `IDbContextFactory<AppDbContext>`

- `Startup/McpEndpoints.cs` registers the server (stateless streamable HTTP) and maps `/mcp` behind the same `Api` policy, only when `Api__Key` is set and `Mcp__Enabled` isn't false (`McpEnvConfig`); otherwise `/mcp` isn't mapped and answers 404. `/mcp` counts as an API request, so its 401 and 404 are ProblemDetails, not the HTML not-found page.
- Tool classes are `[McpServerToolType]` classes, built per call by DI. They hold no domain logic: they resolve the friendlier arguments an assistant sends (`McpResolvers`: an id or a fuzzy code, an actor by name, a tag by name that never creates one), call the shared operations, and return the same contract records as structured content with a one-line summary (`McpToolResults`). The exception is the movie write tools: they answer a compact movie state (`McpMovieState`, built by `McpMappers` from the same `MovieDetail`) rather than the full detail, so a one-field change doesn't fill the assistant's context; the metadata tools add the edited fields' values, and `get_movie` keeps the full detail. An `ApiError` becomes a tool error whose text is the kind and message, with server paths redacted.
- Every tool states its hints (`ReadOnly`, `Destructive`, `Idempotent`, `OpenWorld`). No tool deletes a file in the media library or writes an `.nfo` file (deleting an actor, a photo, an album or an uploaded portrait removes the images Javbuddy stores for them, as the web UI does). Tools that act on an outside system in a way that's hard to undo, or delete records, are kept out of `McpEndpoints.ToolTypes`: `DestructiveToolTypes`, registered only with `Mcp__AllowDestructive=true`, holds them (`McpDownloadDestructiveTools`: grabbing a release, and removing a download from qBittorrent, which keeps its files; `McpLibraryDestructiveTools`: deleting a movie, actor or tag and merging actors or tags; `McpActorPhotoDestructiveTools`: deleting an actor's photo or album, or their uploaded portrait). A choice that would delete files or write `.nfo` files (`deleteFiles`, `updateNfoOnDisk`) is hard-coded off in these tools and offered only by the REST route.

## Data layer

EF Core with two first-class providers, SQLite (default) and PostgreSQL 18+ (`Database:Provider`), via `AppDbContext` (`PostgresAppDbContext` on Postgres, handed out through the same factory) and `IDbContextFactory<AppDbContext>` (see above). Schema changes ship as EF Core migrations that upgrade existing databases in place; recreating the DB from scratch is not an acceptable fallback.

Always inspect a freshly generated EF Core migration for spurious column renames before applying it — see `docs/database-workflow.md` for the full migration workflow, the two migration sets (`Migrations/Sqlite`, `Migrations/Postgres`) and the provider differences queries must respect.

There's also a second, independent SQLite database — `Javbuddy.r18dev.db` — imported from a downloaded r18.dev SQL dump (`Services/R18Dev/R18DevDumpImporter.cs`). It's a read-only reference dataset queried directly with raw SQL (`R18DevDumpStore.cs`), not through `AppDbContext`. Aside from encapsulated image-cache atomic upsert helpers (`Data/AppDbContextImageCacheExtensions.cs`), the connection PRAGMAs (`Data/SqlitePragmaInterceptor.cs`), the database upkeep the Database Maintenance task runs (`Data/SqliteMaintenance.cs`) and its Postgres counterparts (`Data/PostgresMaintenance.cs`), and the integrity check run on an extracted backup copy (`Services/Backups/BackupDatabase.cs`), raw SQL is not used against `AppDbContext` (see `AGENTS.md`'s Do's and Don'ts).

## Search/tooling note

This repo does not use RAG (retrieval-augmented generation) for code search, and shouldn't need to: it's one small-to-medium .NET solution, and Claude's native file search (Glob/Grep) plus Explore-agent-driven investigation already cover it at zero setup or maintenance cost. Reconsider only if the codebase grows by an order of magnitude or gains many more sibling repos that need cross-repo search.
