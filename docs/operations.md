# Operations

Running Javbuddy day to day: what it needs, where its logs and data are, how to check on it, and how to remove it. For the first deployment see [Getting started](getting-started.md); for HTTPS and a hostname see [Reverse proxy](reverse-proxy.md).

## Resources

- **Memory and CPU.** Javbuddy itself is a single .NET process. The heavy work is ffmpeg, run for hover previews, scene stills, trickplay and scene detection, and for merging and repairing video. Whole-file jobs (full trickplay, scene detection) share one slot, and the short jobs (previews, scene stills, highlight-clip trickplay) another, so at most one of each runs at a time; the stream-copy jobs (VR merge, clip export, repair, chapter writing) run outside those slots. AV1 hover previews (SVT-AV1) used about 125 MB more memory per encode than the VP9 ones they replaced (as measured for 0.15.0, see the CHANGELOG), on top of the app's own memory. On a small NAS box that is the thing to watch: leave headroom for ffmpeg, and if the container is killed for memory (`docker inspect javbuddy --format '{{.State.OOMKilled}}'` says `true`), give it a higher limit.
- **Large libraries.** The Movies grid, the actor and tag lists are virtualized or paged, so a library of 10,000+ movies doesn't load into the page at once. The first scan or import of a big library, and generating trickplay or previews for all of it, is the slow part; both run in the background as scheduled tasks (**System → Tasks**) and can take hours. Use PostgreSQL if you want the database on its own host (see [PostgreSQL](configuration.md#postgresql)). There are no measured RAM figures per library size; the process and .NET runtime memory series on `/metrics` show what yours uses.
- **Disk.** The database and backups under `/data` (SQLite needs a local disk with proper file locking, never NFS), the disposable image cache under `/cache` (unbounded unless you set `ImageCache__MaxSizeMb`), and the durable object store under `/objects` (actor photos, cropped covers and trickplay, which grows with the library).

## Logs

Javbuddy logs to **standard output** only, with no log file of its own. With Docker:

```bash
docker logs javbuddy              # everything so far
docker logs -f --since 1h javbuddy
```

The level is the standard .NET one. The default is `Information` (ASP.NET Core and EF Core at `Warning`). To see more, set it in the environment and restart:

```yaml
environment:
  Logging__LogLevel__Default: Debug
  # one namespace only, e.g. outgoing HTTP calls:
  Logging__LogLevel__System.Net.Http.HttpClient: Information
```

Startup problems (a setting that doesn't parse, a database from a newer version, a failed pre-upgrade backup) are logged as warnings or errors at the start. Docker keeps container logs without a size limit under its default `json-file` driver; set `logging: {driver: json-file, options: {max-size: "10m", max-file: "3"}}` on the service so they don't fill the disk.

## Health and metrics

- `/healthz/live`: answers 200 whenever the process is serving, without checking anything.
- `/healthz/ready`: 200 only when the database answers; 503 otherwise, including when it takes longer than 3 seconds.
- `/metrics`: Prometheus metrics, including Javbuddy's own series (see [Metrics](configuration.md#metrics-prometheus)).

None of the three needs a login, so don't publish them beyond where you trust (see [Reverse proxy](reverse-proxy.md#behind-an-authenticating-proxy)). Point your orchestrator or uptime monitor at `/healthz/ready`.

## Backups and restore

Automatic and manual backups are on **System → Backups** and are described in [Database backups](configuration.md#database-backups). They hold the database only: copy `/objects` yourself to keep uploaded actor photos and cropped covers. Javbuddy also backs up the database itself before an upgrade that migrates it. To restore when the page isn't reachable because Javbuddy won't start, follow [Restoring by hand](getting-started.md#restoring-by-hand-when-javbuddy-wont-start).

## Where the data is

In the official image (the paths are the defaults of the volumes in the Compose files):

| Path | What it holds | Lose it and… |
|---|---|---|
| `/data` | The SQLite database `Javbuddy.db` (your library records, settings and saved connection keys), `backups/`, `dataprotection-keys/`, and the imported r18.dev reference database `Javbuddy.r18dev.db` when r18.dev is on | The library's records and settings go; the backups in it with them, so copy backups elsewhere. (The r18.dev database can be imported again.) |
| `/objects` | Uploaded actor photos and portraits, cropped covers of movies without a local folder, and trickplay sheets | The photos, portraits and crops are gone; trickplay regenerates. They aren't in the backups, so copy this folder elsewhere too. |
| `/cache` | The WebP image cache | Nothing: it rebuilds on demand. |
| your media folders (`/media`, `/downloads`) | The movies, their images and `.nfo` files | They are your library; Javbuddy only stores records about them. |

With PostgreSQL the database lives in the Postgres server instead of `/data/Javbuddy.db`; `/data` still holds backups, the keys and the r18.dev database.

## Uninstalling

1. Take a backup first if you might come back (**System → Backups**, then download it).
2. `docker compose down` stops and removes the container.
3. To remove Javbuddy's own data, delete its `/data`, `/cache` and `/objects` folders (or volumes, `docker compose down -v` for named ones), and with PostgreSQL drop its database.
4. Your media library isn't touched by any of this: Javbuddy never stores your movies in its volumes, so there's nothing to clean up there. The `.nfo` files and images it wrote next to your movies stay, and Jellyfin and javinizer-go keep reading them.
