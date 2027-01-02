# Compatibility and versioning

Javbuddy follows [Semantic Versioning](https://semver.org/). From 1.0.0 on, this page is the contract: everything under [What SemVer protects](#what-semver-protects) changes only in backward-compatible ways within a major version, and breaking it takes a new major version (2.0.0), listed in the [CHANGELOG](../CHANGELOG.md). Anything under [What it doesn't protect](#what-it-doesnt-protect) can change in any release.

- **Patch** (`1.2.3` → `1.2.4`): fixes only. Nothing you rely on below changes, except to do what this page or the reference docs already said it does.
- **Minor** (`1.2` → `1.3`): new features, added in a backward-compatible way: new routes, fields, optional parameters, MCP tools and prompts, settings, metrics.
- **Major** (`1` → `2`): may break something below, and the CHANGELOG says what and how to adapt.

Before 1.0.0, a breaking change may land in a minor release (`0.15` → `0.16`); the CHANGELOG marks each one **Breaking**.

A fix that makes Javbuddy do what its documentation already says (refusing a value the docs said was refused, say) isn't a breaking change, even when a script depended on the old behaviour. It is still listed in the CHANGELOG.

## What SemVer protects

For contributors: the routes and schemas of `/api/v1` (with their values, defaults and limits) and the MCP tools and prompts are committed as snapshots, and a test fails when one changes; see [Contract snapshots](../CONTRIBUTING.md#contract-snapshots) for how to accept an addition.

### The JSON API (`/api/v1`)

The routes, parameters, request bodies, response shapes and status codes of `/api/v1`, as documented in its interactive reference at `/api/docs` (the OpenAPI document at `/api/v1/openapi.json`) and the conventions in [Architecture › Public API](architecture.md#public-api-adapter-layer). Within `/api/v1` only additive changes are made:

- **Allowed in a minor release:** a new route; a new field in a response; a new optional parameter or optional request-body field, whose absence keeps the old behaviour; a new value in an enum the API *accepts* (a new `sort`, a new filter value); raising a limit (a larger maximum `take`).
- **Breaking, so not in `/api/v1`:** removing or renaming a route, field or parameter; making an optional parameter or field required; changing a field's type or meaning; changing a default (such as the direction a sort takes when `desc` is left out: ascending for the text sorts, descending for dates, sizes and counts, with an explicit `desc` always winning; `GET /movies/missing`, which has no `sort`, is the exception and goes oldest first); removing or renaming an enum value; lowering a limit; answering a status code the route didn't document for a request it used to accept. Such a change goes to a new `/api/v2`, and `/api/v1` keeps working alongside it for at least the rest of that major version.

**Enum values in responses may grow.** A response field with a fixed set of values (a movie's `status`, a drift kind, a torrent state) can gain a new value in a minor release when Javbuddy gains the thing it describes. A client must tolerate a value it doesn't know (treat it as "other", or skip the item) rather than fail. An existing value is never renamed or removed within `/api/v1`. Enum values, and the fixed values a parameter such as `sort` takes, are always the camelCase names the reference lists (such as the drift `javbuddyChanged` or the tag sort `mostUsed`), never numbers. A query-string parameter takes them in any casing, but send them exactly in a request body, where a number or another casing is refused with a 400. The same goes for the few fixed values that aren't camelCase names: a version's `vrType` (`VR180 SBS`), an actor's `cupSize` (`E`) and a release's `resolution` (`1080p`).

**What the document says about requests can grow.** The OpenAPI document lists the values a parameter or request field takes (`enum`) and gives the limits (`minimum`, `maximum`, `maxItems`, `maxLength`) and defaults (`default`); a later minor release can add a value or raise a limit, so a client generated from an older document may refuse to send what a newer Javbuddy would take. Generate it again to use the addition. Such a client may also refuse a few spellings the server accepts in a query string: an empty `sort` or `status` (the same as leaving it out), another casing, or spaces around the value.

**What a movie's `status` says depends on what the answer is about**, and the reference has a separate enum for each:

| Where | Values | Meaning |
| --- | --- | --- |
| A tracked movie: `/movies` and everything under it except `/movies/status`, an actor's movies, `/search`, and the `previousStatus` of a deleted movie (`ApiMovieStatus`) | `wanted`, `got` | Whether you own it. It stays `wanted` while its torrent downloads. |
| A release code: `/movies/status`, `/movies/lookup`, `/parse`, every `/catalog` route and an actor's missing releases (`CodeLibraryStatus`) | `untracked`, `wanted`, `downloading`, `got`, `deleted` | Where the library stands on the code. `downloading` is a wanted movie with an active torrent: queued, downloading, seeding or completed, and neither sorted nor removed from the queue. |

The `status` filter of `GET /catalog/releases` takes `all`, `untracked`, `wanted` or `got`. Its `wanted` means tracked but not owned yet, so the releases it lists say `wanted` or `downloading`, and `total` counts both. The MCP tools give the same values as the routes they match: `check_codes`, `lookup_movie`, `parse_release_title`, `browse_catalog`, `get_catalog_release` and `get_actor_missing_releases` those of a release code, the movie tools those of a tracked movie.

**A request body may hold only the fields the reference lists.** Any other field, also inside a nested object, is refused with a 400 naming it (`filter.studio`), and nothing is changed: a misspelled filter must not pass for one left out. The same goes for the text fields of a multipart upload (`albumId`); its files are taken under any other field name. So a client that sends a field added in a later release gets a 400 from an older Javbuddy instead of having the field ignored. Send such a field only when the server is new enough (`version` in `GET /api/v1/system/status`), or leave it out after a 400 that names it. This is only about request bodies: an unknown query-string parameter is still ignored, and in the other direction a client must ignore a response field it doesn't know.

**Errors** keep their status codes and the RFC 7807 ProblemDetails shape, including the field a 400 names. The human-readable `title` and `detail` text isn't covered: match on the status and the field, not on the message. Any route that takes a body can answer `413` when the body is over the server's limit (30 MB; the photo and portrait uploads have their own). Any route can answer `400` to a request for a host name that Javbuddy doesn't answer to (see [Host names](configuration.md#host-names)). Any route that saves can answer `503` with a `Retry-After` header while the SQLite database is being compacted: the change was not saved, or not all of it, so send the request again after that many seconds.

**Authentication**: the key in the `X-Api-Key` header or as `Authorization: Bearer <key>` (see [Public API](configuration.md#public-api)). A key in the query string (`?apikey=`) isn't accepted.

**Task slugs** (the `{slug}` in `/system/tasks/{slug}` and the `slug` of a task or run) are covered: an existing task's slug isn't renamed or removed, and new tasks may be added. A task's `name` (`taskName` on a run) is the wording shown in the UI and can change, so address tasks by slug.

The OpenAPI document describes the contract; its formatting (property order, schema names of anonymous types, descriptions, examples) isn't part of it, only what it says about the wire.

### The MCP server (`/mcp`)

MCP has no version segment in its address, so its surface is covered directly. Saved assistant setups and your own prompts that name tools keep working within a major version:

- **Tool names.** A tool is never renamed or removed within a major version. New tools may be added in a minor release.
- **Arguments.** Argument names and which ones are required, including a "one of these" rule that only the tool's description states (`move_actor_photo` needs `albumId` or `removeFromAlbum: true`). A new optional argument may be added; a new required one, or making an optional one required, is breaking. Limits (`take` 1-100) are not lowered. What happens to an argument a tool doesn't have isn't covered: most are ignored, but a tool that makes changes refuses a name that is almost right, and a new argument can make one so.
- **Prompts.** As for tools: a prompt's name, its arguments and which of them are required don't change within a major version, and a new prompt or optional argument may be added. The text a prompt returns may change in any release, and so may its title and descriptions.
- **Task slugs.** The values `run_task` takes and `list_tasks` returns, as for [the API](#the-json-api-apiv1).
- **Argument enum values.** The values an argument lists in its input schema's `enum` (spelled as in the REST API). New values may be added; existing ones are not renamed or removed.
- **Result shapes.** A successful result's `structuredContent` (and the JSON text block that repeats it) follows the tool's output schema and grows only additively, as `/api/v1` responses do, with the same rule for enum values in results.
- **Authentication.** The key, sent the same ways as the API key: `Mcp__Key` when it's set (which `/api/v1` then refuses), otherwise `Api__Key` (see [MCP server](configuration.md#mcp-server)).
- **Gating.** A tool that's offered with the default settings isn't moved behind `Mcp__AllowDestructive=true` within a major version, nor the other way round. That includes `rescan_movie`, which may crop a landscape `poster.jpg` in the movie's folder, and `run_task`: both are on by default on purpose (see [MCP server](configuration.md#mcp-server)). The same goes for `Mcp__AllowWatchHistory=true`: without it, no tool starts to say what was watched, and the arguments that need it (`watched` of `list_movies`, the area `watched` of `get_library_statistics`) stay listed but refused.

Not covered: the one-line summary text block, tool and argument descriptions, the text of tool errors, and the hints a tool carries (read-only, destructive, idempotent, open world). A hint may be corrected in any release, so an assistant's app may start or stop asking before it uses a tool.

### Configuration (environment variables)

The names of the settings in the [configuration reference](configuration.md), the values each accepts, and what they do. Renaming a setting keeps the old name working, with a warning at startup naming the old name and its replacement, as `Javinizer__ApiToken` → `Javinizer__ApiKey` and `FlareSolverr__*` → `ChallengeSolver__*` do. A deprecated name is removed only in a major release. Changing a default in a way that changes what an existing install does is a breaking change.

The precedence rules (an environment variable overrides and locks its own field in the UI, see [Precedence & Behavior](configuration.md#precedence--behavior)) are covered too.

### Media, download and image addresses

The addresses users save outside Javbuddy (in players, scripts, bookmarks and reverse-proxy rules) and that the API and DeoVR hand out:

- `/stream/movies/{movieId}` (with `?fileId=`), `/subtitles/movies/{movieId}/{index}`
- `/downloads/backups/{fileName}`
- `/deovr`, `/deovr/movies/{movieId}` and the stream, subtitle, timeline and thumbnail addresses its JSON links to
- `/image-cache/{code}/{role}/{variant}`, `/image-cache/{code}/extrafanart/{index}/{variant}`, `/actor-image/{actorId}/{variant}`, `/actor-photo/{photoId}/{variant}`, `/scene-image/…`, `/highlight-image/…`, `/apex-image/…` and `/trickplay/…`

The shape of each address is covered. The values inside one (a `variant`, a trickplay `identity`, the `?v=` cache buster) are only covered as the API or DeoVR give them out: build these URLs from what the API returns rather than putting them together yourself. `/downloads/clips/{token}` links are one-time and expire, so they're not covered.

Javbuddy is served at a host's root (its own port or subdomain). Sub-path hosting (`https://example.com/javbuddy/`) is not supported; see [Reverse proxy](reverse-proxy.md).

### Health and metrics

- `/healthz/live` and `/healthz/ready`, unauthenticated, for container and Kubernetes probes: `live` answers `200` while the process is up, `ready` answers `200` once the database is reachable and `503` while it isn't. A ready check may be added in a minor release.
- `/metrics`: the names, types and label names of Javbuddy's own series, as listed in the [Metrics table](configuration.md#metrics-prometheus), which is the contract. The values listed for `status`, `outcome`, `task`, `gate` and `reason` are kept, spelled as listed; a new value may be added. The `outcome` words are the same on every series (`succeeded`, `failed`, `cancelled`, and `interrupted` for task runs), and `task` is the task's fixed slug, as in the API, not its display name. The labels whose values come from your library or the build (`codec`, `container`, `resolution_bucket`, `operation`, `version`) are covered by name only: the values the docs give for them are examples, and they can gain values in any release. A series may be added in a minor release. The ASP.NET Core, HttpClient, .NET runtime and EF Core series come from OpenTelemetry instrumentation and follow its conventions, not this page.

### Files Javbuddy writes

- **`.nfo` files.** The elements Javbuddy writes when it creates an `.nfo` or pushes its metadata into one, listed in [Local library format › What Javbuddy writes](local-library-format.md#what-javbuddy-writes). New elements may be added in a minor release; an element isn't renamed, removed or given a different format within a major version. What Javbuddy *reads* (the dialects in the same doc) only grows.
- **`poster.jpg`.** A rescan of a movie and a finished sort overwrite a landscape `poster.jpg` in the movie's folder with a portrait crop and don't keep the original, as described in [Local library format › Landscape posters](local-library-format.md#landscape-posters). This is intended. A way to turn it off or to keep the original may be added in a minor release.
- **The library folder layout** Javbuddy reads and organizes into, as in [Local library format › Folder layout](local-library-format.md#folder-layout) and the two sections after it: where a movie's folder can be, how its name is matched to a code, and which files in it are read. More layouts and names may be recognized in a minor release; one described there keeps working within a major version, except where that page says something isn't guaranteed.
- **The object store** (`ObjectStore__Path`): the `actor-images/<2 hex>/<guid>.<ext>`, `movie-covers/<CODE>.<ext>` and `trickplay/<CODE>/<identity>/<n>.webp` key prefixes (an `<ext>` of `copy.webp` marks a copy of a converted image whose original was never kept) described in [Application Data](configuration.md#application-data). An existing store is always read by a newer version; a change of layout ships with a migration that moves the files, and a new prefix may be added. The image cache (`ImageCache__Path`) is disposable and not covered.
- **Backup archives.** A backup made by any earlier version (backups exist since 0.3.10) can be restored or imported by any later one: it's migrated to the current schema on restore. (Imports are limited to 4 GB; a larger backup is [copied into the backup folder](getting-started.md#restoring-a-backup-over-4-gb-on-another-server) instead.) A backup made by a newer version than the one running is refused, with a message saying to update Javbuddy, both when its database has migrations this build doesn't know and when its `backup.json` declares a `FormatVersion` higher than this build reads (currently `1`; backups from before the field existed count as `1`). The archive is a zip with exactly `Javbuddy.db` (a SQLite file, whichever database provider made it) and `backup.json`.

### Upgrades and Docker image tags

- **Upgrade from any earlier version straight to the latest**, from any 0.x at or after 0.1.0 (SQLite) or 0.16.0 (PostgreSQL), with no need to step through the versions in between. Released migrations are never squashed, so this keeps holding (see [Database workflow](database-workflow.md#ef-core-migrations)). Before it applies migrations to an existing database, Javbuddy writes a pre-upgrade backup, and it refuses to start, leaving the database untouched, if it can't. Downgrading isn't supported: an older version refuses to start on a database a newer one migrated (0.16.1 and earlier start anyway and can damage it), and your rollback is a backup (see [Upgrading](getting-started.md#upgrading)).
- **Image tags** on `ghcr.io/javbuddy/javbuddy`: `:latest`, `:X`, `:X.Y` and `:X.Y.Z` are published only by a release. `:X.Y.Z` never moves; `:X.Y` is the highest version of that minor line; `:X` is the highest version of that major version, so it never pulls a breaking change; `:latest` is the highest version of all, including a new major version. Publishing a patch for an older version, or running a release again, moves none of them back (from the first release after 0.21.0 on). Pre-releases, and a version whose image was never published, don't count for these tags. A pre-release gets only its full `:X.Y.Z-…` tag. `:edge` and `:sha-<short>` are builds of `main` and carry no guarantee at all.

## What it doesn't protect

- **The database schema.** Tables, columns and their meaning change with any release that ships a migration. Don't write to Javbuddy's database from outside it, and don't build on reading it directly; use `/api/v1` or MCP. The same goes for the r18.dev reference database and the files under `file-operations/` in the data folder.
- **The web UI.** Page layout, wording, and the UI's own routes: `/movies/…`, `/settings/…`, and the actor pages, which are addressed by the actor's display name (`/actors/{name}`), so a bookmark to one breaks when the actor is renamed. Link to things through the API's ids instead.
- **Log messages**, their wording and levels, and the text of error messages anywhere.
- **Internal code**: the services, components and classes inside the app. Javbuddy isn't a library.
- **The OpenAPI document's formatting** beyond what it says about the wire (see above).
- **Integrations' own contracts** (javinizer-go, Prowlarr, qBittorrent, Jellyfin, FlareSolverr/Trawl): Javbuddy supports the versions named under [Supported versions](configuration.md#supported-versions) and may raise the minimum in a minor release when an integration requires it, listed in the CHANGELOG.
- **Unreleased builds**: anything only on `:edge` or a `:sha-…` image can change or disappear before it's released.

## Deprecations and the CHANGELOG

When something covered above has to change:

1. Within a major version, the old form keeps working next to the new one: an old setting name with a startup warning, an old API field kept alongside its replacement, an old route answering as before. The CHANGELOG entry that adds the replacement says the old form is deprecated.
2. The old form is removed only in the next major version.

Every user-facing change has a CHANGELOG entry under its release. A change that requires you to do something (edit a setting, update a script, a bookmark or a reverse-proxy rule) starts with **Breaking:**, or **Breaking (API)**, **Breaking (MCP)**, **Breaking (Docker)** and the like for one surface, and says exactly what to change. After 1.0.0 such entries only appear in a major release. Read the entries for every version between yours and the new one before upgrading.
