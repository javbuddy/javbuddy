# Javbuddy

Javbuddy is a self-hosted manager for JAV collections, modeled on Sonarr/Radarr: track the movies you want and the ones you own, pull metadata from javinizer-go, grab releases through Prowlarr and qBittorrent, organize finished downloads into your library, and watch them in the built-in player. See the [screenshots](docs/screenshots.md) for a look at the UI.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/movies-dark.png">
  <img alt="Movies grid" src="docs/assets/movies.png">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/assets/movie-detail-full-dark.png">
  <img alt="Movie detail" src="docs/assets/movie-detail-full.png">
</picture>

## Disclaimers

- **AI disclosure.** This project was created 100% with AI.
- **Adult content.** Javbuddy manages collections of adult videos and pulls metadata and cover images from adult-content sources. It is for adults only and ships no media. You are responsible for what you add to your library and for following the law where you live. Download only what you are allowed to.
- **No authentication.** Javbuddy has no login of its own. Run it on a network you trust, or put it behind a reverse proxy that adds authentication, such as basic auth or an OIDC proxy (see [Reverse proxy](docs/reverse-proxy.md); Javbuddy must be served at the root of a host, not under a sub-path like `/javbuddy`). To open it under a name of your own, such as `jav.example.com`, list the name in [`AllowedHosts`](docs/configuration.md#host-names).
- **Docker only.** Docker is the only supported way to run it. Anything else, including native hosting on Windows or macOS, is best effort.
- **Browser support.** It has been tested only on Chromium on desktop.

## Features

### Library & browsing
- **Movies** grid with Wanted / Downloading / Got status badges, search, faceted filters (resolution, codec, VR / 3D format, content type, studio, label, genre, cast attributes, `.nfo` drift; release year, runtime, bitrate, file size and cast size ranges; libraries, content types, genres, studios and actors can be excluded as well as included) and sorting.
- **Add New** (`/add/new`) adds a movie by its code and fetches its metadata. **Library Import** (`/add/import`) scans folders already on disk and imports what it finds, so an existing collection becomes tracked in one pass.
- **Movie detail**: edit metadata, crop the cover, edit cast and tags, see media info, keep several file versions of one movie, and view or edit the `.nfo` and resolve conflicts between it and the database. VR / 3D format is detected from file names and can be overridden; content type (censored / uncensored / decensored) is set per version, and a version restored by Jasna is marked decensored automatically, with its restoration settings shown in media info.
- **Review** (`/movies/review`) walks the library one movie at a time in a player, so you can check its cast, tags and scenes, mark it reviewed and move on. A related **Cleanup** mode is for deciding what to keep: snooze a movie for 90 days, blacklist it, or delete it with its folder. **Edit metadata** on a movie's page undoes a snooze or the blacklisting, and the **Filter** menu on the Movies page finds these movies.
- **Discover** (`/movies/discover`) scans studio sites for new and upcoming releases, grouped by studio with the credited actresses matched to the ones you track. Search, filter (for example to only releases with your actors) and sort what it found, and add a candidate to your wanted list in one click, or go through them one at a time in the **Swipe** view: right adds, left dismisses. Discovery is off until you enable a studio source in Settings > Metadata; once enabled, a scan runs weekly, or on demand with **Scan Now**.
- **Missing** lists every tracked movie you don't own yet and, if you turn on the regular search, which ones have a release to grab.
- **Tags**: a tag library with replacement and ignore rules, and a review rail for tags that appear for the first time.
- **Statistics** (`/system/statistics`): library overview in tabs, with its growth over time, scene coverage, resolution, codec, subtitle and release year breakdowns, movies added per month, the space taken by extra versions and freed by removing scenes or deleting movies, the biggest movies, average file size and bitrate, grabs per month and indexer, the actors' ages, heights and cup sizes, average scene and highlight lengths, where apexes fall and the movies with the most, tags that appear together, the movies, clips and actors watched most in Javbuddy's own players, what was watched in each month and the movies never watched (recording can be turned off), and top studios, labels, series, directors, actors and tags.
- **Wrapped** (`/system/wrapped/<year>`): your year of watching as a full-screen story of cards, opened from the Watched tab of Statistics. Each card can be saved as an image.

### Playback, scenes & highlights
- A built-in browser player streams straight from your library files, so you don't need a media server to watch.
- Scrub-bar trickplay previews are generated locally from each movie's video file.
- Mark **scenes** (non-overlapping chapters of a movie), tag the performers in each and write them back to the file as chapters.
- Mark **highlights** (favorite clips with their own performers and tags) and **apexes** (single favorite moments). Tags roll up from clips to scenes and the movie, and actors are inherited downwards; a tag can also be passed down to the clips inside a movie, scene or highlight with its ↓ toggle. **Actor tags** (blonde, brunette, …) tag one performer within a movie or clip and can be filtered on together with the actor. The rules are in [Scenes, highlights and apexes](docs/scenes-and-apexes.md).
- Download a scene, highlight or apex as a lossless clip (stream copy, no re-encode; MP4, WebM or MKV to suit the source) from its edit form in the clip editor, ready for an external decensoring or upscaling tool.
- **Remove scenes** you don't want from a movie's video file to save disk space, without re-encoding. This is permanent: the original is deleted once the shortened file has been checked.
- The **Scenes** wall (`/movies/scenes`) shows clips from the whole library, filterable by actor and tag, with Play all and Shuffle.
- **VR 2D** unwarps side-by-side 180° equirectangular or fisheye video, and top-bottom 360° video, into a flat view you can drag around, for watching VR releases without a headset. Flat 3D films with both eyes at full size show one eye as a normal picture. It opens automatically for movies tagged VR180 SBS, Fisheye SBS, VR360 TB, 3D FTAB or 3D FSBS, with the matching projection. The **VR** button in the player's bar, offered only for VR videos and for 3D films that aren't half-size or MVC, switches it off or to another projection.
- Optional **DeoVR** support (off by default): browse and play your movies in the DeoVR player, with a movie's versions as sources (those in the same VR or 3D format as the primary one), scenes as chapters, and your own filtered and sorted lists (**Settings > DeoVR**).

### Actors
- A tracked actor directory with profile data (birth date, height, measurements) from javinizer-go, r18.dev and minnano-av.
- Per-actor **Missing** releases from their r18.dev filmography that aren't in your library, with one-click search and add.
- Photo galleries with albums, batch upload and portrait promotion; animated GIFs/WebPs and short video clips play on hover. Merge duplicate actors, and keep aliases.

### Downloads & import
- Search Prowlarr indexers and send a torrent to qBittorrent from any movie or release.
- **Activity** shows the live download queue, where finished downloads can be sorted one after the other, and the history, with an active-download count in the sidebar. Its Torrents page lists everything in qBittorrent, so you can sort a torrent Javbuddy didn't grab.
- **Torrent sort** turns a finished download into a library folder on a single page: it finds the movies in it (also several in one download), leaves out small extra videos, looks up their metadata through javinizer-go and shows the resulting folder before anything moves. You can correct the match, the metadata, the poster and the screenshots. A queue then merges VR parts, renames and moves the files and, if you want, deletes the download, one sort after the other in the background. Downloads that pass every check can be sorted without you (**Settings > Automatic sorting**, off by default). Torrents of trackers you choose keep seeding until a ratio or a number of days, while your library gets a copy.

### System
- **Status**: integration health checks and disk space.
- **Backups**: automatic and on-demand database backups with retention, restore (applied on the next start), and import/export of backup files.
- **Tasks**: scheduled background jobs (library rescan, image cache, Jellyfin link sync, movie discovery, r18.dev import, trickplay backfill, library maintenance, database maintenance, database backup) with run-now and history.

## Integrations

| Service | Used for | Required |
|---|---|---|
| [javinizer-go](https://github.com/javinizer/javinizer-go) | Movie and actor metadata, cover images | Yes |
| [Prowlarr](https://prowlarr.com/) | Torrent search | For downloads |
| [qBittorrent](https://www.qbittorrent.org/) 5.2.0 or later | Downloading | For downloads |
| [Jellyfin](https://jellyfin.org/) | "Open in Jellyfin" links for movies and actors | No |
| [DeoVR](https://deovr.com/) | Browsing and playing movies in VR through its JSON API | No (off by default) |
| [FlareSolverr](https://github.com/FlareSolverr/FlareSolverr) or [Trawl](https://github.com/germondai/trawl) | Gets minnano-av.com past a Cloudflare challenge | No |
| r18.dev dump | Release catalog, actor filmographies (imported locally) | No |
| FFmpeg / MediaInfo | Media probing, trickplay, clip previews, VR merge (bundled in the Docker image) | Bundled |

For the minimum and tested version of each service, see [Supported versions](docs/configuration.md#supported-versions).

## Getting started

### Docker Compose

Create a `docker-compose.yml`:

```yaml
services:
  javbuddy:
    image: ghcr.io/javbuddy/javbuddy:latest
    user: "${PUID:-1000}:${PGID:-1000}"   # run as the owner of the folders below and of your library
    ports:
      # Javbuddy has no login, and Docker's published ports usually bypass the host's firewall. Behind a proxy that
      # runs directly on this host, use "127.0.0.1:8080:8080", so other machines can't reach Javbuddy directly. For a
      # proxy in a container, remove "ports" and put both on one Docker network.
      - "8080:8080"
    environment:
      LocalLibrary__RootPaths__0: /media
    volumes:
      - ./data:/data        # SQLite database, r18.dev dump, backups + key ring — needs reliable file locking (not NFS)
      - ./cache:/cache      # Regenerable image cache — fast disk, safe to lose
      - ./objects:/objects  # Actor photos, cropped covers and trickplay — bulk storage, NFS is fine
      - /path/to/your/library:/media
    restart: unless-stopped
    stop_grace_period: 35s   # Javbuddy takes up to 30 s to shut down; Docker would kill it after 10
```

Create the three folders yourself first, as the user that should own them; if Docker creates a missing bind-mount folder it is owned by root and Javbuddy can't write to it. Then start it:

```bash
mkdir -p data cache objects
docker compose up -d
```

`PUID` and `PGID` are the numeric user and group the container runs as (default `1000:1000`). Set them to the owner of your media library and of the folders you just created, which is usually you: `id -u` and `id -g` print them. Put `PUID=…` and `PGID=…` in a `.env` file next to the compose file, or export them before `docker compose up`. If you leave `user:` out (named volumes, Kubernetes), the image runs as its default user, UID `1654`.

`:latest` is the published release with the highest version. To pin a version, use `:X.Y.Z` (or `:X.Y` for the newest patch of a minor); `:edge` is the unreleased `main` build, for testing only, and it may carry database migrations that no release has yet. `:sha-<short>` pins one `main` build.

Open <http://localhost:8080>. Javbuddy needs javinizer-go, and Prowlarr and qBittorrent for downloads. **[docs/getting-started.md](docs/getting-started.md)** walks through deploying them and the first run end to end.

Javbuddy stores its data in a SQLite file under `/data` by default. To use PostgreSQL 18 or later instead (PgBouncer in transaction mode works), set `Database__Provider=Postgres` and `ConnectionStrings__Default`; see [PostgreSQL](docs/configuration.md#postgresql).

Integrations can be configured in the UI or through environment variables (which then lock the UI field). Every setting, the path-mapping options for when Javbuddy, javinizer-go and qBittorrent see your files under different paths, and a Kubernetes example are in **[docs/configuration.md](docs/configuration.md)**.

### First run

The short version (see [Getting started](docs/getting-started.md) for the full walkthrough):

1. **Settings → Connections** (`/settings/connections`): enter javinizer-go, and optionally Prowlarr, qBittorrent and Jellyfin, then test each connection.
2. **Settings → Metadata** (`/settings/metadata`): check your library folders and enable the optional metadata sources (r18.dev, minnano-av.com). If a source is blocked by Cloudflare, add a FlareSolverr or Trawl address under **Settings → Connections**; the source then uses it on a challenge.
3. Bring in your collection with **Movies → Library Import** (`/add/import`), or start a wanted list with **Movies → Add New** (`/add/new`).
4. **System → Tasks** (`/system/tasks`): review the schedules and run the first library rescan / image cache / r18.dev import now instead of waiting.

### Running from source

Clone the repository (`git clone https://github.com/javbuddy/javbuddy.git`). Requires the .NET 11 SDK, plus `ffmpeg` and `ffprobe` on the `PATH` (or `Ffmpeg__Path` / `Ffmpeg__ProbePath`) for trickplay, previews and VR merge. The `ffmpeg` build needs the `libwebp` and `libsvtav1` encoders (`ffmpeg -encoders` lists them); most distribution and Homebrew builds include both.

```bash
dotnet run --project Javbuddy
```

## API

Javbuddy has a JSON API for scripts and other tools, under `/api/v1`. It's off by default. To turn it on, set an API key in the `Api__Key` environment variable and restart. Callers then send the key in the `X-Api-Key` header (or as `Authorization: Bearer <key>`). The interactive reference, with every route and a "Try it" panel, is at `/api/docs`, linked from **System > Status**. See the [configuration reference](docs/configuration.md#public-api) for the details and for rotating the key.

Javbuddy also has an MCP server at `/mcp`, so an AI assistant such as Claude Code can search the library and make everyday changes. Give it its own key in `Mcp__Key` (it also runs with only that set): `/mcp` then accepts only that key and the JSON API refuses it. Without `Mcp__Key`, `/mcp` takes `Api__Key`, which also opens the whole JSON API, including deleting a movie's folder, so an assistant that can run shell commands isn't held back by `Mcp__AllowDestructive=false`. Its tools delete no movie's files in your media library, though a task it runs still does its usual tidying, such as removing old automatic backups. What they change can only reach `.nfo` files if you let Javbuddy write those by itself (**Resolve .nfo drift automatically**, off by default), apart from sorting a download, which writes the movie's `.nfo` with its files. Deleting or merging movies, actors and tags, ignoring tags, deleting an actor's photos and albums, grabbing releases, sorting downloads into your library and removing downloads are off unless you set `Mcp__AllowDestructive=true`. Sorting moves the downloaded files, may rewrite the `.nfo` of a movie you already have, and deletes the download afterwards if your settings say so. What you watched is only told to the assistant, and so to its provider, if you set `Mcp__AllowWatchHistory=true`. See [MCP server](docs/configuration.md#mcp-server) for connecting Claude Code, VS Code or another client, and [MCP tools](docs/mcp-tools.md) for what you can ask; **System > Status** shows the address to give it.

[Javbuddy Companion](https://github.com/javbuddy/javbuddy-companion) is a Chrome extension built on this API. It marks release codes on the web pages you browse with their status in your library (got, wanted, downloading) and lets you add a code to the wanted list from the page.

## Tech stack

- .NET 11 Blazor Server (interactive server rendering over SignalR)
- EF Core with SQLite (default) or PostgreSQL 18+
- FFmpeg and MediaInfo for media work; WebGL for the VR viewer
- Docker image with FFmpeg bundled

## Documentation

- [Getting started](docs/getting-started.md) — deploy javinizer-go, Prowlarr and qBittorrent, folder permissions, and the first run end to end
- [Library guide](docs/library-guide.md) — folder layout, importing an existing collection, Torrent sort, path mappings
- [Configuration reference](docs/configuration.md) — every setting, storage tiers, Compose and Kubernetes examples
- [MCP tools](docs/mcp-tools.md) — what an AI assistant can do with your library: examples and every tool
- [Reverse proxy](docs/reverse-proxy.md) — nginx, Caddy and Traefik, WebSockets, forwarded headers, and what an auth proxy must exempt
- [Operations](docs/operations.md) — resources, logs, health and metrics, data locations, uninstalling
- [Local library format](docs/local-library-format.md) — folder layout, `.nfo` dialects, `.actors/`
- [Jellyfin integration](docs/jellyfin-integration.md) — the "Open in Jellyfin" links
- [Compatibility and versioning](docs/compatibility.md) — what SemVer protects from 1.0 on (API, MCP, settings, addresses, files) and what it doesn't
- [Screenshots](docs/screenshots.md) — the main pages, shown with a fictional demo library
- [Credits & inspirations](docs/credits.md) — the projects and data sources Javbuddy builds on
- [Third-party notices](THIRD-PARTY-NOTICES.md) — licenses and source locations for FFmpeg, BusyBox and the other components in the Docker image

If something doesn't work:

- [Common errors](docs/getting-started.md#common-errors) — access denied, a read-only database, folders that aren't found
- [Folder permissions](docs/getting-started.md#folder-permissions) — check which user the container runs as, and fix the folders
- [When the services see different paths](docs/library-guide.md#when-the-services-see-different-paths) — Torrent sort finds no files
- [Reverse proxy troubleshooting](docs/reverse-proxy.md#troubleshooting) — "Attempting to reconnect", refused uploads, videos that stop
- [Restoring by hand when Javbuddy won't start](docs/getting-started.md#restoring-by-hand-when-javbuddy-wont-start) — after a failed upgrade or restore
- [Logs](docs/operations.md#logs) — where they are and how to see more

For contributors (see also [CONTRIBUTING](CONTRIBUTING.md) and the [security policy](SECURITY.md)):

- [Architecture](docs/architecture.md) — layering rules and why
- [Codebase map](docs/codebase-map.md) — where each page, service and test lives
- [Scenes, highlights and apexes](docs/scenes-and-apexes.md) — how they relate, tag propagation and actor assignment
- [Database workflow](docs/database-workflow.md) — EF Core migrations and the database roadmap
- [Feature workflow](docs/feature-workflow.md) — request → plan → implement → verify, and git hygiene
- [UI guidelines](docs/ui-guidelines.md) — the Sonarr-style patterns to follow
- Issues and backlog: [GitHub issues](https://github.com/javbuddy/javbuddy/issues)

## License

Javbuddy is released under the [MIT License](LICENSE). The Docker image also contains FFmpeg (LGPL-2.1+), BusyBox (GPL-2.0) and other third-party components under their own licenses; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md), which is also in the image at `/usr/share/licenses/javbuddy/`.

The studio logos in `Javbuddy/wwwroot/studio-logos/` are trademarks of their respective owners. They are included only to identify studios in the UI and are not covered by the MIT License. [Studio logos](THIRD-PARTY-NOTICES.md#studio-logos) lists where each one comes from and how an owner can have one removed.
