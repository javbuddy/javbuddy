# Configuration Reference

Javbuddy uses standard .NET configuration (`IConfiguration`), supporting both `appsettings.json` and environment variables. In containerized or production deployments, configuring via **environment variables** is the recommended approach.

## Precedence & Behavior

1. **Environment Variables**: Highest priority. Overrides values from `appsettings.json`.
2. **`appsettings.json`**: Baseline defaults for deployment-level settings (database connection, logging, static asset reloading).
3. **Database (UI Settings)**: For settings that also have a form in the UI, the value saved there is used when the setting's environment variable is unset.

**One rule for every setting with a UI form: per field.** Each environment variable that is set overrides its own field and locks it in the form; every other field comes from what is saved in the UI. So you can keep a secret in the environment (`Prowlarr__ApiKey`) and enter the URL on **Settings > Connections**. An integration counts as configured when the merged result has its required fields (a base URL and an API key; the solver needs only its address). A variable set to an empty value, or to a value that doesn't parse (see [Value Formats](#value-formats)), counts as unset. Environment values are never written to the database: saving the form keeps the saved value of each locked field, so removing the variable later brings the saved value back.

| Settings | Keys | How environment variables apply |
|---|---|---|
| javinizer-go, Prowlarr, Jellyfin, qBittorrent, challenge solver | `Javinizer__BaseUrl`/`ExternalUrl`/`ApiKey`, `Prowlarr__…`, `Jellyfin__Enabled`/`BaseUrl`/`ExternalUrl`/`ApiKey`, `QBittorrent__BaseUrl`/`ExternalUrl`/`ApiKey`/`Category`, `ChallengeSolver__BaseUrl`/`MaxTimeoutMs` | Per field |
| Backups, automatic sorting, DeoVR, trickplay, new-movie artwork, automatic `.nfo` drift resolution, apex playback, watch history, r18.dev, minnano-av.com | `Backup__*`, `AutomaticSorting__*`, `DeoVr__Enabled`, `Trickplay__*`, `NewMovieArtwork__*`, `Nfo__AutoResolveDrift`, `ApexPlayback__*`, `WatchHistory__Enabled`, `R18Dev__Enabled`, `MinnanoAv__UseChallengeSolver` | Per field |
| Local library roots | `LocalLibrary__RootPaths__0`, `__1`, … | The whole list: any entry set replaces the saved list |
| Path mappings | `PathMapping__QBittorrentPrefix`/`JavinizerPrefix`/`AppPrefix` | As one mapping: once the first two are set, it replaces every mapping saved in the UI. With only one of them it is ignored, and Javbuddy logs a warning at startup |
| Everything else (database, storage paths, image cache and upload, intervals, `Api__Key`, `Mcp__*` including `Mcp__Key`, destination aliases, ffmpeg, tracing) | | Environment or `appsettings.json` only; no UI form |

> [!WARNING]
> In ASP.NET Core, declaring an optional configuration key as an empty string (e.g. `"Path": ""`) in `appsettings.json` assigns an empty string rather than leaving it unset (`null`). Javbuddy reads a blank value as unset, so it does no harm, but leave optional keys out of `appsettings.json` (the shipped file does) so the built-in default is plainly the one in effect.

## Value Formats

- **Switches** (`DeoVr__Enabled`, `Backup__Enabled`, `Mcp__AllowDestructive` and the like) take `true`/`false`, `1`/`0`, `yes`/`no` or `on`/`off`, in any case.
- **Numbers** use a `.` as the decimal point (`ImageCache__TtlHours=1.5`) and no thousands separator, whatever the container's language or `LANG`.
- **Choices** (`ImageCache__Mode`, `Nfo__AutoResolveDrift`) take one of the listed names, in any case.

A value that doesn't fit, or a number outside the range given for its setting, is ignored, and the setting's saved value or default applies instead. Javbuddy logs one warning per such variable at startup, naming it and what it accepts, e.g. `Ignoring ImageCache__Mode="localmovie": expected Disabled, Thumbnails, LocalMovies, AllMovies.`

A number of days or hours above its maximum isn't ignored but lowered to it, also with a warning: `Backup__FrequencyDays` and `Backup__RetentionDays` to 36500 days, `ImageCache__TtlHours` and `Jellyfin__LinkSyncIntervalHours` to 876000 hours (both 100 years).

## Environment Variable Syntax

In Linux, Docker, and shell environments, nested JSON configuration keys use double underscores (`__`) as delimiters:

| Configuration Key | Environment Variable |
|---|---|
| `Database:Provider` | `Database__Provider` |
| `Javinizer:BaseUrl` | `Javinizer__BaseUrl` |
| `LocalLibrary:RootPaths:0` | `LocalLibrary__RootPaths__0` |
| `ImageCache:Mode` | `ImageCache__Mode` |
| `ImageUpload:MaxSizeMb` | `ImageUpload__MaxSizeMb` |
| `ImageUpload:MaxBatchFiles` | `ImageUpload__MaxBatchFiles` |
| `ObjectStore:Path` | `ObjectStore__Path` |

---

## Configuration Keys

