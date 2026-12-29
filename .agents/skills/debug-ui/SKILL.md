---
name: debug-ui
description: Use when debugging or verifying Javbuddy UI changes. Builds the app, drives it with the Orca browser or Playwright, and checks browser/server failures.
---

# Debugging the Javbuddy UI

Javbuddy is a Blazor Server app (`@rendermode InteractiveServer`, prerendering
on). Unit tests and `dotnet build` prove the code compiles — they don't prove
a page renders right, a JS interop call fires, or a circuit doesn't crash on
connect. For anything UI-facing, run the real app and drive it with the
browser. This skill is the loop that actually worked across several rounds of
live debugging in this repo.

## 1. Build

```bash
dotnet build Javbuddy.slnx
```

A running instance keeps serving the old build. Stop it before you rebuild, and
start it again afterwards.

## 2. Run it

Run it on throwaway data unless you need what's in the dev database. From the
repo root, in one background command (Claude Code: Bash with
`run_in_background`):

```bash
data=$(mktemp -d) && mkdir "$data/library" && echo "Throwaway data: $data"
ASPNETCORE_ENVIRONMENT=Development \
  Database__Provider=Sqlite \
  ConnectionStrings__Default="Data Source=$data/javbuddy.db" \
  DataProtection__KeysPath="$data/keys" \
  ImageCache__Path="$data/cache" \
  ObjectStore__Path="$data/objects" \
  Backup__Path="$data/backups" \
  LocalLibrary__RootPaths__0="$data/library" \
  LocalLibrary__RootPaths__1= LocalLibrary__RootPaths__2= LocalLibrary__RootPaths__3= \
  Javinizer__BaseUrl= Prowlarr__BaseUrl= QBittorrent__BaseUrl= Jellyfin__BaseUrl= \
  dotnet run --project Javbuddy --no-launch-profile
```

Use the `seed-dev-db` skill when the page needs rows. Without the variables, the
app opens `Javbuddy/Javbuddy.db`, which may hold real data.

Set all of those together. The app's cleanup tasks delete files in the object
store and image cache that the database it runs on doesn't know about, so a
throwaway database next to the dev folders destroys the dev database's files.

