# Operations

Running Javbuddy day to day: what it needs, where its logs and data are, how to check on it, and how to remove it. For the first deployment see [Getting started](getting-started.md); for HTTPS and a hostname see [Reverse proxy](reverse-proxy.md).

## Resources

- **Memory and CPU.** Javbuddy itself is a single .NET process. The heavy work is ffmpeg, run for hover previews, scene stills, trickplay and scene detection, and for merging and repairing video. Whole-file jobs (full trickplay, scene detection) share one slot, and the short jobs (previews, scene stills, highlight-clip trickplay) another, so at most one of each runs at a time; the stream-copy jobs (VR merge, clip export, repair, chapter writing) run outside those slots. AV1 hover previews (SVT-AV1) used about 125 MB more memory per encode than the VP9 ones they replaced (as measured for 0.15.0, see the CHANGELOG), on top of the app's own memory. On a small NAS box that is the thing to watch: leave headroom for ffmpeg, and if the container is killed for memory (`docker inspect "$(docker compose ps -aq javbuddy)" --format '{{.State.OOMKilled}}'` says `true`), give it a higher limit. That flag resets when the container restarts, so `false` doesn't rule it out; the host's kernel log keeps the kill (`sudo dmesg -T | grep -i 'killed process'`).
- **Large libraries.** The Movies grid, the actor and tag lists are virtualized or paged, so a library of 10,000+ movies doesn't load into the page at once. The first scan or import of a big library, and generating trickplay or previews for all of it, is the slow part; both run in the background as scheduled tasks (**System → Tasks**) and can take hours. Use PostgreSQL if you want the database on its own host (see [PostgreSQL](configuration.md#postgresql)). There are no measured RAM figures per library size; the process and .NET runtime memory series on `/metrics` show what yours uses.
- **Disk.** The database and backups under `/data` (SQLite needs a local disk with proper file locking, never NFS), the disposable image cache under `/cache` (unbounded unless you set `ImageCache__MaxSizeMb`), and the durable object store under `/objects` (actor photos, cropped covers and trickplay, which grows with the library).

## Logs

Javbuddy logs to **standard output** only, with no log file of its own. With Docker Compose (run the `docker compose` commands on this page from the folder of your compose file):

```bash
docker compose logs javbuddy              # everything so far
docker compose logs -f --since 1h javbuddy
```

The level is the standard .NET one. The default is `Information` (ASP.NET Core, EF Core and outgoing HTTP calls at `Warning`). To see more, set it in the environment and restart:

```yaml
environment:
  Logging__LogLevel__Default: Debug
  # one namespace only, e.g. outgoing HTTP calls:
  Logging__LogLevel__System.Net.Http.HttpClient: Information
```

Startup problems (a setting that doesn't parse, a database that can't be opened or is from a newer version, a failed pre-upgrade backup) are logged as warnings or errors at the start. Docker keeps container logs without a size limit under its default `json-file` driver. The repository's [`docker-compose.yml`](../docker-compose.yml) limits them to 3 files of 10 MB. The compose examples in the README, [Getting started](getting-started.md) and [Configuration](configuration.md) don't; if you started from one of those, or wrote your own, set `logging: {driver: json-file, options: {max-size: "10m", max-file: "3"}}` on the service so they don't fill the disk.

## Health and metrics

- `/healthz/live`: answers 200 whenever the process is serving, without checking anything.
- `/healthz/ready`: 200 only when the database answers; 503 otherwise, including when it takes longer than 3 seconds.
- `/metrics`: Prometheus metrics, including Javbuddy's own series (see [Metrics](configuration.md#metrics-prometheus)).

None of the three needs a login, so don't publish them beyond where you trust (see [Reverse proxy](reverse-proxy.md#behind-an-authenticating-proxy)). Point your orchestrator or uptime monitor at `/healthz/ready`. Like every address of Javbuddy, they answer a 400 to a host name it doesn't know: an IP address, a name without a dot (`javbuddy:8080`) and a full Kubernetes name (`javbuddy.<namespace>.svc.cluster.local`) work, while `javbuddy.<namespace>`, `javbuddy.<namespace>.svc` or a domain of your own goes in [`AllowedHosts`](configuration.md#host-names).

## Database maintenance

The **Database Maintenance** task (System → Tasks) runs weekly. On SQLite it rebuilds the database file (a vacuum) when at least 10% of it is free space left by deleted data, and it needs free disk space for that: up to twice the size of the data when `/data` holds SQLite's temporary files too, as it does by default.

**Compact database**, in the same row, does the rebuild however little space is free. Use it when something deleted must no longer be in the file, such as the download links in the changelog's security notes: SQLite leaves deleted data in the file until that space is reused, and every new backup copies it along. Existing backups keep it, so delete those too. The run fails, and says so, when the disk has too little room.

While the database is being rebuilt, which can take minutes on a file of several GB, pages keep loading but nothing can be saved, and a notice on every page says so. A save waits up to 30 seconds and then says that database maintenance is running; the API answers 503 with `Retry-After`. The change was not saved in that case, so try again later. Actions that also change files in your library or torrents in qBittorrent are refused at once, before anything is changed. The health endpoints aren't affected.

On PostgreSQL the task runs `VACUUM (ANALYZE)`, which blocks no saves and doesn't rewrite the files, so there is no **Compact database** there.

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
