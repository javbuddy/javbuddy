# Contributing to Javbuddy

Thanks for taking an interest. Bug reports, feature ideas and pull requests are welcome.

## Before you start

- Check the existing issues first. For anything beyond a small fix, open an issue to talk it through before writing code.
- Javbuddy covers adult content by nature; see the [content note in the README](README.md#disclaimers). Keep screenshots, test data and fixtures fictional and non-explicit.

## Building and testing

Requires the .NET 11 SDK, plus `ffmpeg` and `ffprobe` on the `PATH` for the media features.

```bash
dotnet build Javbuddy.slnx
dotnet test Javbuddy.Tests/Javbuddy.Tests.csproj
dotnet format Javbuddy.slnx --verify-no-changes --include <files you changed or added>
```

CI runs the format check on the whole solution, the unit tests on SQLite, the same tests without the component tests on PostgreSQL, and the E2E tests.

If your change touches queries or the database schema, run its tests on PostgreSQL too. Point them at a PostgreSQL 18+ server they may create and drop databases on (details in [Database workflow](docs/database-workflow.md#testing-on-postgresql)):

```bash
JAVBUDDY_TEST_POSTGRES="Host=localhost;Port=5432;Username=postgres;Password=postgres" \
  dotnet test Javbuddy.Tests/Javbuddy.Tests.csproj
```

The E2E suite drives a real headless Chromium and is slower, so run it separately and only when your change touches something that needs a real browser:

```bash
dotnet test Javbuddy.E2ETests/Javbuddy.E2ETests.csproj
```

Tests never read files from your machine: they build their own fixtures in a temp directory or use `Javbuddy.Tests/TestSupport/TestDbContextFactory.cs`. A new non-trivial service method gets an xUnit test, and a new shared component gets a bUnit test.

### Contract snapshots

`Javbuddy.Tests/Snapshots/` holds the public contract as files: `openapi.json` (the routes and schemas of `/api/v1`, with the values, limits and default of each parameter and field), `mcp-tools.json` (every MCP tool with its arguments, result fields and hints, the ones behind `Mcp__AllowDestructive=true` and `Mcp__AllowWatchHistory=true` each listed apart), `mcp-prompts.json` (the MCP prompts with their arguments) and `contract-values.json` (what neither schema can say: which way each movie sort goes when `desc` is left out, and a few limits that belong to no parameter). `ContractSnapshotTests` fails when the app no longer matches them and lists what differs, in two groups:

- **Added or loosened**: a new route, response field, optional parameter, tool or prompt, or a limit that was raised or dropped. Fine to accept.
- **Removed or changed**: breaks clients, and [Compatibility](docs/compatibility.md) rules it out within a major version, unless clients can't notice: a request field is no longer required, a response field is never null any more, a new status code only answers requests that were refused before, a new limit belongs to a route that is new too, or only an MCP tool's hint changed. Otherwise undo it, or keep the old form next to the new one.

If every difference is intended, rewrite the files and commit them with your change:

```bash
JAVBUDDY_UPDATE_SNAPSHOTS=1 dotnet test Javbuddy.Tests/Javbuddy.Tests.csproj --filter "FullyQualifiedName~ContractSnapshotTests"
git diff Javbuddy.Tests/Snapshots docs/mcp-tools.md docs/configuration.md
```

CI only compares; it refuses to rewrite them. Descriptions, summaries, tags and order are left out of the files, so rewording a description needs no update, except the first sentence of an MCP tool's (see below). Some of the contract isn't checked here either, so take care when you change it: a rule that only a description states ("one of these" arguments, say), a limit a route enforces without an `[ApiLimits]` attribute, the status codes the routes really answer (only the documented ones are compared), and authentication.

A query parameter or request field that takes fixed values, or has a limit or a default, says so with `[ApiValues]`, `[ApiLimits]` or `[ApiDefault]` (`Services/Api/ApiInputAttributes.cs`), and a date sent as text with `[ApiDate]`, which put it in the OpenAPI document and so in the snapshot. Name the constant or set the operation itself reads, never a copy of it. `OpenApiInputLimitsTests` tries the values and limits the document gives against the running routes, and fails for a `sort`, `status`, `skip` or `take` without them. `ContractDefaultsTests` does the same for the defaults, the sort directions and the MCP tools' `take`. A limit of an MCP tool goes in `McpLimits` in `ContractSnapshotTests`, which puts it next to its argument in `mcp-tools.json`.

The same command writes the tables in [docs/mcp-tools.md](docs/mcp-tools.md), and the same test class fails when they don't match the app. They list every MCP tool with the first sentence of its description, so that sentence has to say what the tool does on its own, and whether it reads, writes or needs `Mcp__AllowDestructive=true` or `Mcp__AllowWatchHistory=true`. Only the part between the two `tools` comments is made from the code; the rest of the page is written by hand, so check when you add or change a tool whether "What you can ask" and "How the tools answer" are still right. A new tool class needs a heading in `McpToolsPage` (`Javbuddy.Tests/TestSupport/`). The upload script in [docs/configuration.md](docs/configuration.md#uploading-local-photos-from-an-assistant), between its two `upload-script` comments, is written and compared the same way: it is the one the prompt `upload_actor_photos` gives, so change it in `ActorPhotoUploadScript`.

Renaming a C# contract record renames its schema and shows as removed and added; that's fine when its fields stay the same.

### Package lock file

`Javbuddy/packages.lock.json` lists the exact version and hash of every NuGet package the app uses. A local build updates it when you change a package; commit it with the change. CI and the Docker build only accept what is in it: a version that doesn't match fails the restore with `NU1004`, and a package whose content changed with `NU1403`.

To fix `NU1004`, update the file and commit it:

```bash
dotnet restore Javbuddy/Javbuddy.csproj --force-evaluate
```

Don't do that for an `NU1403` on a version nobody changed: the package isn't the one that was reviewed, so find out why first.

- **Tests and benchmarks have no lock file.** `Directory.Packages.props` sets the versions of the packages they reference, but the hashes of packages only they use aren't checked, and neither are the versions of what those packages bring in. A leftover `packages.lock.json` in one of these projects fails the restore with `NU1005`; delete it.
- **Dependabot PRs** normally need nothing, because Dependabot updates the app's lock file itself. If one fails with `NU1004`, check it out, run the command above and push the result.
- **A new package in the app** goes in `THIRD-PARTY-NOTICES.md`, under its license. If it ships no license file, add the text from its source repository to `THIRD-PARTY-LICENSES.txt`; nothing checks this. The same goes for a package that a new or updated one brings in. A plain version update needs no change there.
- **.NET SDK updates** don't touch the lock file. `Microsoft.AspNetCore.App.Internal.Assets` (`blazor.web.js`) normally follows the SDK's patch version; `Directory.Packages.props` pins it instead, so update it together with the other ASP.NET Core packages. Keep it on the .NET version the app targets: Dependabot may offer the next major version, which doesn't belong to this runtime.
- **Runtime identifiers.** The lock file has a section for each platform the image is built for (`RuntimeIdentifiers` in `Javbuddy.csproj`). `dotnet restore -r` doesn't work in locked mode; restore without it and pass `-r` to `dotnet publish --no-restore`, as the `Dockerfile` does.

## Conventions

- Layering, UI patterns, database migrations and the codebase layout are written down in [Architecture](docs/architecture.md), [UI guidelines](docs/ui-guidelines.md), [Database workflow](docs/database-workflow.md) and the [Codebase map](docs/codebase-map.md). Read the ones your change touches.
- Inject `IDbContextFactory<AppDbContext>`, never a scoped `DbContext`.
- Every schema change needs a migration for both providers, `Migrations/Sqlite` and `Migrations/Postgres`, with the same name.
- Formatting follows `.editorconfig`; `dotnet format` enforces it.
- Don't build ahead of the issue: no extra features beyond what it asks for.
- Check anything that touches an external API (javinizer-go, Prowlarr, Jellyfin) against the real thing, and run the app to check UI changes rather than reading the code.

## Pull requests

- Add an entry under `## [Unreleased]` in [CHANGELOG.md](CHANGELOG.md) for every user-facing change.
- Update the README or docs if your change makes something they say wrong.
- Commit messages use [Conventional Commits](https://www.conventionalcommits.org/): `<type>[optional scope][!]: <description>`, with a concise imperative description (for example, `feat(movies): add actor filter`). Common types are `feat`, `fix`, `docs`, `refactor`, `perf`, `test`, `build`, `ci`, `chore` and `revert`. Mark a breaking change with `!` and explain it in a `BREAKING CHANGE:` footer. Use the body to explain why the change was needed and how you verified it.
- Keep each pull request to one change.

The full workflow is in [Feature workflow](docs/feature-workflow.md).

## Reporting security issues

Don't open a public issue for a vulnerability. See [SECURITY.md](SECURITY.md).