Development mode also loads `Javbuddy/appsettings.Development.json` if you have
one (it's git-ignored). The empty variables above switch off the integrations
and extra library roots it may set: the app writes artwork into the folders of
movies it finds under a root. Drop one of them only if the check needs that
integration (see section 5), and add more `RootPaths__N=` if the file lists more
than four roots.

To run on PostgreSQL, set `Database__Provider=Postgres` and point
`ConnectionStrings__Default` at an empty database of your own (and set
`Data__Path="$data"`); see `docs/database-workflow.md`.

`--no-launch-profile` skips `launchSettings.json` and falls back to Kestrel's
default `http://localhost:5000`. If that port is taken, set
`ASPNETCORE_URLS=http://localhost:5123` (or another free port) and use it below.
After starting, poll for readiness rather than assuming a fixed startup time:

```bash
curl -s -o /dev/null -w "%{http_code}\n" --retry 30 --retry-delay 2 --retry-connrefused http://localhost:5000/
```

The background command starting does **not** prove the app is ready. Trust the
`curl` check.

Stop the app when done: stop the background command, or

```bash
pkill -f "$PWD/Javbuddy/bin/"    # from the repo root: only this checkout's instance
pgrep -af "$PWD/Javbuddy/bin/"   # prints nothing once it has exited
```

## 3. Drive the browser

**In Orca**, use its built-in browser (the `orca-cli` skill;
`orca skills get orca-cli --reference references/browser.md` for the commands):

```bash
orca tab create --url http://localhost:5000/ --json      # note result.browserPageId
orca snapshot --page <id> --interactive                  # controls and their @eN refs
orca click --page <id> --element @e3
orca fill --page <id> --element @e4 --value "text"
orca screenshot --page <id>                              # prints a PNG path: open it
orca console --page <id> --limit 50
orca tab close --page <id>
```

**Outside Orca**, or if Orca's browser use is turned off, use Playwright from a
temp folder:

```bash
cd "$(mktemp -d)" && npm install playwright && npx playwright install chromium
```

```js
// drive.mjs, run with: node drive.mjs
import { chromium } from 'playwright';

const browser = await chromium.launch();
const page = await browser.newPage();
const errors = [];
page.on('pageerror', e => errors.push(e.message));
page.on('console', m => { if (m.type() === 'error') errors.push(m.text()); });

await page.goto('http://localhost:5000/');
await page.getByRole('link', { name: 'Actors' }).first().click();
// Wait for the new page's content: the URL changes before it renders.
await page.getByRole('heading', { name: 'Actors' }).waitFor();
await page.screenshot({ path: 'actors.png' });
console.log({ errors, errorUi: await page.locator('#blazor-error-ui').isVisible() });
await browser.close();
```

Either way:

- Find controls from the snapshot, roles and text, not guessed coordinates. Wait
  for the resulting UI state, not an arbitrary delay.
- A click that lands before the circuit is interactive is silently dropped. If
  nothing happens right after a page load, try again.
- Read the DOM or take a screenshot after each important action; a successful
  click call is not proof that the UI changed.
- If no browser can be started, report the blocker after a real attempt rather
  than claiming UI verification from code inspection.

## 4. Read back what happened

- **Browser errors**: check the console and whether `#blazor-error-ui` became
  visible (`orca console`, or the listeners in the script above) after the action
  that matters.
- **Server-side logs**: read the background command's output. **.NET's Console
  output can be block-buffered when redirected to a file instead of a real
  terminal** — a file read can look stale even while the process is producing
  output. If you need to see a log line *now*
  (e.g. diagnosing a circuit crash), add a temporary `Console.WriteLine(...);
  Console.Out.Flush();` at the point you care about, restart and rebuild, and
  reproduce. Remove the temporary logging before
  finishing — don't leave diagnostic `Console.WriteLine`s in committed code.
- **A circuit that connects then immediately disconnects** (`Error:
  Connection disconnected with error 'Server returned an error on close:
  Connection closed with an error.'` right after "WebSocket connected") is a
  server-side exception during that render, but it does **not** always show
  up in the normal `ILogger`/`CircuitHost` log output — don't trust "nothing
  in the log" as proof nothing broke. Reproduce the clean baseline in a
  separate sibling worktree or otherwise compare without discarding the user's
  working-tree changes. Use a **fresh browser tab** so a stale circuit and old
  diagnostics cannot contaminate the comparison.
- One concrete known cause worth checking first if you hit this: **a persisted
  prerender state (`PersistentComponentState`, `[PersistentState]`) that
  exceeds the app's 128 KB SignalR message limit**
  (`MaximumReceiveMessageSize` in `Javbuddy/Startup/ServiceRegistration.cs`;
  SignalR's own default is 32 KB) silently kills the circuit on reconnect with
  exactly this symptom. If a component persists a nontrivial list of EF
  entities, measure the actual size before assuming the logic is wrong. What
  counts is the encoded message, not the raw JSON: ~19 KB of JSON became
  ~34 KB. `MoviesPersistedStateTests.CircuitStartStateSize` computes the
  encoded size for the Movies page. A page of 60 full `Movie` rows is already
  ~45 KB of raw JSON, so persist a trimmed projection of the fields the page
  shows. Quick way to measure the raw JSON without a
  browser round trip: query the same rows with `sqlite3` or
  Python (see below) and `json.dumps(...)` them.

## 5. Test with real data, safely

To inspect a SQLite database, open it read-only. This is an ad-hoc diagnostic
query, not application data access; production code still uses EF Core:

```bash
sqlite3 -readonly Javbuddy/Javbuddy.db 'SELECT COUNT(*) FROM Movies'
```

Without the `sqlite3` CLI, use Python's built-in module with a `mode=ro` URI:

```bash
python3 -c "
import sqlite3
from pathlib import Path
db = (Path.cwd() / 'Javbuddy' / 'Javbuddy.db').resolve()
con = sqlite3.connect(f'file:{db.as_posix()}?mode=ro', uri=True)
print(con.execute('SELECT COUNT(*) FROM Movies').fetchone())
"
```

Run these from the repository root (for a throwaway database, use its path).
Read-only mode ensures an inspection cannot silently create or modify the
database. On PostgreSQL, use `psql`.

- `test-jav/`, where present, is a git-ignored local-library fixture (a handful of
  movie folders with posters/nfo/video files) for running the app by hand; it
  isn't in a fresh clone or worktree.
- **An `appsettings.Development.json` (or saved connection settings in the dev
  database) may point qBittorrent/javinizer-go/Jellyfin at real live services,
  not sandboxes.** Read-only calls (scan, list,
  status/config endpoints) are safe. javinizer-go's `Organize` step *writes
  files* to whatever its `allowed_directories` are configured to, which may be
  the user's real media library and download staging — **not** related to
  `test-jav`. Don't run a real Organize, don't add a real
  torrent grab, and don't run any other write/mutating call against a real
  external service without asking the user first — treat it like any other
  destructive-action judgment call.
- When a scenario needs scratch `Movie`/`Actor`/`TorrentDownload` rows, use the
  `seed-dev-db` skill and EF Core rather than raw SQL. Tag rows identifiably
  (for example, a distinctive `Notes` value) and remove them through the same
  disposable EF Core tool when finished.
- If you enable something in Settings (e.g. the r18.dev metadata source) or
  toggle a checkbox purely to test a flow, put it back to how it was before
  you finish, the same way you'd restore any other environment you borrowed.

## Checklist for a "did this actually fix it" pass

1. Stop any running instance → rebuild → confirm build is clean.
2. Start the app, confirm it's actually serving (`curl`, not just the task
   notification).
3. Drive the real feature through the browser — click through it the way a
   user would, not just load the page.
4. Read console messages and (if relevant) the server log for anything
   unexpected, applying the buffering caveat above.
5. If something's wrong and you're not sure it's your change, compare against
   the previous commit from a separate worktree and a fresh tab before theorizing.
6. Clean up: stopped dev server, deleted temp folders, closed tabs, and (on a
   database you borrowed) scratch rows and settings toggles.
7. Re-run the tests related to the change (`dotnet test
   Javbuddy.Tests/Javbuddy.Tests.csproj --filter "FullyQualifiedName~<Class>"`)
   and `dotnet format Javbuddy.slnx --verify-no-changes --include <changed files>`
   — a live-verified fix should still pass the deterministic checks too.