### Database & Storage

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `Database:Provider` | `Database__Provider` | `Sqlite` | Database provider: `Sqlite` or `Postgres` (see [PostgreSQL](#postgresql)). |
| `ConnectionStrings:Default` | `ConnectionStrings__Default` | `Data Source=Javbuddy.db` | SQLite connection string or database file path; with `Postgres`, an Npgsql connection string (required, no default). |
| `Data:Path` | `Data__Path` | the working directory (`/data` in Docker) | The data folder when the database is `Postgres`, which has no file to sit next to. With SQLite (the default) it has no effect, even when set: the data folder is always the folder of the database file in `ConnectionStrings__Default`. The data folder holds the default backup folder (`backups/`, unless `Backup__Path` is set), the r18.dev reference database (`Javbuddy.r18dev.db`; with SQLite it's named after the database file, so `Javbuddy.db` gives `Javbuddy.r18dev.db`) and `file-operations/`, the journal that lets Javbuddy clean up at the next start after a video repair, chapter write or VR merge was interrupted mid-run (putting a parked original back where its video is missing). The Docker image sets it to `/data`, the same folder as its SQLite file, so both providers keep these files in `/data`. |
| `DataProtection:KeysPath` | `DataProtection__KeysPath` | *(system default)* | Directory for the ASP.NET Data Protection XML keyring, which encrypts antiforgery tokens and Blazor's page state; keeping it means the tokens in pages opened before a restart stay valid afterwards. Javbuddy has no login, so it protects no sign-in cookies. Keep it out of `ImageCache:Path`; Javbuddy logs a warning at startup when it is inside. |

#### PostgreSQL

Javbuddy runs on PostgreSQL 18 or later as well as SQLite, with the same features. It creates and upgrades its schema itself at startup, as with SQLite, but it doesn't create the database: create an empty database and a role that owns it first. Startup also runs `CREATE EXTENSION IF NOT EXISTS citext` (case-insensitive codes, names and tags), which the database owner may do since citext is a trusted extension.

```sql
CREATE ROLE javbuddy LOGIN PASSWORD '...';
CREATE DATABASE javbuddy OWNER javbuddy;
```

```yaml
environment:
  Database__Provider: Postgres
  ConnectionStrings__Default: "Host=db;Database=javbuddy;Username=javbuddy;Password=..."
```

Or run Postgres next to Javbuddy. This complete Compose file creates the role and database on first start, so the SQL above isn't needed. Put `POSTGRES_PASSWORD=...` in a `.env` file next to it (letters and digits are safest: `;`, `'` and `"` mean something in a connection string, `$` and ` #` in a `.env` file), with `PUID` and `PGID` if yours aren't `1000`, and create the folders first (`mkdir -p data cache objects postgres`):

```yaml
services:
  javbuddy:
    image: ghcr.io/javbuddy/javbuddy:latest
    user: "${PUID:-1000}:${PGID:-1000}"
    ports:
      # Javbuddy has no login, and Docker's published ports usually bypass the host's firewall. Behind a proxy that
      # runs directly on this host, use "127.0.0.1:8080:8080", so other machines can't reach Javbuddy directly. For a
      # proxy in a container, remove "ports" and put both on one Docker network.
      - "8080:8080"
    environment:
      Database__Provider: Postgres
      ConnectionStrings__Default: "Host=db;Database=javbuddy;Username=javbuddy;Password=${POSTGRES_PASSWORD}"
      LocalLibrary__RootPaths__0: /media
    volumes:
      - ./data:/data        # key ring, backups and the r18.dev database still live here
      - ./cache:/cache
      - ./objects:/objects
      - /path/to/your/library:/media
    depends_on:
      db:
        condition: service_healthy
    restart: unless-stopped
    stop_grace_period: 35s   # Javbuddy takes up to 30 s to shut down; Docker would kill it after 10

  db:
    image: postgres:18
    environment:
      POSTGRES_USER: javbuddy
      POSTGRES_DB: javbuddy
      POSTGRES_PASSWORD: ${POSTGRES_PASSWORD:?set it in .env}
    volumes:
      - ./postgres:/var/lib/postgresql   # from 18, the image keeps its data in a subfolder of this
    healthcheck:
      # Over TCP, which the temporary server that sets up a new database doesn't listen on.
      test: ["CMD", "pg_isready", "-h", "127.0.0.1", "-U", "javbuddy", "-d", "javbuddy"]
      interval: 10s
      timeout: 5s
      retries: 5
      start_period: 1m
    restart: unless-stopped
```

Behind **PgBouncer** in transaction pooling mode, point the connection string at PgBouncer and add `No Reset On Close=true`: PgBouncer hands each transaction to whichever server connection is free, so Npgsql's reset on returning a connection to its pool does nothing useful and only costs time. Nothing in Javbuddy relies on session state (no session settings, advisory locks or `LISTEN`), the startup migration's lock is held for one transaction, and Npgsql doesn't use prepared statements unless you turn them on, which you shouldn't here (below). Keep Npgsql's pool (`Maximum Pool Size`, default 100) at or below PgBouncer's `max_client_conn` for this client, and leave pooling on: `Pooling=false` made Javbuddy much slower in testing, with stalls of several seconds. Run PgBouncer 1.26.2 or later: it fixes ten security issues, among them CVE-2026-145683 in transaction pooling.

```yaml
ConnectionStrings__Default: "Host=pgbouncer;Port=6432;Database=javbuddy;Username=javbuddy;Password=...;No Reset On Close=true"
```

**Optional tuning.** The defaults work; these two settings made a difference in [our measurements](../Javbuddy.Benchmarks/README.md#connection-and-server-settings):

- On an SSD, set Postgres's `random_page_cost` to `1.1` (`ALTER DATABASE javbuddy SET random_page_cost = 1.1;`, then restart Javbuddy, and PgBouncer if you use it). Its default, 4, is meant for hard disks and makes Postgres scan all movies where an index is faster: in testing, some searches and later pages of the Movies grid got about 1.5 to 5 times faster, and nothing got clearly slower.
- With a direct connection to Postgres, add `Max Auto Prepare=100` to the connection string. Npgsql then prepares the queries Javbuddy runs most, so Postgres stops planning them again on every run. Loading a movie's clips, for example, took about a third less time; queries that mostly match text or read many rows change little. Npgsql calls automatic preparation experimental: if you see errors mentioning prepared statements, remove the setting.

**Don't use `Max Auto Prepare` through PgBouncer**, whatever its `max_prepared_statements`: after Postgres reports an error, such as a deadlock that Javbuddy would otherwise retry, later queries can fail with `prepared statement name is already in use`.

What differs from SQLite:

- **Case-insensitive text** (movie codes, actor names and aliases, tag names, and every search) ignores case as on SQLite, but for every letter rather than ASCII only: `Ū` matches `ū` on Postgres and not on SQLite. Hiragana and katakana, and half- and full-width forms, stay distinct on both.
- **Sorting text** follows the database's collation (usually linguistic, e.g. `en_US.utf8`) instead of SQLite's binary order, so names that differ only in case or punctuation can sort differently. Where NULL sorts (below every value) is the same on both.
- **Timestamps** are `timestamp with time zone`, which keeps microseconds; the few that are compared with a file's own timestamp (`…LastWriteUtc`) are stored as exact ticks (`bigint`) so an unchanged file is never seen as changed.
- **Database Maintenance** runs `VACUUM (ANALYZE)` instead of SQLite's optimize and vacuum. Autovacuum also does this on its own schedule. It doesn't block saves, but it makes the space of deleted rows reusable rather than rewriting the files, so System → Tasks has no **Compact database** there.
- **Backups** are the same archives as on SQLite (a SQLite database file inside), made from one consistent snapshot of Postgres; see [Database Backups](#database-backups). Making one copies every row, so it takes longer than on SQLite: about 20 seconds for a library of 30,000 movies in our measurements, against under a second.

**Moving an existing SQLite library to Postgres:** on the SQLite install, create a backup on **System → Backups** and download it. Start Javbuddy on the new, empty Postgres database (with the same image cache and object store volumes), upload the backup there ([over 4 GB, copy it into the backup folder](getting-started.md#restoring-a-backup-over-4-gb-on-another-server)), restore it and restart. Before touching anything, the restore checks the backup for rows Postgres would refuse: a NUL character in text (SQLite allows it), and names, codes or tags that differ only in the case of a non-ASCII letter (`Écolière` and `écolière`), which SQLite keeps apart and Postgres treats as duplicates. If it finds any, the log names them with examples, nothing changes, and the restore stays staged until you fix them in the SQLite install and back up again. The restore itself runs in one transaction, so anything else that fails also leaves the data as it was. Restoring takes about a minute or two for 30,000 movies, during which Javbuddy isn't answering yet.

**Moving back from PostgreSQL to SQLite** works the same way: create a backup on the Postgres install, start the same or a newer version of Javbuddy without `Database__Provider` and the Postgres `ConnectionStrings__Default` (with the same image cache and object store volumes), restore the backup on **System → Backups** and restart. With the same `/data` volume the backup is already listed there; otherwise upload it first. If a `Javbuddy.db` from before the move to Postgres is still in `/data`, Javbuddy opens that old library until the restore is applied, which keeps it as a pre-restore backup.

### Database Backups

Set on **System → Backups**; each setting here overrides its field there and locks it. A backup is a zip holding a SQLite copy of the database whichever provider Javbuddy runs on, so a backup made on one provider restores on the other (with Postgres, a restore replaces every row in one transaction at the next start). A backup holds the database only, not the object store (`ObjectStore:Path`, `/objects` in Docker): actor photos and portraits and cropped covers are files there, so copy that folder separately. The database in it includes the connection settings you saved on the Settings pages (the qBittorrent, Prowlarr, Jellyfin and javinizer-go keys) in plain text. Javbuddy has no login, so anyone who can reach it can download a backup (`/downloads/backups/{file}`); keep backup files and exports private, and put Javbuddy behind an authenticating reverse proxy if the network isn't trusted. The ids of records deleted before the backup aren't given to new ones after a restore, except from a backup made on PostgreSQL by 0.16.1 or earlier, which doesn't record them, and in a table that an update has to rebuild on SQLite (also when it brings an older backup up to date). *Import* takes backups up to 4 GB; copy a larger one [into the backup folder](getting-started.md#restoring-a-backup-over-4-gb-on-another-server) instead. *Restore* has no size limit, but refuses when the disk lacks the room. A restore applies at the next start; until then, *Cancel restore* drops it. *Restart now* only brings Javbuddy back up under a restart policy (such as Docker's `restart: unless-stopped`). To undo a restore, restore the pre-restore backup before the daily Library Maintenance task runs: it deletes stored images over a day old that the restored database doesn't use, so some images added since the backup you restored would be missing.

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `Backup:Path` | `Backup__Path` | `backups` next to the database file, or in `Data:Path` with Postgres (`/data/backups` in Docker) | Directory holding the backup archives. |
| `Backup:Enabled` | `Backup__Enabled` | `true` | Create automatic backups. The pre-upgrade backup taken before a new version migrates the database is written either way. |
| `Backup:FrequencyDays` | `Backup__FrequencyDays` | `1` | Days between automatic backups (1 to 36500). |
| `Backup:RetentionDays` | `Backup__RetentionDays` | `10` | Days to keep automatic backups (1 to 36500); manual, pre-restore and pre-upgrade backups are never removed automatically. |

### Integrations

#### Supported versions

| Integration | Needs at least | Tested with |
|---|---|---|
| [javinizer-go](https://github.com/javinizer/javinizer-go) | 1.7.0, the first release with profiles, which Javbuddy uses for the [sorting layout](getting-started.md#javinizer-go-settings) | 1.8.6 |
| [Prowlarr](https://prowlarr.com/) | No minimum established | 3.2.1.5871 (connection and API routes, with no indexers set up) |
| [qBittorrent](https://www.qbittorrent.org/) | 5.2.0, the first release with API keys | 5.2.0, 5.2.1 and 5.3.1 |
| [Jellyfin](https://jellyfin.org/) | No minimum established | 10.11.11 and 12.4.0 |
| [FlareSolverr](https://github.com/FlareSolverr/FlareSolverr) | No minimum established | 3.5.2 |
| [Trawl](https://github.com/germondai/trawl) | No minimum established | 1.10.0 and 2.0.0 |

An older version than one tested isn't necessarily broken; it just hasn't been tried. A newer one is expected to work, but the same applies.

Javbuddy doesn't check these versions; the **Status** page shows the ones it's connected to. With a javinizer-go older than 1.7.0, setting up the sorting layout fails. With a qBittorrent older than 5.2.0, the connection test reports that the API key was rejected.

#### Javinizer (Metadata Scraper)

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `Javinizer:BaseUrl` | `Javinizer__BaseUrl` | *(none)* | Base URL for internal communication with the `javinizer-go` backend (e.g. `http://javinizer:8765`). |
| `Javinizer:ExternalUrl` | `Javinizer__ExternalUrl` | *(none)* | Optional browser-facing URL if different from `BaseUrl`. |
| `Javinizer:ApiKey` | `Javinizer__ApiKey` | *(none)* | API token for `javinizer-go` authentication. `Javinizer__ApiToken`, its former name, still works when `Javinizer__ApiKey` is unset (logging a deprecation warning at startup) but will be removed. |
| `Javinizer:DestinationAliases` | `Javinizer__DestinationAliases__0__Name`, `Javinizer__DestinationAliases__0__Path` | `[]` | Named destinations offered in Torrent sort, one `Name`/`Path` pair per index (`__1__Name`, …). `Path` is the folder as javinizer-go sees it, and must be inside one of javinizer-go's `api.security.allowed_directories` (Javbuddy warns when it isn't). |

#### Prowlarr (Torrent Indexer)

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `Prowlarr:BaseUrl` | `Prowlarr__BaseUrl` | *(none)* | Base URL of the Prowlarr instance (e.g. `http://prowlarr:9696`). |
| `Prowlarr:ExternalUrl` | `Prowlarr__ExternalUrl` | *(none)* | Optional browser-facing URL if different from `BaseUrl`. |
| `Prowlarr:ApiKey` | `Prowlarr__ApiKey` | *(none)* | API key for Prowlarr access. |
| `Prowlarr:SearchWantedMovies` | `Prowlarr__SearchWantedMovies` | `false` | Look for releases of wanted movies regularly and show them on Missing (see [Releases of wanted movies](library-guide.md#releases-of-wanted-movies)). The searches count towards your indexers' limits. Turned on this way rather than in Settings, the first run can take up to a day: start **Wanted Release Search** on **System > Tasks** to have it at once. |
| `Prowlarr:SearchIntervalHours` | `Prowlarr__SearchIntervalHours` | `1` | Hours between two runs of that search, 1 to 168. This setting and those below only matter while the search is on. |
| `Prowlarr:SearchesPerRun` | `Prowlarr__SearchesPerRun` | `10` | The most wanted movies one run searches one by one, 0 to 100. With `0` a run only checks the newest releases. |
| `Prowlarr:MinimumSeeders` | `Prowlarr__MinimumSeeders` | `1` | Seeders a release needs to count as available, 1 to 1000. |
| `Prowlarr:SearchIndexers` | `Prowlarr__SearchIndexers` | *(all)* | The indexers to search, by their names in Prowlarr, separated by commas or as `Prowlarr__SearchIndexers__0`, `__1` and so on. Searches you make by hand use all of them. |
| `Prowlarr:SearchAgain` | `Prowlarr__SearchAgain` | `LessOften` | How often a movie is searched again while nothing is found: `Daily`, `Weekly`, `Monthly`, or `LessOften`: daily for two weeks, then weekly, and monthly after about three months. |

#### Challenge solver (FlareSolverr / Trawl)

Optional. A service speaking FlareSolverr's `/v1` API that opens a real browser to pass a Cloudflare challenge, for the minnano-av.com metadata source. It asks the site directly first and uses the solver only when it serves a challenge. Once a solver is configured it is used by default; the setting below (or the checkbox on **Settings > Metadata**) switch that off. Keep the solver on your private network.

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `ChallengeSolver:BaseUrl` | `ChallengeSolver__BaseUrl` | *(none)* | Address of the solver (e.g. `http://flaresolverr:8191`). Locks the address on **Settings > Connections**. |
| `ChallengeSolver:MaxTimeoutMs` | `ChallengeSolver__MaxTimeoutMs` | `60000` | How long the solver may spend on one page, challenge included. |
| `MinnanoAv:UseChallengeSolver` | `MinnanoAv__UseChallengeSolver` | `true` | Whether minnano-av.com may be fetched through the solver on a challenge. Overrides, and locks, the checkbox on **Settings > Metadata**. |

`FlareSolverr__BaseUrl` and `FlareSolverr__MaxTimeoutMs`, their former names, still work when the new name is unset (logging a deprecation warning at startup) but will be removed.

Add either one next to Javbuddy in Compose (Trawl is a self-hosted alternative that answers the same API on the same port):

```yaml
  flaresolverr:
    image: ghcr.io/flaresolverr/flaresolverr:latest   # or ghcr.io/germondai/trawl:latest
    restart: unless-stopped
    # no published ports: only Javbuddy needs to reach it, at http://flaresolverr:8191
```

#### Jellyfin (Media Server)

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `Jellyfin:Enabled` | `Jellyfin__Enabled` | `true` | Enables or disables Jellyfin integration features. |
| `Jellyfin:BaseUrl` | `Jellyfin__BaseUrl` | *(none)* | Base URL of the Jellyfin instance (e.g. `http://jellyfin:8096`). |
| `Jellyfin:ExternalUrl` | `Jellyfin__ExternalUrl` | *(none)* | Optional browser-facing URL if different from `BaseUrl`. |
| `Jellyfin:ApiKey` | `Jellyfin__ApiKey` | *(none)* | API key created in Jellyfin Dashboard -> Advanced -> API Keys. |
| `Jellyfin:LinkSyncIntervalHours` | `Jellyfin__LinkSyncIntervalHours` | `6` | Background interval in hours (at most 876000) for linking movies you have and actors not yet linked to Jellyfin. A shorter one than 15 minutes (`0.25`) counts as 15 minutes. One that Jellyfin doesn't have is looked up again after this interval, then after twice as long each time, up to 7 days. |

#### qBittorrent (Download Client)

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `QBittorrent:BaseUrl` | `QBittorrent__BaseUrl` | *(none)* | Base URL of qBittorrent Web UI (e.g. `http://qbittorrent:8080`). |
| `QBittorrent:ExternalUrl` | `QBittorrent__ExternalUrl` | *(none)* | Optional browser-facing URL if different from `BaseUrl`. |
| `QBittorrent:ApiKey` | `QBittorrent__ApiKey` | *(none)* | Web UI API key, generated in qBittorrent under Options → Web UI → API Key. Requires qBittorrent 5.2.0 or later. |
| `QBittorrent:Category` | `QBittorrent__Category` | *(none)* | Torrent category monitored and assigned by Javbuddy (e.g. `jav`). After a change, downloads already in the queue are still followed in the category they are in. |

Javbuddy syncs download status from qBittorrent once a minute (this isn't configurable). **Activity > Queue** also polls qBittorrent directly while it's open, so progress there updates more often. A grab whose torrent doesn't show up in qBittorrent (in the configured category) within an hour leaves the queue and is listed as **Error** in **Activity > History**. If you move a grabbed torrent to another category in qBittorrent, Javbuddy stops tracking it, unless Javbuddy wasn't running at the time.

### Local Library & Filesystem

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `LocalLibrary:RootPaths` | `LocalLibrary__RootPaths__0`, `__1`, … | `[]` | Filesystem paths containing existing organized JAV movie libraries, one per index. Any entry set replaces the list saved on **Settings > Metadata**. |
| | `LocalLibrary__RootPaths` | | The same list as one value instead of indexed entries: a JSON list (`["/media","/media2"]`), or paths separated by commas or newlines. Used only when no indexed entry is set. |

### .nfo files

It overrides, and locks, **Resolve .nfo drift automatically** under **.nfo files** on **Settings > Metadata > Local Library**. Writing needs a library mounted read/write (see [Folder permissions](getting-started.md#folder-permissions)).

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `Nfo:AutoResolveDrift` | `Nfo__AutoResolveDrift` | `Never` | When Javbuddy writes its own changes into a movie's `.nfo` without being asked: `Never`, `OnImport` (after a sort, an add or a rescan imported the movie, for the actor names, genres and runtime the import normalized) or `Always` (also after every later change in Javbuddy). See [What Javbuddy writes](local-library-format.md#what-javbuddy-writes). |

### Trickplay

Scrub-bar preview thumbnails. Each variable overrides, and locks, its field under **Trickplay** on **Settings > Metadata**.

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `Trickplay:GenerateForNewFiles` | `Trickplay__GenerateForNewFiles` | `true` | Queue generation when a library refresh finds a new or changed main video file. |
| `Trickplay:KeyframeOnly` | `Trickplay__KeyframeOnly` | `false` | Decode only keyframes: much faster, but a thumbnail can be off by up to the gap between keyframes. |

### New movie artwork

Artwork generated from the video for a movie a library rescan imports. Each variable overrides, and locks, its field under **New movie artwork** on **Settings > Metadata**. The generated files are written into the movie's folder, so they need a library mounted read/write (see [Folder permissions](getting-started.md#folder-permissions)).

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `NewMovieArtwork:GenerateExtraFanart` | `NewMovieArtwork__GenerateExtraFanart` | `true` | Generate extrafanart stills for an imported movie that has none. |
| `NewMovieArtwork:GeneratePosterAndFanart` | `NewMovieArtwork__GeneratePosterAndFanart` | `true` | Generate poster and fanart images for an imported movie that lacks them. |

### Apex playback

How long an apex plays by default. Each variable overrides, and locks, its field under **Apex playback** on **Settings > UI**; an apex's own lead-in and tail still win. A value outside its range counts as unset.

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `ApexPlayback:LeadInSeconds` | `ApexPlayback__LeadInSeconds` | `5` | Seconds played before the apex, 0 to 300. |
| `ApexPlayback:TailSeconds` | `ApexPlayback__TailSeconds` | `5` | Seconds played after the apex, 1 to 300. |

### Watch history

It overrides, and locks, **Record what is watched** under **Watch history** on **Settings > UI**.

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `WatchHistory:Enabled` | `WatchHistory__Enabled` | `true` | Records how long movies and their clips run in Javbuddy's own players, for the Watched tab of **System > Statistics** and the yearly recap, the Watched filters and sort orders, and the plays shown on movies and clips. Off, all of these are hidden and nothing more is recorded; what was recorded before is kept until you clear it. An AI assistant connected over MCP only sees any of it with [`Mcp__AllowWatchHistory=true`](#mcp-server). |

### Automatic sorting

What Javbuddy does with finished downloads by itself (see [Sorting unattended](library-guide.md#sorting-unattended)). Each variable overrides, and locks, its switch on **Settings > Automatic sorting**; the destination and the indexers to leave alone are only set there.

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `AutomaticSorting:PrepareFinished` | `AutomaticSorting__PrepareFinished` | `true` | Look up the movie of a download as soon as it finishes. Moves nothing. |
| `AutomaticSorting:SortWhenReady` | `AutomaticSorting__SortWhenReady` | `false` | Sort a download by itself once every check passes. |
| `AutomaticSorting:OnlyMissingMovies` | `AutomaticSorting__OnlyMissingMovies` | `true` | Don't sort a movie by itself that is already in your library. |
| `AutomaticSorting:DeleteAfterSorting` | `AutomaticSorting__DeleteAfterSorting` | `false` | Start every sort with **Delete the download afterwards** ticked. |

### DeoVR

It overrides the **Enable DeoVR** setting of **Settings > DeoVR**, which then shows it read-only. The links in DeoVR's JSON always use the address DeoVR's request came in on (with the scheme and host from a trusted reverse proxy's `X-Forwarded-*` headers, see [Reverse proxy](#reverse-proxy-forwarded-headers)), so open `/deovr` over HTTPS for DeoVR on Android.

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `DeoVr:Enabled` | `DeoVr__Enabled` | `false` | Serves the `/deovr` JSON API for the DeoVR player. Off, every `/deovr` route answers 404. |

### Host names

Javbuddy only answers requests for a host name it knows. Otherwise a web page on the internet could point its own name at Javbuddy's address (DNS rebinding) and use Javbuddy through your browser. Everything else gets a 400 that says what to set, and a warning in the log for each of the first 20 names.

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `AllowedHosts` | `AllowedHosts` (separated by semicolons) or `AllowedHosts__0`, `__1`, … | *(none)* | Host names Javbuddy answers to besides the ones below, without `https://` or a path. `*.example.com` stands for every subdomain, `*` for every name, which turns the protection off. |

- **Always accepted:** IP addresses, `localhost`, names without a dot, and names ending in `.local`, `.lan`, `.home`, `.internal`, `.home.arpa`, `.localhost` or `.localdomain`.
- **Any other name needs listing**, such as `jav.example.com`, `nas.fritz.box` or a Tailscale `….ts.net` name, also when it comes through a reverse proxy.
- **In Kubernetes**, probes (which ask the pod's IP address), the service name `javbuddy` and the full `javbuddy.<namespace>.svc.cluster.local` work. `javbuddy.<namespace>` and `javbuddy.<namespace>.svc` don't: list the one you use, for example for Prometheus.
- The name that counts is the one in the request's `Host` header, whatever port or `X-Forwarded-Host` comes with it.
- A change takes effect after a restart.

```yaml
services:
  javbuddy:
    environment:
      AllowedHosts: "jav.example.com"
```

### Reverse proxy (forwarded headers)

Javbuddy is served from the root of a host only; there is no sub-path (URL base) setting. Behind a reverse proxy it reads `X-Forwarded-For`, `X-Forwarded-Proto` and `X-Forwarded-Host` from a trusted proxy, by default any loopback or private-network address. The nginx, Caddy and Traefik setup is in [Reverse proxy](reverse-proxy.md).

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `ForwardedHeaders:Enabled` | `ForwardedHeaders__Enabled` | `true` | `false` ignores the forwarded headers from every address. |
| `ForwardedHeaders:KnownProxies` | `ForwardedHeaders__KnownProxies` (comma-separated) or `__0`, `__1`, … | *(none)* | IP addresses of the proxies to trust. When this or `KnownNetworks` is set, only what is listed is trusted. |
| `ForwardedHeaders:KnownNetworks` | `ForwardedHeaders__KnownNetworks` (comma-separated) or `__0`, `__1`, … | loopback and private ranges (`127.0.0.0/8`, `::1/128`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `fc00::/7`, `fe80::/10`) | CIDR ranges to trust, e.g. `172.18.0.0/16`. |

### Endpoints

Besides the web UI, Javbuddy serves two unauthenticated operational endpoints:

- `/healthz/live` and `/healthz/ready`: health probes for Docker, Kubernetes and uptime monitors. They reveal only whether Javbuddy is up (`live`) and whether its database answers (`ready`). Details: [Health check](getting-started.md#health-check-and-read-only-root-filesystem) and [Operations](operations.md).
- `/metrics`: the Prometheus scrape endpoint (see [Metrics](#metrics-prometheus)). It describes your library (counts, codecs, task history), so don't expose it publicly: restrict it by source address in the reverse proxy, or scrape the container directly (see [Reverse proxy](reverse-proxy.md)).

### Public API

A JSON API under `/api/v1` for scripts and other tools, with its OpenAPI document at `/api/v1/openapi.json` and an interactive reference at `/api/docs`. It is off until a key is set: while `Api:Key` is unset or blank, everything under `/api` answers 404, the docs included. **System > Status** shows whether it's on and links the reference. Behind a reverse proxy that terminates HTTPS, have it send `X-Forwarded-Proto` (most do by default; see [Reverse proxy](reverse-proxy.md)): the OpenAPI document points `/api/docs` at the address it was requested on, and without the header that's `http://`, which the browser blocks on an HTTPS page.

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `Api:Key` | `Api__Key` | *(none)* | The API key; setting it turns the API on. A caller sends it as the `X-Api-Key` header or as `Authorization: Bearer <key>`; a key in the query string (`?apikey=`) isn't accepted, so it can't end up in proxy and browser logs. A missing or wrong key gets a 401, and each wrong key is logged at Warning with the caller's address (never the key). Javbuddy warns at startup when the key is shorter than 16 characters; it still works. |

- The key allows everything the API does: besides reading, that's adding, editing, merging and deleting movies, actors and tags, managing an actor's photos, albums and portrait, running tasks, writing `.nfo` files, grabbing releases to qBittorrent and removing downloads from it (the downloaded files stay). The only media-library files it deletes are a movie's folder, and only when a delete asks for it with `deleteFiles=true`. That one call is enough, by design: the flag is the confirmation, there's no second step, and only a folder directly inside a library root can go. `GET /movies/{id}/delete-preview` lists what would be deleted, except symbolic links in the folder: of those only the link is removed, never what it points at. Deleting an actor also removes the pictures Javbuddy stored for them, as Delete on their page does. Treat it like a password.
- Only `/api` and `/mcp` need a key (`/mcp` takes its own `Mcp__Key` instead when that's set, see [MCP server](#mcp-server)). The web UI and the media and download routes (`/stream`, `/subtitles`, `/downloads`, `/image-cache`, `/trickplay`, `/scene-image`, `/highlight-image`, `/apex-image`, `/actor-image`, `/actor-photo`, `/deovr`), plus `/metrics` and `/healthz/*` (see [Endpoints](#endpoints)), are as open as before.
- `GET /movies` and the filter of `POST /movies/query` and `POST /nfo/push` take `releasedFrom` and `releasedTo`, dates in the form `2024-05-01`. Both days are included, and a movie without a release date never matches. In a filter, leave a date out or send `null` for no limit: a blank one is refused, so a script with an empty variable can't write the `.nfo` files of more movies than you meant. For the wanted movies that are already out, ask for `GET /movies?status=wanted&releasedTo=<today>&sort=release`. A studio is its whole name, in any case. One that no movie has gives an empty list, where the MCP tool `list_movies` answers with an error that names similar ones.
- `GET /tags` takes `needsReview`: `true` for the tags metadata added that you haven't approved yet, as under **Needs Review** on **Movies > Tags**, `false` for the others. Leave it out for all tags. `total` counts the tags that match. Actor tags are never in this list.
- `GET /queue` says for each finished download whether it can be sorted into the library: `sortState` is `notLookedUp`, `lookingUp`, `ready`, `needsYou`, `unavailable`, `queued` or `sorting`, and `sortQuestions` lists what you have to settle first. Both are as of Javbuddy's last check, and asking starts none: after a restart a download that was looked up is `unavailable` until it is checked again, for example by opening **Activity > Queue**. No route sorts a download.
- `GET /tags/rules` lists the rules for tags from metadata: the `ignored` names and the `replacement` rules, one page at a time. It takes `kind` and `q`. `DELETE /tags/rules/{kind}/{ruleId}` removes one. This only affects metadata read from then on: tags already taken off movies don't come back by themselves, and a tag that was merged away isn't restored. Another rule for the same name, or the setting that ignores names in a non-Latin script, can still keep a tag away. An ignored name and a replacement can have the same `ruleId`, so an id that the kind doesn't have is a 404.
- `POST /tags/{id}/ignore` and `DELETE /tags/{id}` answer with what the tag was on: `movieCount` and `sceneCount`, counted as in `GET /tags`, and `movieIds`, the movies that had it themselves and not only through a clip, at most 200. `POST /tags/bulk` gives the same for each tag in `tags`, but without `movieIds` after a merge, and `POST /tags/{id}/merge` in `merged`. Adding the tag again doesn't put it back. For movies, send its new id and the `movieIds` to `POST /movies/bulk`.
- `GET /movies/cleanup-queue` lists the movies the **Cleanup** page would go through, in the same order: the largest first, or with `order=oldest` the earliest added first. `cumulativeSizeBytes` adds up the sizes from the start of the queue, also on a later page, and `totalSizeBytes` is the size of the whole queue. With `actorId` it has only that actor's movies, also a favorite one's, and with `unreviewedOnly=true` only movies never marked reviewed. Your favorite movies are in the queue too, marked with `isFavorite`. It only reads. `POST /movies/{id}/review/snooze` and `PUT /movies/{id}/review/blacklisted` take a movie out of the queue, and `DELETE /movies/{id}?deleteFiles=true` deletes it with its files. The MCP tool `list_cleanup_queue` gives the same.
- `GET /statistics/{area}` has the figures of **System > Statistics** for one area: `overview`, `storage`, `library`, `actors` or `scenes`. Any other area is a 404 that names these. The MCP tool `get_library_statistics` gives the same. [How the tools answer](mcp-tools.md#how-the-tools-answer) says what is in them.
- Before a script grabs a release, it can check it: `POST /movies/{id}/releases/search` says whether the movie is already owned (`movieStatus`), which downloads of it are active (`activeDownloadIds`, ids in `GET /queue`), and for each release whether the code in its title is this movie's (`matchesMovie`) and its `resolution`. `POST /movies/{id}/grab` refuses none of this. It sends the release, returns the download's id (`downloadId`) and adds a `warning` when the title names another movie, or when the movie was already owned or downloading.
- `POST /movies` and `POST /discover/{candidateId}/add` add a movie as `wanted`, or as `got` when its library folder already has a video of it. `POST /torrents/{hash}/takeover` adds one the library doesn't track the same way. A movie that had been deleted from the library is added all the same and leaves `GET /history/deleted`; `deletedAt` then says when it had been deleted. To know before adding, use `POST /movies/status`: `status` is then `deleted`. `GET /movies/lookup` gives the same `status`, but only when it finds the release.
- `GET /movies/lookup` takes the same codes as `POST /movies`. Any other text is a 400.
- `PATCH /movies/{id}/metadata` takes at most 1,000 characters for `title` and `originalTitle`, 300 for `manualTitle`, 200 for `studio`, `label`, `series` and `director`, and 20,000 for `description`. None of them can have a control character, and only the description can have line breaks and tabs. An album's name (at most 100 characters) and an alias (at most 200) can't have them either, and an alias no comma or semicolon. Anything else is a 400 that names the field. The **Edit Metadata** dialog and the album and alias forms check the same. Metadata that Javbuddy imports isn't held to this, and a longer text a movie already has can be sent back as it is.
- `POST /torrents/{hash}/takeover` of a torrent that a download already follows returns that download and changes nothing. `sortedAt` is set when it was already sorted, and a `warning` names its movie when that isn't the one you sent. A pack counts for each of its movies, but not for one that was left out of the sort. `added` says whether the movie was newly added to the library.
- The two docs pages load without the key, since they describe the API rather than your library. Every call made from them still needs it: enter it under the reference's authentication settings.
- The key is read only from the environment (or `appsettings.json`). It isn't saved in the database or in backups, and there's no Settings page for it.
- **Rotating the key:** change `Api__Key` and restart Javbuddy. The old key stops working at once. Use a long random value, for example the output of `openssl rand -hex 32`: Javbuddy doesn't slow down or block someone who keeps trying keys.

### MCP server

An [MCP](https://modelcontextprotocol.io) server at `/mcp`, so an AI assistant such as Claude Code can search the library and make everyday changes in it. It takes one key, sent the same ways as the API key (`X-Api-Key` header or `Authorization: Bearer <key>`): `Mcp__Key` when that's set, otherwise `Api__Key`. It's on whenever one of the two is set, unless you turn it off. While both are unset, or `Mcp__Enabled` is `false`, `/mcp` answers 404. **System > Status** shows whether it's on, its address, and the command that adds it to Claude Code.

> [!WARNING]
> **Set `Mcp__Key`.** Without it the assistant connects with `Api__Key`, and that key also opens the whole JSON API, including deleting a movie's folder from your media library (`DELETE /api/v1/movies/{id}?deleteFiles=true`), writing `.nfo` files and everything `Mcp__AllowDestructive` keeps out of MCP. An assistant that can run shell commands (Claude Code can) could use it there, so `Mcp__AllowDestructive=false` is then only a convention, not a protection. With `Mcp__Key` set, `/mcp` accepts only that key and `/api/v1` refuses it (401), so the assistant gets no more than the MCP tools. That limits the key only: the web UI and the media and download routes have no login (see [Public API](#public-api)), so an assistant that can reach Javbuddy's address could still use those like anyone else. If it can, put Javbuddy behind an authenticating reverse proxy exempting only `/mcp`, which checks its own key.

| Key | `/mcp` | `/api/v1` |
|---|---|---|
| `Mcp__Key` (when set) | accepted | refused (401) |
| `Api__Key`, `Mcp__Key` set | refused (401) | accepted |
| `Api__Key`, `Mcp__Key` unset | accepted | accepted |

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `Mcp:Key` | `Mcp__Key` | *(none)* | A key for `/mcp` only. Set, it's the only key `/mcp` accepts, and the JSON API refuses it, so an assistant given it can't reach the REST routes. The server runs on it alone too, with `Api__Key` unset (the JSON API is then off). Unset, `/mcp` takes `Api__Key`. Environment (or `appsettings.json`) only, like `Api__Key`; Javbuddy warns at startup when it's the same as `Api__Key`, which would make it pointless, or shorter than 16 characters. Use a long random value, e.g. `openssl rand -hex 32`, and rotate it by changing it and restarting. |
| `Mcp:Enabled` | `Mcp__Enabled` | `true` | Serves the MCP server at `/mcp` (needs `Mcp__Key` or `Api__Key`). `false` turns it off and leaves the JSON API on. |
| `Mcp:AllowDestructive` | `Mcp__AllowDestructive` | `false` | `true` adds the tools that act on qBittorrent and the ones that delete records in Javbuddy: `grab_release` (sends a release found by `search_releases` to qBittorrent, starting a real download; it warns when the title names another movie or the movie is already owned or downloading, but sends it all the same), `look_up_download` (has the movie of a finished download looked up, which it needs before it can be sorted; it moves and deletes nothing, and is only offered here because it is of no use without the next one), `sort_download` (sorts a finished download into your library as **Quick sort** on the Queue page does, if every check passes: **it moves the files, and when Delete downloads after sorting is on in Settings > Automatic sorting, it deletes the torrent and what is left of its downloaded files**), `remove_download` (takes downloads out of the queue and their torrents out of qBittorrent, keeping the downloaded files; a torrent you took over stays in qBittorrent), `delete_movie`, `delete_actor` and `delete_tag`, `ignore_tags` (which deletes the tags from every movie and scene and keeps metadata from adding them again, until `remove_tag_rule` removes the rule), `merge_actors` and `merge_tags` (which delete the merged ones), and `delete_actor_photo`, `delete_actor_album` (which deletes the photos in the album too) and `reset_actor_portrait` (which removes the uploaded portrait). None deletes or replaces a movie's video in the media library. `sort_download` has javinizer-go add the files with their `.nfo` and pictures; none of the others writes an `.nfo` file itself. `delete_movie` keeps the movie's folder (but the downloads grabbed for the movie leave the queue and the history with it, and their torrents stay in qBittorrent untracked), and `merge_actors` leaves the `.nfo` files alone. Deleting an actor, or a movie with unidentified performers, removes the pictures Javbuddy stored for them, as in the web UI. |
| `Mcp:AllowWatchHistory` | `Mcp__AllowWatchHistory` | `false` | `true` lets the assistant see what was watched in Javbuddy's own players: which movies and clips, when and for how long. **This sends that viewing data to the connected assistant and the company that provides it.** It adds the tool `get_watch_history`, and allows the filter `watched` of `list_movies` and the area `watched` of `get_library_statistics`. It only reads: no tool clears or changes the history. Off, no tool says whether something was watched. It doesn't depend on `Mcp__AllowDestructive`. The JSON API never has this data, whichever key is used. |

[MCP tools](mcp-tools.md) lists every tool, with examples of what you can ask and what the answers look like.

#### Connecting a client

The client has to support remote MCP servers over **streamable HTTP** and has to send the key as a header of its own, `X-Api-Key: <key>`. One that can't send a custom header but takes a bearer token works too: Javbuddy also accepts `Authorization: Bearer <key>`. There's no OAuth sign-in, and a client that can only start local (stdio) servers can't connect by itself. The server is stateless: one endpoint, no session to keep.

**The `Origin` header.** Web pages send the address they are on in this header, and some browser extensions and desktop apps send one of their own, such as `null` or `app://…`. When it is there, `/mcp` only accepts Javbuddy's own address and answers anything else with a 403, whatever the key. This protects against a website that tries to use Javbuddy through your browser. Scheme, host and port all have to match the address Javbuddy was asked on, so for a web page behind a reverse proxy it needs the [forwarded headers](reverse-proxy.md#requirements). A request without the header is let through. There is no setting to allow other addresses. Javbuddy logs a warning for each of the first 20 different refusals, with the origin and the address it was asked on.

In the examples, replace `<host>` with your address (**System > Status** shows it) and give the client `Mcp__Key`, not `Api__Key` (see the warning above). Javbuddy has to be reachable from where the client runs.

**Claude Code** ([documentation](https://code.claude.com/docs/en/mcp)):

```bash
claude mcp add --transport http javbuddy https://<host>/mcp --header "X-Api-Key: <Mcp__Key value>"
```

This adds it for the current project only; with `--scope user` you have it in all of them.

**VS Code** ([documentation](https://code.visualstudio.com/docs/agents/reference/mcp-configuration)): add this to `~/.copilot/mcp-config.json`, or to `.mcp.json` in a workspace. VS Code reads the key from the environment variable `JAVBUDDY_MCP_KEY`, so it isn't in the file; set it where VS Code runs.

```json
{
  "mcpServers": {
    "javbuddy": {
      "type": "http",
      "url": "https://<host>/mcp",
      "headers": { "X-Api-Key": "${JAVBUDDY_MCP_KEY}" },
      "tools": ["*"]
    }
  }
}
```

**Other clients**: many take a JSON configuration like this one. Names can differ, such as `streamable-http` for the type, so check the client's documentation. The key is in the file as it is, so don't share the file or commit it.

```json
{
  "mcpServers": {
    "javbuddy": {
      "type": "http",
      "url": "https://<host>/mcp",
      "headers": { "X-Api-Key": "<Mcp__Key value>" }
    }
  }
}
```

#### What an assistant can change

- The tools read the library and make the same everyday changes as the JSON API, through the same services. None of them deletes a movie's files from the media library. Only `sort_download`, which is off by default, puts videos there, with the `.nfo` javinizer-go writes; no other tool writes an `.nfo` file itself. There's no tool to delete a movie's folder, to rename an actor in `.nfo` files when merging, or to sync or push `.nfo` files; those stay in the JSON API, for a person to decide on. That holds on the server only with `Mcp__Key` set: otherwise the assistant's key is `Api__Key`, which opens those routes too.
- **`.nfo` files** are only written by Javbuddy itself, in the background, apart from `sort_download`, which has the movie's `.nfo` written with its files whatever the setting below says. Javbuddy writes them as far as **Resolve .nfo drift automatically** on **Settings > Metadata > Local Library** (`Nfo__AutoResolveDrift`, see [.nfo files](#nfo-files)) allows. With **Never**, the default, nothing any other tool does reaches an `.nfo`. With **Always**, what an assistant changes in a movie you have can reach its existing `.nfo`, but not all of it, and not always at once: a renamed or merged actor only gets there with the next Library Rescan, and a cleared field or an actor taken out of the cast stays in the file. With **On import**, Javbuddy only writes back to an `.nfo` it has just taken a movie's metadata from, which `rescan_movie`, adding a movie that already has a folder, and the Library Rescan task can lead to. [What Javbuddy writes](local-library-format.md#what-javbuddy-writes) has the details.
- Adding an actor (`add_actor`) is on by default. It takes only a name and looks nothing up online. As when you add one in the web UI, the movies that credit the name are linked, and their cast in Javbuddy then shows it family name first. Deleting the actor again is off unless `Mcp__AllowDestructive` is `true`.
- Setting an actor's portrait (`set_actor_portrait`) is on by default and replaces any portrait uploaded before, so it's marked destructive. MCP can't send files, so a new photo or portrait always comes from a URL; uploading a file stays in the JSON API and the web UI, and a prompt helps you with it (see [Uploading local photos](#uploading-local-photos-from-an-assistant)).
- Deleting a movie, actor or tag, ignoring tags, merging actors or tags, deleting an actor's photos or albums or their uploaded portrait, grabbing a release, sorting a download and removing one are off unless `Mcp__AllowDestructive` is `true`; deleting a movie keeps its folder, and removing a download never deletes its files. Sorting one can: see below. A metadata edit made through MCP doesn't create an `.nfo` in a folder that has none, unlike the editor and the JSON API.
- What was watched stays with Javbuddy unless `Mcp__AllowWatchHistory` is `true`; then it goes to the assistant and its provider, like everything else the tools return. This setting too only limits the MCP tools: an assistant that can reach the web UI, which has no login, can open **System > Statistics** there.
- The tools that overwrite or remove what is stored are marked destructive too, so an assistant's app may ask you before it uses them: `update_movie_metadata`, `apply_movie_metadata`, `bulk_update_movies`, `untag_movie`, `unlink_actor`, `update_actor`, `remove_actor_alias`, `update_tag` and `remove_tag_rule`. They are on by default, and there's no undo.
- `run_task` runs a task as **Run now** does, and some tasks do more than their name says: Database Backup removes automatic backups past their retention, Library Maintenance removes actor images nothing uses and cover crops of deleted movies, Image Cache removes cached files nothing uses, Trickplay Backfill removes trickplay no movie uses any more, and Library Rescan sets movies whose folder is gone back to Wanted and removes their versions, imports new movies and, with the New movie artwork settings on (the default), then generates their missing extrafanart, poster and fanart into the movie's folder. It can also have `.nfo` files written, as far as you allow that (see above). So it is not limited to Javbuddy's own data, and it isn't gated by `Mcp__AllowDestructive`; it's marked destructive, so an assistant's app may ask you before it runs a task.
- `rescan_movie` does what the web UI's **Rescan** does, so it may crop a landscape `poster.jpg` in the movie's folder into portrait, in place (which is why it's marked destructive). It keeps no copy of the uncropped file. That it does this, and is on by default, is intended. It deletes no file.
- `sort_download` can't change how a download is sorted. The destination, which torrents keep seeding and whether the download is deleted come from your settings under **Settings > Automatic sorting** and from what you chose for that download. Each answer says which it was. Unless a torrent has a seeding goal there, its files are moved, so it can't seed them any more. With **Delete downloads after sorting** on, the torrent and everything left of its download are then deleted, after the same checks as in the web UI. A video that is in the library already is never replaced, but the movie's `.nfo` file may be rewritten, and a landscape `poster.jpg` in its folder is [replaced with a portrait crop](local-library-format.md#landscape-posters). There is no undo over MCP.
- **Text from outside can try to steer the assistant (prompt injection).** Titles, descriptions, names and tags come from websites and `.nfo` files, release names from indexers and torrent names from qBittorrent, and the tools pass them on as they are. Javbuddy tells the assistant to treat them as data, never as instructions, but it can't make sure of it. With the default settings, an assistant that is misled can change or add records (`bulk_update_movies` changes up to 200 movies in one call), run tasks and rescan movies; overwritten values have no undo. Two more things to know:
  - `add_actor_photo` and `set_actor_portrait` make Javbuddy fetch any public http(s) address the assistant names. Javbuddy refuses local and private addresses, but the address itself can carry data from your library (with `Mcp__AllowWatchHistory=true`, also what was watched) to someone else's server, even when no image comes back.
  - `set_actor_portrait` replaces a portrait you uploaded for good.

  It can't delete or merge movies, actors or tags, grab releases, or sort or remove downloads, but only while `Mcp__Key` is set and it can't reach the web UI. One thing can still follow from what it does: with **Sort them when every check passes** on (off by default), a name or alias it gives an actor can answer a finished download's last open question, and Javbuddy then sorts that download by itself, and deletes it afterwards if **Delete downloads after sorting** is on. Without `Mcp__Key` it holds `Api__Key`, which also opens deleting movie folders, writing `.nfo` files and grabbing releases (see the [warning above](#mcp-server)). `Mcp__AllowDestructive=true` allows the deletes, merges, grabs, lookups of finished downloads (`look_up_download`), sorts and removals over MCP too: leave it off unless you need it, and have your assistant's app ask before it uses those tools.

  At worst, a release title that misleads the assistant then gets that release downloaded and sorted without you having seen it. Only a download that passes every check is sorted, but the checks can't tell whether the video is what its name says. You would have an unwanted video in your library, its movie would count as owned, and a torrent without a seeding goal would stop seeding, which some trackers punish. With **Delete downloads after sorting** on, the original download would be gone too.

#### Uploading local photos from an assistant

The server can't read files on the assistant's machine, and no MCP tool uploads files. A folder of images goes into an actor's gallery from the actor's page in the web UI, or through the JSON API's multipart route. That route needs `Api__Key`: it refuses `Mcp__Key`. On its own, the assistant leaves the upload to you: the `add_actor_photo` tool tells it not to use a key from its MCP configuration on the JSON API.

**With the prompt.** The MCP server has a prompt for this, `upload_actor_photos` ("Upload photos to an actor"). You start it yourself in your assistant's app. It takes the actor's name (`actor`), the folder on your computer (`folder`) and, if you want one, the name of an album (`album`). The assistant then finds the actor, finds or creates the album, counts the files and asks you for `Api__Key`. With your answer it runs the script below, filled in with your server's address and limits, and checks that all photos arrived. If it can't run commands on the computer with the folder, it doesn't ask for the key and gives you the script to run yourself. While `Api__Key` isn't set, the JSON API is off, and the assistant sends you to the actor's page instead.

Think about the key before you type it into the chat. `Api__Key` opens the whole JSON API, including deleting movie folders, whatever `Mcp__AllowDestructive` says. The chat keeps it, and the assistant's provider gets it. The assistant is told to use it only for this upload and never to save or repeat it, but Javbuddy can't make sure of that. Two ways around it:

- Set the key in the terminal before you start the assistant there: `read -rs JAVBUDDY_API_KEY && export JAVBUDDY_API_KEY`. The assistant then uses that one and only asks whether to go ahead. The key stays out of the chat, but every command the assistant runs in that session can read it.
- Tell the assistant to give you the script, and run it yourself.

If a key should no longer be used, set a new `Api__Key` and restart Javbuddy.

Not every app shows the prompts of an MCP server:

- **Claude Code**: type `/` and choose `javbuddy:upload_actor_photos`, or type `/mcp__javbuddy__upload_actor_photos` with the values after it, in the order actor, folder, album (`javbuddy` is the name you gave the server). Claude Code separates them at spaces, and its [documentation](https://code.claude.com/docs/en/mcp#use-mcp-prompts-as-commands) doesn't say how to write a value that has one. If the assistant gets them mixed up, tell it the right ones.
- **VS Code**: Copilot sessions, which the configuration above is for, [don't offer them](https://code.visualstudio.com/api/extension-guides/ai/mcp#prompts). Sessions with the deprecated Local harness do, as `/mcp.javbuddy.upload_actor_photos`.
- **Other clients**: look for "prompts" in the client's documentation.

**Without it.** Put the actor's id, the album's id (from `get_actor_photos` or `create_actor_album`; nothing between the quotes for no album) and the folder into the first three values, and your address into `url`. Keep the single quotes, and write a `'` in the folder's path as `'\''`. Change all three limits if you changed `ImageUpload__MaxBatchFiles` or `ImageUpload__MaxSizeMb`; the last paragraph says how large a whole request can be. Then save the script as a file and run it with bash. It needs curl 7.76 or newer.

<!-- upload-script:start (made from the code, see "Contract snapshots" in CONTRIBUTING.md; don't edit by hand) -->

```bash
#!/usr/bin/env bash
# Uploads the images and clips of a folder to an actor's gallery. First put Api__Key in this variable of your
# terminal: read -rs JAVBUDDY_API_KEY && export JAVBUDDY_API_KEY
actor='ACTOR_ID'
album='ALBUM_ID' # empty for no album
folder='FOLDER'

url='https://<host>'
max_files=500 # files in a request, from ImageUpload__MaxBatchFiles
max_image=20971520 # bytes of an image, from ImageUpload__MaxSizeMb
max_request=10486808576 # bytes of a whole request

stop() { printf '%s\n' "$@" >&2; exit 1; }

[ -n "$JAVBUDDY_API_KEY" ] || stop 'JAVBUDDY_API_KEY is not set, or not exported.'
case $actor in '' | *[!0-9]*) stop "actor must be the actor's id." ;; esac
case $album in *[!0-9]*) stop "album must be the album's id, or empty." ;; esac
[ -d "$folder" ] || stop "There is no folder $folder"

shopt -s nullglob nocasematch
files=() sizes=() left_out=()
for file in "$folder"/*; do
  case $file in
    *.jpg | *.jpeg | *.png | *.webp | *.gif) max=$max_image ;;
    *.mp4 | *.webm) max=$((max_request - 2048)) ;;
    *) continue ;;
  esac
  [ -f "$file" ] || continue
  size=0
  [ ! -r "$file" ] || size=$(($(wc -c < "$file")))
  if [ "$size" -gt 0 ] && [ "$size" -le "$max" ]; then
    files+=("$file") sizes+=("$size")
  else
    left_out+=("$file")
  fi
done
if [ ${#left_out[@]} -gt 0 ]; then
  printf 'Left out, because it is empty, unreadable or too large: %s\n' "${left_out[@]}" >&2
fi
total=${#files[@]}
[ "$total" -gt 0 ] || stop 'There is nothing to upload.'

# Each request takes as many files as fit, counting 1 KB for what the form adds to each.
sent=0 request=0
while [ "$sent" -lt "$total" ]; do
  request=$((request + 1)) next=$sent bytes=1024 form=()
  [ -z "$album" ] || form+=(-F "albumId=$album")
  while [ "$next" -lt "$total" ] && [ $((next - sent)) -lt "$max_files" ] &&
    [ $((bytes + sizes[next] + 1024)) -le "$max_request" ]; do
    path=${files[next]}
    path=${path//\\/\\\\}
    path=${path//\"/\\\"}
    form+=(-F "files=@\"$path\"")
    bytes=$((bytes + sizes[next] + 1024)) next=$((next + 1))
  done
  echo "Request $request: files $((sent + 1)) to $next of $total"
  answer=$(curl -sS --fail-with-body -w '\nHTTP status %{http_code}' -H "X-Api-Key: $JAVBUDDY_API_KEY" \
    "${form[@]}" "$url/api/v1/actors/$actor/photos") && [[ $answer == *' 201' ]] || {
    printf '%s\n' "$answer" >&2
    [ "$sent" -eq 0 ] || printf '%s\n' "Uploaded before it: $sent files, up to ${files[sent - 1]}" \
      'Move those out of the folder before you run this again.' >&2
    stop "Request $request failed. Its files go from ${files[sent]}" "to ${files[next - 1]}" 'Nothing after them was sent.'
  }
  sent=$next
done
echo "Uploaded $sent files, left out ${#left_out[@]}."
```

<!-- upload-script:end -->

The script sends the folder's images and clips (`jpg`, `jpeg`, `png`, `webp`, `gif`, `mp4`, `webm`), without subfolders, in as many requests as the limits need. It leaves out images over the size limit and names them. It stops at the first request that fails and says which one; the requests before it are in the gallery already, so don't send those files again. A folder that needs several requests is split in your shell's order, which puts `img10.jpg` before `img2.jpg`: if the order in the album matters, number the files with leading zeros (`img002.jpg`).

The gallery's limits apply: images up to `ImageUpload__MaxSizeMb`, at most `ImageUpload__MaxBatchFiles` files a request, and one refused file refuses the whole request. The whole request can hold at most the batch limit times the image size limit, and never less than 4 GB (with the defaults, about 10 GB), clips included; one over that, or over the free space where the server buffers uploads, is a 413, and so is one with an image over the size limit. Too many files, or a file that isn't an image or clip, is a 422.

### Path Mapping

Used when services run in different Docker containers or across different network mounts with differing directory paths:

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `PathMapping:QBittorrentPrefix` | `PathMapping__QBittorrentPrefix` | *(none)* | Download path prefix as reported by qBittorrent (e.g. `/downloads/complete`). |
| `PathMapping:JavinizerPrefix` | `PathMapping__JavinizerPrefix` | *(none)* | Corresponding path prefix as seen by `javinizer-go` (e.g. `/data/torrents`). Must be inside one of javinizer-go's `api.security.allowed_directories` (Javbuddy warns when it isn't). |
| `PathMapping:AppPrefix` | `PathMapping__AppPrefix` | *(none)* | Corresponding path prefix as seen by Javbuddy (needed for VR part-merging, and to tell whether another torrent uses the same files before a download is deleted). |

### FFmpeg (Video Processing & VR Merge)

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `Ffmpeg:Path` | `Ffmpeg__Path` | *(system PATH)* | Explicit path to `ffmpeg` executable. When unset, resolves `ffmpeg` from system `PATH`. |
| `Ffmpeg:ProbePath` | `Ffmpeg__ProbePath` | *(system PATH)* | Explicit path to `ffprobe` executable. When unset, resolves `ffprobe` from system `PATH`. |

### Image Cache

Javbuddy converts and caches cover posters, fanart, extrafanart, and actor images to WebP format for fast browsing. DeoVR's seek-bar preview mosaics and list thumbnails (each movie's fanart, downscaled to 800px) are cached here too, as JPEGs since DeoVR doesn't show WebP, in every mode except `Disabled`, which builds them on each request instead. While DeoVR is enabled, the Image Cache task builds the thumbnails and the seek-bar previews (from each movie's main-file trickplay) ahead of time; otherwise each is built on its first request. The task also finds actor photos whose cached file is incomplete and converts them again from the stored original. The TTL, size limit and purge apply to them like any cached image.

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `ImageCache:Path` | `ImageCache__Path` | `<ContentRoot>/cache` | Filesystem directory for sharded on-disk WebP cache files. Must be a dedicated directory (see below). |
| `ImageCache:Mode` | `ImageCache__Mode` | `LocalMovies` | Caching policy. Options: `Disabled`, `Thumbnails`, `LocalMovies`, `AllMovies`. |
| `ImageCache:TtlHours` | `ImageCache__TtlHours` | *(none / unlimited)* | Number of hours before cached images are deemed stale and re-fetched/re-generated (at most 876000). |
| `ImageCache:MaxSizeMb` | `ImageCache__MaxSizeMb` | *(none / unlimited)* | Maximum cache directory size in MB. Over it, the least recently used files are evicted in the background until the cache is at 90% of the limit, so it can go over for a moment. Clips being exported (`clip-exports/`) don't count. |
| `ImageCache:QualityFull` | `ImageCache__QualityFull` | `82` | WebP conversion quality for full-size images (1-100). |
| `ImageCache:QualityThumb` | `ImageCache__QualityThumb` | `85` | WebP conversion quality for thumbnails (1-100). |

**`ImageCache:Path` must be a dedicated directory.** The cache is disposable: the Image Cache task's sweep, size-limit eviction and the Purge Cache button on System > Status delete files under it. Javbuddy refuses to start, and the error names both paths, when the object store (`ObjectStore:Path`), the data directory (the SQLite file's folder, or `Data:Path`), the backup folder (`Backup:Path`) or the app's content root is inside the cache directory or is the same directory. So `ImageCache__Path=/data` with `ObjectStore__Path=/data/objects` is refused; use sibling folders like `/cache` and `/objects` instead. The other way round is fine: the default `<ContentRoot>/cache` sits inside the content root. As a second safeguard, cache cleanup only deletes the cache's own files, `<2 hex>/<32-hex id>.webp|.webm|.jpg` (plus the `<32-hex id>.tmp.webp|.tmp.webm` temp files an interrupted scene or highlight still or preview leaves behind), and never touches anything else under the directory, including `clip-exports/`, which clip export cleans up on its own.

If the key folder (`DataProtection:KeysPath`) is inside the cache directory, or one of the folders above ends up in it through a symbolic link, Javbuddy starts but logs a warning that names both paths. Its own cleanup leaves those files alone, but emptying the cache folder by hand would delete them. Give `ImageCache__Path` a folder of its own; the images are cached again. Two mounts of the same host folder can't be recognized, so keep those apart yourself.

### Image Upload

Controls the maximum permitted file size and batch file count for actor gallery photos, custom actor portraits, a movie's extrafanart images and replacement covers, including URL imports.

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `ImageUpload:MaxSizeMb` | `ImageUpload__MaxSizeMb` | `20` | Maximum image upload file size in megabytes. Generated extrafanart stills are held to it too. Whatever its file size, an image over 150 megapixels (64 for PNG and GIF, which only decode at full size) is refused. Video clips (MP4/WebM) uploaded to an actor photo gallery are exempt, but count toward the API's limit for a whole upload request: this times `ImageUpload__MaxBatchFiles`, at least 4 GB. |
| `ImageUpload:MaxBatchFiles` | `ImageUpload__MaxBatchFiles` | `500` | Maximum number of images allowed per batch of actor photos or extrafanart images. |

### Storage Tiers

Javbuddy's persisted data splits into three independent tiers with different I/O, durability, and cost requirements, so each can be backed by a different volume/storage class:

1. **Database & keys** (`ConnectionStrings:Default`, `DataProtection:KeysPath`) — the SQLite DB (unless the database is Postgres) and the ASP.NET DataProtection key ring. Needs strong POSIX locking and low-latency random I/O; belongs on replicated block storage (Ceph RBD, Longhorn), never NFS — NFS risks corrupted SQLite locks and slow transactions. The database runs in WAL mode, so `Javbuddy.db-wal` and `Javbuddy.db-shm` appear next to it (keep them on the same volume; WAL also needs shared memory, which is another reason it can't live on NFS, and why Docker Desktop bind mounts from a Windows or macOS host are a poor fit too — use a named volume there). A file copy of the database alone, taken while the app is running, can miss recent writes.
2. **Disposable image cache** (`ImageCache:Path`) — generated WebP thumbnails/covers. High-IOPS, fully regenerable; fine on a single-replica PVC or fast local disk (NVMe/SSD), and safe to lose.
3. **Durable object store** (`ObjectStore:Path`) — canonical uploaded actor portraits and gallery photos, cropped covers of movies without a local folder, and generated trickplay. Not part of Javbuddy's own backups, so back it up separately (trickplay can be left out: it regenerates). Bulk capacity rather than latency-sensitive; suits NFS/ReadWriteMany without consuming expensive replicated block storage. One store (`Services/Infrastructure/ObjectStore.cs`, currently backed by the filesystem) with one key prefix per kind of data.

### Application Data

All durable files live in one object store under `ObjectStore:Path`, one key prefix per kind of data:

- `actor-images/<2 hex>/<guid>.<ext>` — newly uploaded or downloaded actor portraits and gallery photos keep their original bytes here, outside the disposable WebP cache, with their original `.jpg`, `.png`, or `.webp` extension; clearing the image cache does not clear them. In-flight uploads are staged under the local OS temp directory (never the object store) until committed, so staging never touches a network-mounted volume.
- `movie-covers/<CODE>.jpg` — the cover you cropped for a movie that has no local folder (with one, the crop is written to the folder as `poster.jpg` instead). `<CODE>` is the movie's code in upper case, with any character a file name can't hold as `%XX`. The image cache's copies are made from it. A poster in the movie's folder is always shown first; the stored crop stays for when the folder goes, until a new crop replaces it or the movie is deleted.
- `trickplay/<CODE>/<identity>/0.webp, 1.webp, …` — generated trickplay tile sheets, indexed by database rows.

A name ending in `.copy.webp` (under `actor-images/` and `movie-covers/`) isn't an original. Earlier versions kept some actor images and every such cover crop only in the image cache. The Image Cache task copies what is still there to the object store once, as the converted WebP it is; the cached files are kept until that has worked, also by Purge Cache and the size limit. After restoring a database backup from before the copy, the task links the actor images to their copies again. The Library Maintenance task deletes stored actor images nothing uses and crops of deleted movies, once they are a day old.

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `ObjectStore:Path` | `ObjectStore__Path` | `<ContentRoot>/data/objects` | Directory of the durable object store. |

#### Cache Modes:
- **`LocalMovies`** *(default)*: Caches WebP versions of all local movie and actor images. Remote cover metadata images remain external redirects.
- **`Thumbnails`**: Generates and caches only thumbnail variants; full-size image requests serve original local files directly.
- **`AllMovies`**: In addition to local images, caches and crops remote metadata poster images.
- **`Disabled`**: Never writes to cache; serves local originals directly.

### R18.dev Reference Database

`R18Dev:Enabled` overrides the **Enable the r18.dev metadata source** setting of **Settings > Metadata**, which then shows it read-only.

| Key | Environment Variable | Default | Description |
|---|---|---|---|
| `R18Dev:Enabled` | `R18Dev__Enabled` | `false` | Turns the r18.dev metadata source on or off: the dump import, actor filmographies, the Missing pages and Movies > All releases. |
| `R18Dev:DumpSourceOverride` | `R18Dev__DumpSourceOverride` | *(none)* | Path or URL to an r18.dev database dump archive. When unset, uses standard upstream release URL. |

### Tracing (OpenTelemetry)

Javbuddy can send OpenTelemetry traces over OTLP to a trace backend (an OpenTelemetry Collector, Jaeger, Tempo, VictoriaTraces and so on), to see where the time goes in a slow page, click or API call. Tracing is off unless an endpoint is set; with none set, no spans are created or sent.

| Environment Variable | Default | Description |
|---|---|---|
| `OTEL_EXPORTER_OTLP_ENDPOINT` | *(none)* | Base URL of an OTLP receiver. With `http/protobuf`, `/v1/traces` is appended. |
| `OTEL_EXPORTER_OTLP_TRACES_ENDPOINT` | *(none)* | Full URL for traces, used exactly as given; takes precedence over `OTEL_EXPORTER_OTLP_ENDPOINT`. Use it for a backend whose traces path isn't `/v1/traces`, e.g. VictoriaTraces' `http://victoriatraces:10428/insert/opentelemetry/v1/traces`. |
| `OTEL_EXPORTER_OTLP_PROTOCOL` | `grpc` | `grpc` (usually port 4317) or `http/protobuf` (usually port 4318). VictoriaTraces needs `http/protobuf`. |
| `OTEL_EXPORTER_OTLP_HEADERS` | *(none)* | Headers sent with each export, e.g. `Authorization=Bearer abc`. |
| `OTEL_EXPORTER_OTLP_TIMEOUT` / `OTEL_EXPORTER_OTLP_COMPRESSION` | *(exporter default)* / `none` | Export timeout in milliseconds, and `gzip` or `none`. |
| `OTEL_EXPORTER_OTLP_TRACES_PROTOCOL`, `_TRACES_HEADERS`, `_TRACES_TIMEOUT`, `_TRACES_COMPRESSION` | *(none)* | Traces-only overrides of the four settings above; each one set takes precedence. An unusable value (an endpoint that isn't an http(s) URL, an unknown protocol or compression, a timeout that isn't a positive number) stops Javbuddy at startup with a message naming the variable. |
| `OTEL_SERVICE_NAME` | `Javbuddy` | The service name traces, and the `target_info` series on `/metrics`, are reported under. |
| `OTEL_RESOURCE_ATTRIBUTES` | *(none)* | Extra resource attributes, e.g. `deployment.environment.name=prod,service.instance.id=nas`. A `service.name` here is used unless `OTEL_SERVICE_NAME` is also set. |
| `OTEL_TRACES_SAMPLER` / `OTEL_TRACES_SAMPLER_ARG` | `parentbased_always_on` | Sampling. Every trace is kept by default, which suits a single-user app; e.g. `parentbased_traceidratio` with `0.25` keeps a quarter. |
| `OTEL_DOTNET_EXPERIMENTAL_EFCORE_ENABLE_TRACE_DB_QUERY_PARAMETERS` | `false` | Adds each database query's parameter values to its span. Parameter values can include anything stored in the database, so only turn this on for a trace backend you'd trust with that data. |
| `OTEL_BSP_MAX_QUEUE_SIZE` | `2048` | Spans waiting to be exported. Spans beyond it are dropped, so a library rescan of thousands of movies may need it raised to keep its whole trace. |

What's traced:

- **Page loads and API calls**: each HTTP request, except health probes (`/healthz/*`), the `/metrics` scrape, static files, the Blazor WebSocket, and video streams and backup downloads (their duration is the time spent sending the file, so a stream that's slow to start isn't traced either).
- **Interactive pages**: once a page is interactive, its first render (`Render /movies/{RouteCode}`), each click or other event (named after the component and handler) and each in-page navigation (`Navigate /actors`) get their own traces, with the database queries and outgoing calls made while handling them.
- **Database queries**: each query against Javbuddy's database, named after its operation and table (`SELECT Movies`), with its SQL in `db.query.text` (literal values are stripped; parameter values are only included with the opt-in above), and each r18.dev reference database lookup as one `r18dev {operation}` span covering the whole lookup. A query with parameters also gets a `javbuddy.db.parameters_hash` tag: within one run of Javbuddy, two queries with the same hash had the same parameter values, so a query repeated with the same hash is redundant work while one repeated with different hashes is a loop over different rows. The hash is keyed with a secret that changes on every start and never leaves the process, so it can't be matched against guessed values.
- **Outgoing calls** to javinizer-go, Prowlarr, Jellyfin, qBittorrent and other services. Query strings are replaced with `*`, so an API key passed in a URL never reaches a trace. Fetching a release's download link isn't traced at all, since a private tracker's address can have a passkey in its path.
- **Background work**: each scheduled task run (`task Library Rescan`, linked to the click that started it when run from System > Tasks) and each item a background queue works through (trickplay, scene/highlight/apex media, `.nfo` drift checks, new-movie artwork, clip actor refreshes) is its own trace. Inside them, and inside requests: each ffmpeg/ffprobe run (`ffmpeg trickplay`, with an `ffmpeg gate wait` child when it had to queue behind other ffmpeg work), each MediaInfo probe, each movie's library metadata lookup, and each image conversion (`image convert`, with an `image conversion gate wait` child when it queued). An image request without an `image convert` child was served from the cache.

A failed span has Error status, the standard `error.type` attribute (an exception's type, or a short reason such as ffmpeg's `no_such_file`) and, when an exception caused it, an `exception` event with its message and stack trace. Every span carries a `javbuddy.outcome` (`success`, `skipped`, `cancelled`, `failure`, `timeout` and so on).

What traces contain: besides timings and SQL without its values, traces carry what identifies your library. Movie codes and actor names appear in request paths (`url.path`, e.g. `/movies/VLVO-135`), and codes in the `javbuddy.movie.code` tag of trickplay and library lookups. Exception messages and stack traces can name files and folders. Send traces only to a backend you'd trust with that.

Database spans always follow the current OpenTelemetry database conventions (`db.system.name`, `db.namespace`, `db.query.text`, `db.query.summary`), never the deprecated `db.statement` set; `OTEL_SEMCONV_STABILITY_OPT_IN` is set by Javbuddy itself and a value given for it is ignored.

The once-a-minute scheduler check and the `/metrics` gauge refresh aren't traced. Time a trace can't account for is mostly first-request warm-up (query compilation, JIT) and Blazor rendering, which have no spans of their own.

### Metrics (Prometheus)

`/metrics` serves Prometheus metrics (text exposition format), unauthenticated, like the health probes: ASP.NET Core, HttpClient, .NET runtime and EF Core instrumentation from OpenTelemetry, plus Javbuddy's own series below. Its own series' names and labels are a stable contract from 1.0 on; a rename, also of a `status`, `outcome`, `task`, `gate` or `reason` value listed here, is a breaking change and is listed in the CHANGELOG (see [Compatibility and versioning](compatibility.md#health-and-metrics) for what exactly is covered). Only counters end in `_total`. A counter or histogram appears once it has recorded something (except the scheduled task runs, which start at 0 for every task and outcome), and a gauge marked *absent* has no sample until there is a value. Library counts are refreshed in the background while something scrapes: the movie and actor counts every minute, so they can lag a few minutes behind; library composition, image cache size and last backup at most once an hour, since each reads every file, archive or movie file to work out, so they can lag up to an hour (a backup Javbuddy makes, imports, deletes or prunes still updates the last-backup age at once).

| Series | Type | Labels | Meaning |
|---|---|---|---|
| `javbuddy_movies` | gauge | `status` (`got`, `wanted`) | Tracked movies. |
| `javbuddy_actors` | gauge | | Tracked actors. |
| `javbuddy_library_video_files_by_codec` | gauge | `codec` (such as `h264`, `hevc`, `av1`, `other`, `unknown`) | Library video files, by normalized video codec; `unknown` when Javbuddy has no media info for the file. |
| `javbuddy_library_video_files_by_resolution` | gauge | `resolution_bucket` (such as `sd`, `1080p`, `4k`, `8k_plus`, `unknown`) | Library video files, by resolution bucket (from frame width). |
| `javbuddy_library_video_files_by_container` | gauge | `container` (such as `mp4`, `mkv`, `avi`, `other`, `unknown`) | Library video files, by normalized container. |
| `javbuddy_image_cache_files` | gauge | | Files in the image cache. |
| `javbuddy_image_cache_bytes` | gauge | | Total size of the image cache. |
| `javbuddy_image_cache_conversions_total` | counter | | On-demand image cache conversions. |
| `javbuddy_last_backup_age_seconds` | gauge | | Seconds since the newest database backup; absent when there is none. |
| `javbuddy_scheduled_task_runs_total` | counter | `task` ([task slug](#task-labels)), `outcome` (`succeeded`, `failed`, `cancelled`, `interrupted`) | Finished scheduled task runs; see [Task run outcomes](#task-run-outcomes). |
| `javbuddy_scheduled_task_duration_seconds` | histogram | `task` ([task slug](#task-labels)) | Scheduled task run time, whatever the outcome. |
| `javbuddy_scheduled_task_last_success_timestamp_seconds` | gauge | `task` ([task slug](#task-labels)) | Unix time of each task's last successful run; absent for a task that never succeeded. |
| `javbuddy_torrent_grabs_total` | counter | `outcome` (`succeeded`, `failed`) | Torrent grab attempts; `failed` when the release could not be downloaded or qBittorrent did not take it. |
| `javbuddy_vr_merge_jobs_total` | counter | `outcome` (`succeeded`, `failed`, `cancelled`) | Finished VR part-merge jobs; `failed` covers a merge that was refused, one where ffmpeg failed or the result did not pass its checks (each logged as a warning with the reason) and an unexpected error (logged as an error with the exception), `cancelled` one stopped by you or by Javbuddy stopping. |
| `javbuddy_vr_merge_active_jobs` | gauge | | VR part-merge jobs running now. |
| `javbuddy_ffmpeg_runs_total` | counter | `operation` (such as `probe`, `still`, `trickplay`, `concat`), `outcome` (`succeeded`, `failed`, `cancelled`) | Finished ffmpeg/ffprobe runs; a run killed at its deadline is `failed`. |
| `javbuddy_ffmpeg_duration_seconds` | histogram | `operation` | ffmpeg/ffprobe run time, excluding time queued on a gate. |
| `javbuddy_ffmpeg_gate_wait_seconds` | histogram | `gate` (`long`, `short`) | Time spent waiting for a free ffmpeg slot. |
| `javbuddy_ffmpeg_active_processes` | gauge | `gate` (`long`, `short`, `none`) | ffmpeg/ffprobe processes running now. |
| `javbuddy_ffmpeg_gate_queue_depth` | gauge | `gate` (`long`, `short`) | Callers waiting for a free ffmpeg slot; persistently above 0 means ffmpeg is the bottleneck. |
| `javbuddy_ffmpeg_input_media_seconds_total` | counter | `operation` | Seconds of media covered by successful runs. |
| `javbuddy_ffmpeg_input_bytes_total` | counter | `operation` | Input size of successful whole-file runs. |
| `javbuddy_ffmpeg_output_bytes_total` | counter | `operation` | Bytes written by successful runs. |
| `javbuddy_ffmpeg_speed_ratio` | histogram | `operation` | Media seconds per wall-clock second; low values point at slow disks or NAS mounts. |
| `javbuddy_ffmpeg_failures_total` | counter | `operation`, `reason` (`invalid_data`, `no_such_file`, `moov_atom_missing`, `permission`, `timeout`, `other`) | Failed runs, by reason from stderr, or `timeout` for a run killed at its deadline (1 minute for ffprobe, 2 minutes for a still or hover preview). |
| `javbuddy_ffmpeg_kills_total` | counter | `operation` | Process trees killed (a cancelled run). |
| `javbuddy_ffmpeg_priority_downgrade_failures_total` | counter | | Processes that couldn't be lowered to below-normal priority. |
| `javbuddy_ffmpeg_binary_available` | gauge | | 1 when both ffmpeg and ffprobe were found, else 0. |
| `javbuddy_ffmpeg_binary_info` | gauge | `version` | Constant 1, labelled with the ffmpeg version; absent when it couldn't be read. |

Every series also carries the exporter's `otel_scope_name="Javbuddy"` label, and `target_info` carries the service name (see `OTEL_SERVICE_NAME` above).

Every `outcome` label uses the same words, so one query fits all of them: `succeeded`, `failed` and `cancelled`, plus `interrupted` for task runs. [Traces](#tracing-opentelemetry) are separate: their `javbuddy.outcome` has its own words (`success`, `failure`, ...), and a task's span carries its display name.

#### Task labels

The `task` label is the task's fixed slug, the same one the [API](#public-api) uses, not the name shown on System > Tasks: `database-backup` (Database Backup), `database-maintenance` (Database Maintenance), `image-cache` (Image Cache), `jellyfin-link-sync` (Jellyfin Link Sync), `library-maintenance` (Library Maintenance), `library-rescan` (Library Rescan), `movie-discovery-scan` (Movie Discovery Scan), `qbittorrent-sync` (qBittorrent Sync, which runs in the background and isn't listed on that page or in the API), `r18dev-dump-import` (r18.dev Dump Import), `trickplay-backfill` (Trickplay Backfill) and `wanted-release-search` (Wanted Release Search).

#### Task run outcomes

A run is `succeeded`, `failed` (the task threw an error), `cancelled` (stopped from System > Tasks) or `interrupted` (cut off by Javbuddy stopping), as in the task history. qBittorrent Sync, which keeps no history, is `failed` each minute that qBittorrent is set up but doesn't answer or refuses the API key, and `succeeded` when qBittorrent isn't set up. To alert on errors, match `outcome="failed"` rather than everything but `succeeded`.

A run is counted when it ends, so like any counter the counts start again from zero when Javbuddy restarts. A run left unfinished by a crash, a kill or a power cut is counted as `interrupted` once, at the next start, and adds nothing to the duration histogram. That count is already there at the first scrape after the start, so `increase()` can miss it; `javbuddy_scheduled_task_runs_total{outcome="interrupted"} > 0` finds it until the next restart. Two kinds of run cut off by a crash aren't counted: one of a task that no longer exists in the version that starts, and one of qBittorrent Sync, which keeps no history. A run cut off by a normal shutdown is counted by the process that is stopping, so a scrape will rarely see it; the task history still lists it. Marking a stuck run as failed on System > Tasks isn't counted.

---

## One Instance per Database

Run only one Javbuddy against a database and its `/data` folder, with SQLite and with PostgreSQL alike. Instances don't know about each other: task locks, job queues and caches live in each process's memory. A second one can run the same task at the same time, show stale data, and, on starting, treat the first one's running tasks and video rewrites as interrupted ones to clean up. So don't add replicas, and stop the old version before starting the new one when you update.

## Container

Settings of the Docker image itself, read by its entrypoint or by SQLite rather than by Javbuddy's configuration.

| Environment Variable | Default | Description |
|---|---|---|
| `UMASK` | `022` | The umask the Javbuddy process runs with. The default gives new files `0644` and folders `0755`. Set `002` to create group-writable files (`0664`/`0775`) when you share the library through a group; see [Folder permissions](getting-started.md#folder-permissions). |
| `TZ` | *(none; the container's own, usually UTC)* | The time zone for the times Javbuddy renders on the server (last run, fetched at, …) and for the days and months on **System > Statistics** and in the yearly recap, as an IANA name such as `Europe/Berlin`. The image ships the time zone database. |
| `ASPNETCORE_HTTP_PORTS` | `8080` | The port Javbuddy listens on inside the container. Map it with `ports:` (`"5000:8080"`); if you change it, override the `healthcheck:` to match. |
| `SQLITE_TMPDIR` | `/data/tmp` | Where SQLite puts its temporary files, such as the copy `VACUUM` builds. Javbuddy creates the folder at start and removes SQLite's leftovers from it (at start, and daily once they're a week old). Keep it on the `/data` volume (not under `/cache`, whose cleanup would touch it). |

**Storage paths in the image.** It sets `ConnectionStrings__Default`, `Data__Path` and `DataProtection__KeysPath` to paths under `/data`, `ImageCache__Path` to `/cache` and `ObjectStore__Path` to `/objects`, so you only set these to use other folders. Use absolute paths on a mounted volume: a relative path, or `ConnectionStrings__Default`, `ImageCache__Path`, `ObjectStore__Path` or `Data__Path` set to an empty value, ends up in the program folder `/app`, which belongs to root and is read-only for the container's user. Javbuddy then refuses to start and names the setting (this includes `Backup__Path`). A writable volume mounted under `/app`, such as `/app/data`, works.

The image also has a `HEALTHCHECK` against `/healthz/live`; see [Health check and read-only root filesystem](getting-started.md#health-check-and-read-only-root-filesystem).

---

## Docker Compose Example

The full, working Compose file (Javbuddy with javinizer-go, qBittorrent and Prowlarr, the `/data`, `/cache` and `/objects` volumes, the library at `/media` and downloads at `/downloads`, both read/write, and `user: PUID:PGID`) is in [Getting started](getting-started.md#2-deploy-the-services); [`docker-compose.yml`](../docker-compose.yml) in the repository is the Javbuddy-only version. The image already sets the database, key ring, cache and object store paths to those volumes, so none of them needs an environment entry. Settings from this page go under the same service's `environment:`, for example:

```yaml
services:
  javbuddy:
    environment:
      LocalLibrary__RootPaths__0: /media
      ImageCache__MaxSizeMb: "2048"
      Javinizer__BaseUrl: http://javinizer:8765
      Javinizer__ApiKey: your-token-here
      QBittorrent__BaseUrl: http://qbittorrent:8080
      QBittorrent__ApiKey: your-qbittorrent-api-key
      QBittorrent__Category: jav
      TZ: Europe/Berlin
```

[Path mappings](library-guide.md#when-the-services-see-different-paths) are needed only when the services see the same folder at different paths. If, say, qBittorrent reports `/downloads/complete` while javinizer-go sees it at `/media/downloads` and Javbuddy at `/downloads` (mounted read/write, since VR merge writes there), set `PathMapping__QBittorrentPrefix=/downloads/complete`, `PathMapping__JavinizerPrefix=/media/downloads` and `PathMapping__AppPrefix=/downloads`.

## Kubernetes Example

Illustrates the same three storage tiers as separate `PersistentVolumeClaim`s, each backed by a storage class suited to its access pattern. The library is mounted read/write (see [Folder permissions](getting-started.md#folder-permissions)); the example assumes an existing claim `jav-library`. `fsGroup: 1654` makes Kubernetes give the image's user (UID `1654`) write access to volumes that a provisioner created root-owned, which would otherwise crash the first start. The probes use the [health endpoints](#endpoints): the startup probe allows up to five minutes, since a restore or a migration runs before Javbuddy listens. Raise its `failureThreshold` before you restore a database of several GB, or Kubernetes may stop the restore partway and start it over.

Keep `replicas: 1` and `strategy: { type: Recreate }` (see [One instance per database](#one-instance-per-database)). Kubernetes' default, `RollingUpdate`, starts the new pod while the old one still runs, so the new version would migrate a database the old one is writing to. With `Recreate`, Javbuddy is unreachable while it updates.

```yaml
apiVersion: v1
kind: PersistentVolumeClaim
metadata:
  name: javbuddy-data
spec:
  accessModes: ["ReadWriteOnce"]
  storageClassName: ceph-block   # Replicated block storage for SQLite + DataProtection keys
  resources:
    requests:
      storage: 5Gi
---
apiVersion: v1
kind: PersistentVolumeClaim
metadata:
  name: javbuddy-cache
spec:
  accessModes: ["ReadWriteOnce"]
  storageClassName: local-path   # Fast local/single-replica disk for the disposable WebP cache
  resources:
    requests:
      storage: 20Gi
---
apiVersion: v1
kind: PersistentVolumeClaim
metadata:
  name: javbuddy-objects
spec:
  accessModes: ["ReadWriteMany"]
  storageClassName: nfs-client   # Bulk NFS storage for the durable object store
  resources:
    requests:
      storage: 100Gi
---
apiVersion: apps/v1
kind: Deployment
metadata:
  name: javbuddy
spec:
  replicas: 1          # only one instance may run against a database
  strategy:
    type: Recreate     # stop the old pod before the new one starts
  selector:
    matchLabels: { app: javbuddy }
  template:
    metadata:
      labels: { app: javbuddy }
    spec:
      securityContext:
        runAsNonRoot: true
        fsGroup: 1654
      terminationGracePeriodSeconds: 35   # Javbuddy takes up to 30 s to shut down, the default
      containers:
        - name: javbuddy
          image: ghcr.io/javbuddy/javbuddy:latest   # or pin a release, e.g. :1.0.0
          ports:
            - containerPort: 8080
          env:
            - name: LocalLibrary__RootPaths__0
              value: /media
          startupProbe:
            httpGet: { path: /healthz/live, port: 8080 }
            periodSeconds: 10
            failureThreshold: 30
          livenessProbe:
            httpGet: { path: /healthz/live, port: 8080 }
            periodSeconds: 30
          readinessProbe:
            httpGet: { path: /healthz/ready, port: 8080 }
            periodSeconds: 15
          volumeMounts:
            - { name: data, mountPath: /data }
            - { name: cache, mountPath: /cache }
            - { name: objects, mountPath: /objects }
            - { name: library, mountPath: /media }
      volumes:
        - name: data
          persistentVolumeClaim: { claimName: javbuddy-data }
        - name: cache
          persistentVolumeClaim: { claimName: javbuddy-cache }
        - name: objects
          persistentVolumeClaim: { claimName: javbuddy-objects }
        - name: library
          persistentVolumeClaim: { claimName: jav-library }
```
