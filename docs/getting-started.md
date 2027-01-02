# Getting Started

This guide takes you from nothing to a working Javbuddy with metadata, downloads and your existing collection. For every setting, see the [configuration reference](configuration.md). For how to lay out and import a library, see the [library guide](library-guide.md).

## What you need

| Service | Needed for | Required |
|---|---|---|
| Docker with Compose | Running Javbuddy | Yes |
| [javinizer-go](https://github.com/javinizer/javinizer-go) | Movie metadata, cover images, and organizing finished downloads | Yes |
| [Prowlarr](https://prowlarr.com/) | Searching torrent indexers | Only for downloading |
| [qBittorrent](https://www.qbittorrent.org/) 5.2.0 or later | Downloading | Only for downloading |
| [Jellyfin](https://jellyfin.org/) | "Open in Jellyfin" links | No |

For the minimum and tested version of each service, see [Supported versions](configuration.md#supported-versions).

Javbuddy has no login of its own, so run it on a trusted network or behind an authenticating reverse proxy (see [Reverse proxy](reverse-proxy.md); it must be served at the root of a host, not a sub-path). To open it under a name of your own, such as `jav.example.com`, list that name in [`AllowedHosts`](configuration.md#host-names); IP addresses, `localhost` and names without a dot work without it. For logs, health checks, resources and where the data lives, see [Operations](operations.md).

You also need a folder for your library (even an empty one) and, if you download, a folder for finished downloads.

## 1. Plan your folders

Javbuddy, javinizer-go and qBittorrent all touch the same files. The simplest setup is to mount the same host folders at the **same path inside every container**:

| Host folder | Mounted at | Used by |
|---|---|---|
| `/srv/jav/library` | `/media` | Javbuddy (read/write), javinizer-go (read/write), Jellyfin (read-only) |
| `/srv/jav/downloads` | `/downloads` | qBittorrent (read/write), javinizer-go (read/write), Javbuddy (read/write, for merging VR parts) |

With identical paths everywhere you don't need any [path mappings](library-guide.md#when-the-services-see-different-paths). The examples below assume this layout. Adjust the host paths to yours.

## 2. Deploy the services

Javbuddy's [`docker-compose.yml`](../docker-compose.yml) runs Javbuddy only. Run the other services next to it. The compose file below is an example based on each project's own image. Check their documentation for current options.

```yaml
services:
  javbuddy:
    image: ghcr.io/javbuddy/javbuddy:latest
    user: "${PUID:-1000}:${PGID:-1000}"   # the owner of the folders below and of the library (see Folder permissions)
    ports:
      # Javbuddy has no login, and Docker's published ports usually bypass the host's firewall. Behind a proxy that
      # runs directly on this host, use "127.0.0.1:8080:8080", so other machines can't reach Javbuddy directly. For a
      # proxy in a container, remove "ports" and put both on one Docker network.
      - "8080:8080"
    environment:
      LocalLibrary__RootPaths__0: /media
    volumes:
      - ./javbuddy/data:/data
      - ./javbuddy/cache:/cache
      - ./javbuddy/objects:/objects
      - /srv/jav/library:/media
      - /srv/jav/downloads:/downloads
    restart: unless-stopped
    stop_grace_period: 35s   # Javbuddy takes up to 30 s to shut down; Docker would kill it after 10

  javinizer:
    image: ghcr.io/javinizer/javinizer-go:latest
    ports:
      - "8765:8765"
    volumes:
      - ./javinizer:/javinizer
      - /srv/jav/library:/media
      - /srv/jav/downloads:/downloads
    restart: unless-stopped

  qbittorrent:
    image: lscr.io/linuxserver/qbittorrent:latest
    ports:
      - "8081:8080"
    volumes:
      - ./qbittorrent:/config
      - /srv/jav/downloads:/downloads
    restart: unless-stopped

  prowlarr:
    image: lscr.io/linuxserver/prowlarr:latest
    ports:
      - "9696:9696"
    volumes:
      - ./prowlarr:/config
    restart: unless-stopped
```

Create Javbuddy's three folders first (`mkdir -p javbuddy/data javbuddy/cache javbuddy/objects`), as the user that should own them. `PUID` and `PGID` are the numeric user and group Javbuddy runs as (default `1000:1000`): set them to the owner of your library and of those folders, usually you (`id -u`, `id -g`), in a `.env` file next to the compose file. Then start it with `docker compose up -d`. Services in the same compose project reach each other by service name, e.g. `http://javinizer:8765`. From your browser, use the published ports (`http://localhost:8765`, …).

### javinizer-go

1. Open javinizer-go's web UI (`http://localhost:8765`) and create the admin login it asks for on first start.
2. Create an API token for Javbuddy with `javinizer token create`, run inside the javinizer-go container (`docker compose exec javinizer javinizer token create`). Keep the token for step 3 of this guide.

You don't need to edit javinizer-go's `config.yaml`. Javbuddy sets up what it needs, each with one click:

- **The sorting layout**, when you connect javinizer-go in [step 3](#3-first-run-in-javbuddy).
- **Access to your downloads**, the first time you [sort one](#4-get-your-first-movie). javinizer-go's Docker image may only open `/media` at first, so the scan of `/downloads` is refused, and Javbuddy offers to allow the folder.

#### javinizer-go settings

javinizer-go's default folder and file names don't fit Javbuddy: a movie sorted with them shows up without its video, metadata or artwork. **Set up sorting layout** creates a [profile](https://github.com/javinizer/javinizer-go/pull/741) named `javbuddy` in javinizer-go with names that do. javinizer-go's own settings stay as they are.

| Setting | In the profile | What goes wrong with the default |
|---|---|---|
| `folder_format` | `<ID>` | Javbuddy takes a movie's code from its folder name. It finds `ABCD-123` in the default name, but reads a longer code such as `ABCD-123-F` as `ABCD-123` there, so a library rescan adds that movie under the wrong code. |
| `subfolder_format` | none | The movie is nested in a second folder. Javbuddy reads only the outer one, so the movie shows up without a video, metadata or artwork. |
| `poster_format` | `poster.jpg` | Javbuddy only reads `poster.*` or `folder.*`, so it ignores the downloaded poster. |
| `fanart_format` | `fanart.jpg` | Javbuddy only reads `fanart.*`, so it ignores the downloaded fanart. |

The profile also sets the names of videos, trailers, screenshots, cast images and `.nfo` files, and turns `.nfo` files on. Those are javinizer-go's defaults, so that changing them there doesn't affect Torrent sort.

- **Torrent sort uses the profile while it exists.** Without it, javinizer-go's own settings apply. Delete the profile in javinizer-go to go back to them.
- **You can edit the profile** in javinizer-go's settings, for example to group movies by studio. Torrent sort warns when a planned sort doesn't fit, and **Fix this** resets only the settings that don't. Without a profile, it creates one with just those settings.
- **Sorts you start in javinizer-go itself** use the profile only if you pick it there.
- If you already changed javinizer-go's own settings to fit, you don't need the profile.

Movies already sorted into `ABCD-123/ABCD-123/` stay that way until you fix them by hand: move everything in the inner folder up into the outer one, rename `ABCD-123-poster.jpg` and `ABCD-123-fanart.jpg` to `poster.jpg` and `fanart.jpg`, then run **System → Tasks → Library Rescan**.

### qBittorrent

1. Open its web UI and log in; the linuxserver image prints a temporary password in its log on first start. Under **Options → Web UI → API Key**, generate an API key and keep it for the first run below. API keys need qBittorrent 5.2.0 or later.
2. Set the default save path to `/downloads`.
3. Optionally pick a category (e.g. `jav`) for Javbuddy to assign to the torrents it adds; you enter it in Javbuddy's connection settings below.

### Prowlarr

Open its web UI, add your indexers (**Indexers → Add Indexer**), and copy the API key from **Settings → General**.

## Health check and read-only root filesystem

The image has a health check that probes `/healthz/live`, so `docker ps` shows `healthy` or `unhealthy` and other services can wait with `depends_on: condition: service_healthy`. It allows a five-minute start period for a long startup restore or migration. The probe asks `http://127.0.0.1:8080` from inside the container, so if you change the listening port (`ASPNETCORE_HTTP_PORTS` or `ASPNETCORE_URLS`), override `healthcheck:` in your compose file to match.

To harden the container further, run it with a read-only root filesystem. Javbuddy's three folders are volumes, and its scratch space needs a writable `/tmp` (uploads, trickplay and still frames, ffmpeg temp files), which a `tmpfs` provides. Give it an explicit size; it lives in RAM:

```yaml
services:
  javbuddy:
    read_only: true
    tmpfs:
      - /tmp:size=1g
```

Even without `read_only`, Javbuddy can't change its own program files: `/app` in the image belongs to root and is read-only for the container's user. Javbuddy refuses to start when one of its storage paths ends up in there, for example a relative one; see [Container](configuration.md#container).

SQLite's temporary files (the copy `VACUUM` builds, as large as the database) go to `/data/tmp` (`SQLITE_TMPDIR`), on the `/data` volume rather than in RAM. Javbuddy creates that folder at start and removes stale temp leftovers from earlier runs; the daily Library Maintenance task removes those that were too recent at the start once they're a week old.

## Folder permissions

The Javbuddy container does not run as root. The quick-start compose files set `user: "${PUID:-1000}:${PGID:-1000}"`, so it runs as the `PUID:PGID` you choose (default `1000:1000`; the image needs no matching entry in `/etc/passwd`). Without a `user:` setting it runs as the image's default unprivileged user, UID `1654`. Either way, every host folder you mount must be accessible to that user. Folders that aren't produce access errors, even though the same path works fine for you on the host.

| Mount | What Javbuddy needs |
|---|---|
| `/data`, `/cache`, `/objects` | Read and write. With a named volume and no `user:` setting they start as empty folders owned by UID `1654`. A bind mount (`./javbuddy/data:/data`) uses the *host* folder's ownership instead, so create it as the `PUID:PGID` user. |
| `/media` (library) | Read to scan and play. Write to save NFO files, covers and extra images, or to delete and clean up movies. Don't mount it `:ro` unless you accept the warning below. |
| `/downloads` | Read and write, for merging VR parts. |

> **Warning: `:ro` on the library breaks several features.** A read-only `/media` still lets Javbuddy browse and play, but these fail with a permission error:
>
> - resolving NFO drift (writing the NFO back),
> - VR merge,
> - deleting movies,
> - adding extrafanart images to a movie.
>
> Mount the library read/write if you use any of them. Jellyfin is the one service in this setup that is fine with `:ro`.

If Docker creates a missing bind-mount folder for you, it is owned by root and the app user can't write to it. Create the folders yourself first (`mkdir -p javbuddy/data javbuddy/cache javbuddy/objects`) as the user whose `PUID:PGID` the container runs as. Folders you create are owned by you, which works with the default `user:` only if your IDs are `1000:1000`; otherwise set `PUID` and `PGID` to yours. Without `user:`, the container runs as UID `1654`, which can't write to folders you created.

### Check who the container runs as

Run the `docker compose` commands in this guide from the folder of your compose file.

```bash
docker compose exec javbuddy id          # uid=1000 gid=1000 ... (your PUID:PGID; 1654 without user:)
docker inspect "$(docker compose ps -aq javbuddy)" --format '{{.Config.User}}'
```

### Check the host folder and the mount

```bash
ls -ldn /srv/jav/library                  # numeric owner, group and mode of the folder
ls -ln /srv/jav/library | head            # and of what's inside it
docker compose exec javbuddy ls -ld /media        # the same folder as the container sees it
docker compose exec javbuddy touch /media/.write-test && docker compose exec javbuddy rm /media/.write-test
```

If `/media` is empty or missing inside the container, the mount itself is wrong (check the `volumes:` line and the host path). If it is there but the `touch` fails, it is a permission problem.

### Fix it

Pick one. Don't use `chmod 777`, which lets every user and process on the host change your library.

- **Give the folder to the container user.** Simplest when only Javbuddy writes to the folder. Use your `PUID:PGID` (the example assumes the default `1000:1000`; use `1654:1654` if you removed `user:`).

  ```bash
  sudo chown -R 1000:1000 /srv/jav/library javbuddy/data javbuddy/cache javbuddy/objects
  ```

- **Share a group** when other services (javinizer-go, qBittorrent, Jellyfin) or you also use the library. Give the folder to a shared group, make it group-writable, and run the containers with that group:

  ```bash
  sudo groupadd -g 2000 media          # pick an unused GID
  sudo chgrp -R media /srv/jav/library
  sudo chmod -R g+rwX /srv/jav/library
  sudo find /srv/jav/library -type d -exec chmod g+s {} +   # new files inherit the group
  ```

  ```yaml
  services:
    javbuddy:
      group_add:
        - "2000"
  ```

  Javbuddy creates files with a umask of `022` by default, so new `.nfo` files, extra images, generated posters and moved folders come out `0644`/`0755`: the shared group can read them but not rewrite or delete them. Set `UMASK=002` on the Javbuddy container to create them group-writable (`0664`/`0775`):

  ```yaml
  services:
    javbuddy:
      group_add:
        - "2000"
      environment:
        UMASK: "002"
  ```

- **Run as the folder owner.** This is what `PUID` and `PGID` are for: find your IDs with `id -u` and `id -g` and set them in `.env` (or replace the `user:` line). Also `chown` the `data`, `cache` and `objects` folders to that user. With the shared-group recipe above, keep `user:` and add `group_add`.

- **SELinux hosts** (Fedora, RHEL): ownership can be fine and access still denied. Add `:z` to the bind mount (`/srv/jav/library:/media:z`) so the container may use the folder. Use `:Z` only for folders no other container shares.

### Common errors

| Error | Likely cause |
|---|---|
| `UnauthorizedAccessException: Access to the path '/media/...' is denied` or `Permission denied` when saving an NFO, image or moving a movie | The library is read-only for the container user, or mounted `:ro`. |
| Library Import or the rescan finds no folders, or a library folder shows as missing | The container user can't read the folder (no read or execute bit on a parent folder), or the mount path is wrong. |
| `SQLite Error 14: 'unable to open database file'` or `attempt to write a readonly database` at startup | `/data` isn't writable by the container user (often a root-owned bind mount). |
| The app can't write `dataprotection-keys`, or forms on pages left open are refused after every restart | The same: `/data` is not writable. |
| `Javbuddy can't store its files in its own program folder '/app'` at startup | A storage path is relative, empty or under `/app`. The message names the setting: remove it, or set an absolute path on a mounted volume. |
| It worked as root or in a test, but not in the container | The path is accessible to you but not to the container's user (`PUID:PGID`, or UID `1654` without `user:`). Compare `ls -ldn` on the host with `docker compose exec javbuddy id`. |

## 3. First run in Javbuddy

Open <http://localhost:8080>.

1. **Settings → Connections** (`/settings/connections`). Enter each service and press its test button:
   - **javinizer-go**: URL `http://javinizer:8765` and the API token from above. This is required. When the test succeeds, press **Set up sorting layout** (see [javinizer-go settings](#javinizer-go-settings)).
   - **Prowlarr**: URL `http://prowlarr:9696` and its API key.
   - **qBittorrent**: URL `http://qbittorrent:8080` (the port *inside* the compose network), the API key from above, and optionally the category.
   - **Jellyfin** (optional): URL and an API key from Jellyfin's **Dashboard → Advanced → API Keys**. See the [Jellyfin guide](jellyfin-integration.md).
   - **Destination aliases**: named folders that Torrent sort can move finished downloads into. They can only be set through environment variables on Javbuddy, e.g. `Javinizer__DestinationAliases__0__Name: jav` and `Javinizer__DestinationAliases__0__Path: /media/jav`. The path is as *javinizer-go* sees it, and should be inside one of your library roots.

   Anything you set through an environment variable locks that field in the UI, field by field: you can, for example, keep an API key in `Prowlarr__ApiKey` and enter the URL in the UI. Anything you leave unset is configured in the UI. See [Precedence](configuration.md#precedence--behavior).
2. **Settings → Metadata** (`/settings/metadata`): check that your library folder is listed, and enable the optional metadata sources (r18.dev, minnano-av.com) if you want them.
3. Bring in what you already have with **Movies → Library Import** (`/add/import`), see the [library guide](library-guide.md#importing-an-existing-collection). Or start a wanted list with **Movies → Add New** (`/add/new`) by typing a release code.
4. **System → Tasks** (`/system/tasks`): review the schedules and run the first library rescan, image cache and r18.dev import now instead of waiting.
5. **System → Status** (`/system/status`) shows the health of every integration and your disk space. Check it if something doesn't connect.

## 4. Get your first movie

1. Add a movie by code with **Add New**. Javbuddy fetches its metadata through javinizer-go and tracks it as **Wanted**, or as **Got** if its files are already in your library.
2. Open it and search Prowlarr from the movie page. Sending a result to qBittorrent marks the movie **Downloading**.
3. When the download finishes, open it in **Activity** and use **Sort**. [Torrent sort](library-guide.md#sorting-a-finished-download) looks the movie up, shows the resulting folder and moves the files into your library. The first time, press **Allow and try again** when javinizer-go isn't allowed to open your downloads folder. The movie becomes **Got**.

## Upgrading

```bash
docker compose pull && docker compose up -d
```

The image tag decides what `pull` fetches:

- `:latest` (the default in the examples) is the published release with the highest version; a later patch for an older version doesn't move it back. Pin `:X.Y.Z` (or `:X.Y`) to stay on a version until you choose to move.
- `:edge` is built from every merge to `main`, before any release or changelog entry exists, and may include database migrations a release later reworks. **System > Status** shows the commit it was built from after the version. Use it only to test unreleased changes, never on a library you can't restore.
- Versions before the `:edge` channel existed published `:latest` from `main`; it now moves only on releases.

Javbuddy keeps its database in `/data`, so keep that volume (back it up). Your library itself lives outside the container.

Before you upgrade:

1. **Read the [CHANGELOG](../CHANGELOG.md)** for every version between yours and the new one, especially the entries marked **Breaking:**, which say what you have to change yourself (a moved address, a renamed setting).
2. **Make a backup** on **System → Backups** (*Backup Now*) and download it, or check that a recent automatic one is listed. Javbuddy also backs up the database by itself just before it upgrades it (below), but that copy lives in the same `/data` volume; a downloaded backup survives losing the volume.

Upgrades only go forward:

- On its first start, a new version **migrates the database** to its schema. This is one-way: there is no downgrade.
- You can upgrade from any earlier version straight to the latest; there's no need to step through the versions in between.
- **Before migrating, it backs the database up.** When the new version has migrations to apply to your existing database, it first writes a *pre-upgrade* backup: `javbuddy-pre-upgrade-<date>-<time>.zip` in `/data/backups` (or `Backup__Path`), listed as **Pre-upgrade** on System → Backups. This happens even with `Backup__Enabled=false`, and only when there is something to migrate (not on a fresh install, nor on a restart without an upgrade). If an upgrade fails and Javbuddy starts again, it keeps the backup it already made, unless the database has changed since. Like pre-restore backups, retention never deletes them; delete old ones yourself once the upgrade has proven fine. On SQLite it holds the database as the previous version left it, so the previous version can restore it; on PostgreSQL it is stored at the new version's schema, so it can only be restored by the new version or a later one (to go back to an older version there, use a backup that version made).
- **If that backup fails, the upgrade doesn't happen.** Javbuddy then refuses to start, leaves the database exactly as it was, and logs `backing it up first failed, so the database was left as it was and nothing was migrated` with the cause (usually a full disk or a backup folder it can't write to). Fix the cause and start again, or go back to the version you ran before: it still works on the untouched database.
- **If the upgrade is interrupted** (a power cut, a container killed), start Javbuddy again: it continues where it stopped. On SQLite it first makes sure no other Javbuddy is still upgrading the database, which takes a few seconds and is logged (it waits while any other program has the database open, so close a database browser); the empty file `Javbuddy.db.migrating` next to the database belongs to that check. If the log then says `Upgrading the database failed` at every start, the upgrade was interrupted at a point it can't continue from: [restore by hand](#restoring-by-hand-when-javbuddy-wont-start) the pre-upgrade backup made before the first attempt, the oldest one from this upgrade. If the database had just been restored from an older backup, there is no such pre-upgrade backup, and the log names the ones to use instead: the backup you restored, and the pre-restore backup.
- **Downgrading isn't supported.** An older version refuses to start on a database a newer one has migrated, and its log says so: `The database was made by a newer version of Javbuddy than this one`. This also happens when you roll the image tag back after an upgrade, or when you ran `:edge` (or a newer release's `:latest`) and then pinned an older tag. Version 0.16.1 and earlier don't have this check: they start on the newer database anyway, and can then fail or write incomplete data, so don't start one of them on that database: [restore by hand](#restoring-by-hand-when-javbuddy-wont-start) first.
- **Your backup is your rollback.** To go back to an older version, restore a backup made by that version (or an older one). A backup made by a newer version can't be restored into an older one.

### Restoring a backup over 4 GB on another server

*Import* on System → Backups takes backups up to 4 GB, counting both the zip and the database in it; the zip is often much smaller than its database. The limit is only for imports: *Restore* takes a listed backup of any size. To bring a larger one to a new server, for example when you move:

1. Download it on the old server (*Export*), or copy it from `/data/backups` there.
2. Copy it into `/data/backups` (or `Backup__Path`) on the new server, readable by the user Javbuddy runs as. The name must start with `javbuddy-manual-` and end in `.zip`, like `javbuddy-manual-20261101-040000.zip`. Rename an automatic backup (`javbuddy-auto-…`), or Javbuddy deletes it once it is older than the retention period.
3. Reload **System → Backups**, select the backup, *Restore* it and restart.

A restore needs free space for the unpacked database twice, or for it and a copy of the current one if that is larger, and a little more for the pre-restore backup. If the disk has too little, Javbuddy says how much it needs where, and changes nothing.

If a restore fails at the start, the log says why, the current database stays, and Javbuddy tries again at the next start. It keeps the pre-restore backup it already made, unless the database has changed since. *Cancel restore* on **System → Backups** stops that.

### Restoring by hand when Javbuddy won't start

When Javbuddy refuses to start, *Restore* on System → Backups isn't reachable. Backups are zip files in `/data/backups` (or `Backup__Path`), each holding the database as `Javbuddy.db` and a `backup.json` that names the version that made it (`AppVersion`).

**SQLite (the default):**

1. Stop Javbuddy: `docker compose stop javbuddy`.
2. Move the current `Javbuddy.db` in `/data` aside (keep it until the restore works), and delete `Javbuddy.db-wal` and `Javbuddy.db-shm` next to it, if they exist.
3. Unzip `Javbuddy.db` from the backup into `/data`.
4. In the backup folder, delete the folder `.restore-pending` if there is one, or Javbuddy applies that staged restore at the start. Also delete the file `.last-restore.json` if it is there, a note about an earlier restore that no longer fits.
5. Start the version you want to run (it must be the version that made the backup, or a newer one): `docker compose up -d`. It migrates an older backup up to its schema.

If the log says `Could not put the database back after a failed restore`, you don't need a backup: a restore was interrupted, and your database is still in `/data` as `Javbuddy.db.replaced`. Fix the cause the log names and start again, or stop Javbuddy, rename `Javbuddy.db.replaced-wal` (if it exists) to `Javbuddy.db-wal` and then `Javbuddy.db.replaced` to `Javbuddy.db`.

**PostgreSQL:** stop Javbuddy, then drop and recreate its database (keep a dump of the old one until the restore works). Start the version you want to run; it creates the schema in the empty database. Then select the backup on **System → Backups** (the backup folder is still listed; use *Import* for a downloaded copy, or [copy it there](#restoring-a-backup-over-4-gb-on-another-server) if it is over 4 GB), *Restore* it and restart.
