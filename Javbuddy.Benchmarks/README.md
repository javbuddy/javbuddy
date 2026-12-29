# Javbuddy.Benchmarks

A console harness that times Javbuddy's real service queries (the movie grid, search, movie and actor detail, actor photos, tags, the clip walls and their filter options, discovery, the torrent queue, statistics), a few writes, a concurrent mixed load, and backup/restore against one database, SQLite or PostgreSQL. It isn't part of CI. Run it by hand when a change could affect query performance, or to compare the providers.

## Running

Always use a Release build:

```bash
# SQLite: create and fill a fresh file (on a real disk, see below)
mkdir -p ~/bench
dotnet run -c Release --project Javbuddy.Benchmarks -- --provider sqlite --connection "Data Source=$HOME/bench/bench.db" --seed

# PostgreSQL: create and fill an empty database (create it first: CREATE DATABASE jb_bench;)
dotnet run -c Release --project Javbuddy.Benchmarks -- --provider postgres \
  --connection "Host=localhost;Database=jb_bench;Username=postgres;Password=..." --seed

# The same database again, through PgBouncer in transaction mode
dotnet run -c Release --project Javbuddy.Benchmarks -- --provider postgres \
  --connection "Host=localhost;Port=6432;Database=jb_bench;Username=postgres;Password=...;No Reset On Close=true" \
  --label pgbouncer
```

Put the SQLite file on the same kind of disk the app's database would live on, not on a tmpfs such as `/tmp` on many Linux systems: there SQLite's disk syncs cost nothing, and its writes and backup look much faster than they are. The backup phase writes a full-size temporary copy of the database under `TMPDIR`, so set `TMPDIR` to a real disk with room for it too.

Never point it at a database you care about. As a safety net it stops before writing anything when `--seed` meets a database that already has tables, or when a run without `--seed` meets one the harness didn't fill (it looks for its own first actor). After `--restore-from` with a backup of another library, create a new database and seed it before the next run. `--seed` writes about 1.6 million rows at `--scale 1`, the write scenarios change data, and `--restore-from` replaces the whole database.

## Options

| Option | Default | Meaning |
|---|---|---|
| `--provider` | `sqlite` | `sqlite` or `postgres` |
| `--connection` | (required) | Connection string for the database to measure |
| `--seed` | off | Migrate the empty database, fill it with a synthetic library, then optimize/analyze it. Without it, the database is used as it is, and must have been seeded by this version of the harness. |
| `--scale` | `1` | Library size for `--seed`. `1` is 30,000 movies, 8,000 actors and 2,000 tags, plus everything that hangs off them (see [The seeded library](#the-seeded-library)). The data is deterministic (fixed random seed). |
| `--profile` | `typical` | How much of the seeded library has clips: `typical` (a quarter of the local movies have scenes, a tenth highlights) or `clip-heavy` (85% and half). Use `clip-heavy` when a change touches the clip walls, their filter options or clip statistics. |
| `--iterations` | `30` | Timed runs per scenario (a heavy write runs three times at most) |
| `--warmup` | `3` | Untimed runs per scenario before timing starts (a heavy write always gets one) |
| `--concurrency` | `16` | Parallel workers in the mixed-load phase |
| `--seconds` | `15` | How long each of the mixed load's two phases runs: all reads, then all writes |
| `--only` | all | Run only the scenarios whose name matches this regular expression |
| `--scenarios-only` | off | Skip the mixed load, the backup and `--restore-from` |
| `--no-backup` | off | Skip the backup and `--restore-from` |
| `--sql` | none | Append the SQL each scenario runs to this file, to look at its query plans |
| `--label` | the provider | Heading for the results |
| `--output` | `benchmark-results.md` | Markdown file the results are appended to |
| `--restore-from` | none | Postgres only: also time restoring this SQLite backup file into the database, replacing its contents |

Every run starts by optimizing (SQLite) or vacuuming and analyzing (Postgres) the database, so the rows an earlier run's writes left dead don't slow the next one down.

That isn't enough to compare several runs on PostgreSQL. The mixed load changes movies hundreds of thousands of times, and a vacuum frees the space of the old rows without shrinking the table: after three runs at 30,000 movies, 81% of the `Movies` table was empty, and scenarios that read the whole table took up to about twice as long as in the first run (sorting the grid by plays, the Statistics overview). Seed a database once, keep it as a template, and give every run a fresh copy:

```sql
-- once: CREATE DATABASE jb_seed; then run the harness on it with --seed --only '^$' --scenarios-only
DROP DATABASE IF EXISTS jb_bench;
CREATE DATABASE jb_bench TEMPLATE jb_seed;
```

SQLite didn't show this: its times stayed about the same over three runs on one file.

## The seeded library

The library is made up: every name, code, title and URL is generated, and nothing in it comes from a real library. It is shaped like a library that has grown for a while, because an even spread hides the cases that get slow:

- **A long tail everywhere.** A few actors are in hundreds of movies and most in a handful; one tag is on half the movies, the next on a third, and most tags on a few dozen; studios and code prefixes are spread the same way. Most movies have one actor, a few have none, a few have a dozen.
- **Wide movie rows.** Local movies carry a description, original title, encoding settings and an .nfo baseline, about 4 to 5 KB a row, so a query that loads whole movies costs what it costs in use.
- **Other code shapes.** One code in ten is not `LABEL-123`: dated codes, an underscore, leading digits, a site name.
- **Different files.** 1080p, 4K, 720p and VR at 4K and 8K, in three containers and three codecs, under three library roots; a few movies have a second version.
- **Actors as they get entered.** Aliases from none to a dozen, stage names several actors share, an alias that is another actor's name, and a few actors entered twice under another romanization.
- **Few, large photo galleries.** One actor in 80 has photos, from dozens to a couple of thousand, mostly in albums.
- **The image cache.** Poster and fanart for every local movie plus its stills, which are most of the table; one movie in 300 has 150 stills.
- **Clips where there are any.** A movie with scenes has several; one movie in a thousand has 40 highlights and about 75 apexes, with tags and actors of their own. How many movies have clips at all is the `--profile`.
- **State a used install has.** .nfo drift states, a torrent history with a few downloads still in the client and some packs, discovery candidates nobody has gone through, ten playbacks per local movie over two years (some of movies that have since been deleted), and a first import that brought in most of the library within three days.

Neither profile is a measurement of real libraries. They are two plausible shapes, there to make a slow query show; change a share in `BenchmarkSeeder.cs` when the case you care about is another one, and say so next to the numbers.

## What it reports

- With `--seed`: how long migrating the empty database and seeding took.
- p50, p95 and mean latency for each read and write scenario, and its round trips: the commands it sends plus its commits. On a networked database each one costs the network latency once more.
- The same for the heavy writes: edits that touch a large part of the library (renaming the most used tag, changing the names of the actor with the most aliases, a bulk edit of 500 movies). They take seconds, so they run three times at most and are not part of the mixed load.
- How long small saves take while the most used tag is being renamed (`--only Blocking`): the slowest one is how long that rename keeps the rest of the app waiting.
- The concurrent mixed load, first a mix of all the read scenarios, then a mix of the write scenarios: operations per second, p95 latency and errors.
- How long a backup snapshot takes (on Postgres, copying the database into the portable SQLite file a backup zip holds).
- With `--restore-from`: how long restoring that backup into Postgres takes. This is the same path as moving an existing SQLite library to Postgres.

## Results: SQLite and PostgreSQL, 2026-12-28

How it was measured (#657):

- App and harness code as of #622, default `typical` profile. Seeded with `--scale 0.33334` (10,000 movies, about 541,000 rows) and `--scale 1` (30,000 movies, about 1.6 million rows).
- One virtual machine with 16 shared vCPUs (AMD EPYC Genoa) and 32 GB of memory, with no other builds or tests running. The SQLite files and the Postgres data were on the same ext4 disk.
- PostgreSQL 18.7 (`postgres:18`) with its default settings in a Docker container, reached through its published port on localhost. PgBouncer was left out.
- Three runs per column, one at a time, 30 iterations per scenario (three for a heavy write), the order of the databases changed between rounds. Every Postgres run got a fresh copy of the seeded database (see [Options](#options)); the SQLite runs reused their file. Each cell is p50 / p95 in milliseconds, the median of the three runs.
- Between rounds, the typical scenario moved by 6% or less. Scenarios of a few milliseconds on Postgres varied more, some by 50% and up to twice, so don't read much into small differences there.
- "Trips" is round trips: two numbers are SQLite's and Postgres's, and a range is from 10,000 to 30,000 movies.

| Scenario | Trips | SQLite 10k | Postgres 10k | SQLite 30k | Postgres 30k |
|---|---:|---:|---:|---:|---:|
| Grid: first page, newest added | 2 | 1.9 / 2.2 | 8.0 / 10.6 | 1.9 / 3.1 | 8.9 / 15.2 |
| Grid: page 100, newest added | 2 | 3.0 / 4.1 | 19.2 / 26.1 | 3.3 / 3.7 | 13.7 / 18.3 |
| Grid: count + status counts | 4 | 1.1 / 1.4 | 8.0 / 10.3 | 1.8 / 2.5 | 10.4 / 15.2 |
| Grid: sort by title | 2 | 1.7 / 1.8 | 8.7 / 13.9 | 1.7 / 1.9 | 8.1 / 14.5 |
| Grid: sort by release (nullable) | 2 | 26.2 / 33.0 | 13.9 / 17.8 | 69.3 / 83.3 | 32.9 / 40.2 |
| Grid: text search "summer" | 2 | 3.6 / 4.7 | 29.1 / 37.2 | 2.2 / 2.9 | 12.6 / 14.4 |
| Grid: code prefix "SSIS" | 2 | 3.5 / 4.0 | 16.6 / 18.8 | 2.4 / 2.7 | 31.9 / 34.5 |
| Grid: actor filter | 2 | 2.2 / 2.5 | 8.7 / 9.8 | 1.6 / 1.8 | 8.6 / 11.8 |
| Grid: most used tag | 2 | 3.8 / 4.5 | 20.7 / 28.3 | 2.4 / 3.3 | 44.3 / 50.1 |
| Grid: largest studio | 2 | 3.4 / 4.3 | 10.3 / 14.7 | 2.2 / 2.8 | 7.6 / 10.3 |
| Grid: uncensored only | 2 | 3.3 / 3.6 | 9.6 / 15.3 | 2.1 / 2.8 | 8.4 / 10.8 |
| Grid: text search, Japanese | 2 | 7.9 / 9.2 | 28.4 / 31.7 | 8.5 / 10.3 | 10.6 / 14.1 |
| Grid: sort by plays | 2 | 14.2 / 17.6 | 35.3 / 47.1 | 61.9 / 77.5 | 93.8 / 105.8 |
| Grid: sort by watch time | 2 | 13.7 / 16.6 | 29.4 / 40.5 | 57.0 / 64.2 | 79.8 / 93.6 |
| Grid: sort by scenes | 2 | 6.5 / 8.1 | 18.2 / 21.8 | 13.9 / 16.1 | 47.3 / 52.9 |
| Missing page: first window | 2 | 2.3 / 2.8 | 2.9 / 4.2 | 11.1 / 13.5 | 6.2 / 9.1 |
| Grid: library options (facets) | 21 | 219.4 / 239.8 | 136.0 / 152.5 | 681.6 / 768.1 | 402.8 / 458.7 |
| Grid: library options (facets), cached | 0 | 0.0 / 0.0 | 0.0 / 0.0 | 0.0 / 0.0 | 0.0 / 0.0 |
| Search box "sum" | 3 | 26.8 / 31.2 | 28.4 / 34.2 | 85.1 / 99.6 | 79.7 / 91.6 |
| Search box: code without its hyphen | 3 | 25.9 / 29.7 | 24.9 / 28.4 | 78.2 / 94.0 | 69.7 / 76.6 |
| Movie detail by code (case-insensitive) | 3 | 1.1 / 1.4 | 5.9 / 6.7 | 1.2 / 1.7 | 6.5 / 6.8 |
| Actor by route name (NOCASE) | 3, 4 | 0.5 / 0.6 | 9.0 / 11.5 | 0.5 / 0.6 | 20.5 / 25.6 |
| Actor search "name12" | 1 | 2.6 / 3.3 | 9.2 / 13.1 | 7.4 / 8.4 | 25.5 / 30.8 |
| Actor cards (all actors) | 2 | 77.9 / 91.4 | 45.1 / 60.4 | 271.2 / 307.7 | 143.8 / 170.6 |
| Actors API: first page of 100 | 3 | 8.4 / 12.5 | 14.2 / 28.8 | 20.5 / 27.8 | 54.5 / 72.1 |
| Actors API: search "name12", 100 | 4 | 6.0 / 8.5 | 15.6 / 21.3 | 10.8 / 14.5 | 30.9 / 37.1 |
| Actors page: facets + first window of 60 | 11 | 13.4 / 16.9 | 30.3 / 42.0 | 36.2 / 43.1 | 107.2 / 133.5 |
| Actors page: window at 2,000, sorted by movies | 3 | 9.5 / 13.1 | 14.0 / 19.4 | 25.8 / 34.5 | 35.1 / 51.6 |
| Actor merge dialog: candidates for a duplicate | 3 | 1.0 / 1.3 | 5.1 / 11.3 | 1.8 / 2.5 | 9.1 / 12.9 |
| Actor Photos page: every photo | 1 | 96.4 / 134.0 | 71.4 / 90.2 | 244.5 / 281.6 | 156.1 / 189.0 |
| Actor Photos page: the largest gallery | 1 | 5.3 / 14.7 | 5.4 / 10.9 | 5.2 / 12.3 | 6.2 / 13.0 |
| Tags list (with usage) | 2 | 4.3 / 6.4 | 8.5 / 13.0 | 13.1 / 16.8 | 24.0 / 38.7 |
| Tag tree (API) | 2 | 28.6 / 34.8 | 30.0 / 33.5 | 99.2 / 110.9 | 96.5 / 103.5 |
| Tag subtree ids | 1 | 0.1 / 0.2 | 0.7 / 0.8 | 0.1 / 0.2 | 0.6 / 0.8 |
| Scene wall first page | 22, 19 | 13.3 / 17.0 | 25.8 / 37.7 | 31.7 / 35.4 | 26.2 / 33.1 |
| Highlight wall first page | 22, 19 | 9.1 / 11.2 | 30.9 / 38.1 | 19.2 / 23.5 | 26.1 / 41.4 |
| Apex wall first page | 16, 13 | 8.1 / 11.2 | 22.6 / 30.4 | 16.2 / 18.7 | 19.9 / 25.8 |
| Scenes page: scene filter options | 10 | 153.7 / 171.8 | 126.2 / 145.4 | 544.3 / 621.3 | 378.0 / 421.6 |
| Scenes page: highlight filter options | 10 | 100.6 / 110.5 | 54.9 / 66.8 | 481.7 / 519.2 | 158.8 / 189.3 |
| Scenes page: apex filter options | 9 | 86.3 / 95.8 | 52.0 / 60.5 | 335.0 / 373.7 | 177.0 / 204.4 |
| Play all: every scene | 2 | 68.8 / 86.9 | 75.8 / 105.0 | 229.7 / 262.4 | 170.5 / 206.3 |
| Play all: every highlight | 4 | 80.8 / 106.3 | 116.7 / 164.6 | 268.5 / 326.7 | 321.1 / 385.8 |
| Play all: every apex | 5 | 40.7 / 54.2 | 66.4 / 85.0 | 152.1 / 182.1 | 196.6 / 230.8 |
| DeoVR: the scene list | 2 | 93.2 / 112.0 | 80.6 / 105.4 | 305.4 / 339.5 | 212.4 / 260.0 |
| Movie: cast | 3 | 0.5 / 0.5 | 2.6 / 3.5 | 0.5 / 0.6 | 2.3 / 3.9 |
| Movie: scenes, highlights, apexes | 18, 15 | 4.5 / 13.9 | 20.2 / 26.9 | 4.7 / 15.8 | 21.1 / 26.4 |
| Movie: missing highlight trickplay (40 highlights) | 3 | 1.0 / 1.1 | 3.4 / 4.5 | 0.9 / 1.0 | 3.8 / 4.8 |
| Scenes of 60 movies | 11, 8 | 13.0 / 18.0 | 23.8 / 34.5 | 13.3 / 17.9 | 31.6 / 37.4 |
| Highlights of 60 movies | 11, 8 | 13.9 / 17.5 | 27.2 / 33.6 | 17.3 / 21.1 | 27.5 / 41.9 |
| Actor page: first window of 60 | 5 | 2.5 / 3.4 | 8.6 / 15.9 | 4.1 / 5.3 | 10.6 / 13.0 |
| Actor page: whole filmography | 7, 8 | 12.4 / 29.7 | 271.9 / 306.6 | 27.9 / 41.7 | 782.6 / 831.7 |
| Cleanup: build the queue | 2 | 43.6 / 57.7 | 25.5 / 44.0 | 155.0 / 185.3 | 90.5 / 116.9 |
| Cleanup: broken B-frame count | 1 | 15.6 / 17.6 | 4.9 / 6.6 | 52.8 / 60.8 | 19.6 / 20.9 |
| Discover: every candidate | 2 | 51.7 / 70.8 | 65.0 / 87.0 | 175.1 / 206.1 | 193.9 / 241.1 |
| Discover: candidates by studio | 2 | 52.5 / 79.9 | 67.3 / 99.2 | 170.7 / 225.4 | 197.4 / 257.1 |
| Activity: torrents in the client | 1 | 0.7 / 1.1 | 1.5 / 2.1 | 1.8 / 3.8 | 2.9 / 4.9 |
| Statistics: overview | 21 | 149.3 / 175.0 | 65.3 / 85.3 | 466.4 / 512.9 | 229.6 / 256.6 |
| Statistics: library | 16 | 264.2 / 288.1 | 77.8 / 113.6 | 825.4 / 901.0 | 362.2 / 390.0 |
| Statistics: storage | 8 | 70.7 / 77.0 | 38.4 / 44.2 | 217.5 / 244.8 | 115.0 / 128.1 |
| Statistics: actors | 6 | 121.2 / 137.6 | 53.9 / 70.1 | 416.9 / 474.2 | 154.4 / 185.0 |
| Statistics: scenes | 11 | 100.3 / 124.7 | 206.7 / 246.0 | 341.7 / 372.2 | 582.7 / 663.7 |
| Statistics: watched | 59, 52 | 175.2 / 195.8 | 327.5 / 359.3 | 535.0 / 611.8 | 913.9 / 1,023.3 |
| Task: actor names for matching | 1 | 13.7 / 16.6 | 16.0 / 23.7 | 44.4 / 55.9 | 49.0 / 57.5 |
| Task: every movie's main file (trickplay) | 1 | 68.0 / 84.1 | 76.4 / 106.6 | 219.3 / 247.3 | 189.1 / 241.9 |
| Write: image cache pair upsert | 1 | 0.3 / 0.3 | 3.9 / 6.2 | 0.3 / 0.3 | 3.7 / 4.9 |
| Write: toggle favorite (tracked) | 2 | 1.2 / 1.4 | 7.5 / 9.4 | 1.2 / 1.4 | 7.0 / 9.9 |
| Write: add + delete tag | 2 | 0.8 / 0.9 | 9.1 / 15.0 | 0.9 / 0.9 | 8.5 / 11.2 |
| Heavy write: rename the most used tag, there and back | 9978–30128, 62–162 | 4,075.9 / 4,112.9 | 3,079.5 / 3,235.3 | 13,547.0 / 14,109.6 | 9,414.5 / 10,069.3 |
| Heavy write: add and remove an alias, actor with the most names | 53 | 877.2 / 894.1 | 574.5 / 595.9 | 2,705.8 / 2,712.3 | 2,268.2 / 2,343.5 |
| Mixed load: reads, ops/s / p95 ms |  | 120 / 467.2 | 122 / 507.6 | 46 / 1,521.3 | 44 / 1,512.3 |
| Mixed load: writes, ops/s / p95 ms |  | 1,276 / 55.1 | 1,882 / 14.0 | 1,294 / 54.8 | 1,725 / 15.4 |
| Backup snapshot, seconds |  | 0.7 | 24.7 | 2.1 | 70.4 |

What stands out:

- **Postgres takes longer for small queries and writes**, by a few milliseconds each: a movie by code takes about 6 ms against 1.
- **An actor's whole filmography is far slower on Postgres** for the busiest actor: 783 ms against 28 at 30,000 movies (#670).
- **Postgres is about twice as fast or more for most Statistics tabs** at 30,000 movies; SQLite is faster for the scenes and watched tabs.
- **Renaming the most used tag takes seconds** on both: there and back, so two renames, 13.5 on SQLite and 9.4 on Postgres at 30,000 movies (#669).
- **The backup snapshot** takes 70 seconds on Postgres at 30,000 movies and 2 on SQLite.

These numbers belong to this machine and this seeder. To judge a change, measure both versions in one session.

## Results: SQLite and PostgreSQL, 2026-12-22

These numbers were measured with the seeder as it was then: an even spread, narrow movie rows, about 610,000 rows. A run of the current harness reads more data per movie and has more scenarios, so its numbers are not comparable with the ones below; measure both versions of a change in one session instead.

How it was measured (#309):

- One virtual machine with 8 cores (AMD EPYC Genoa) and 15 GB of memory, nothing else running. The harness ran on the host; Postgres and PgBouncer ran in Docker containers on the same machine, reached over the Docker bridge (about 0.02 ms), so there is next to no network latency in these numbers. The SQLite files and the Postgres data were on the same real disk.
- PostgreSQL 18.7 (`postgres:18.7`, `en_US.utf8`) with its default settings: `shared_buffers` 128 MB, `work_mem` 4 MB, `random_page_cost` 4, `synchronous_commit` and `fsync` on. PgBouncer 1.26.2 in transaction mode, `default_pool_size` 20, with `No Reset On Close=true` in the connection string.
- Libraries seeded with `--scale 0.33334` (10,000 movies) and `--scale 1` (30,000 movies).
- Three runs per column, 30 iterations per scenario, the order of the databases changed between runs. Each cell is p50 / p95 in milliseconds, the median of the three runs. A difference of a millisecond or two, or below about 20%, is within the noise between runs.
- App code as of #410. "Trips" is round trips; two numbers are SQLite's and Postgres's.

| Scenario | Trips | SQLite 10k | Postgres 10k | PgBouncer 10k | SQLite 30k | Postgres 30k | PgBouncer 30k |
|---|---:|---:|---:|---:|---:|---:|---:|
| Grid: first page, newest added | 2 | 1.8 / 2.0 | 3.5 / 5.2 | 4.5 / 5.7 | 1.9 / 2.7 | 4.4 / 6.6 | 5.2 / 7.9 |
| Grid: page 100, newest added | 2 | 2.7 / 3.0 | 10.1 / 20.4 | 11.9 / 28.1 | 2.7 / 3.0 | 9.2 / 22.8 | 11.5 / 13.8 |
| Grid: count + status counts | 4 | 1.0 / 1.5 | 3.1 / 3.7 | 3.6 / 4.7 | 1.3 / 2.1 | 6.3 / 9.8 | 8.0 / 9.8 |
| Grid: sort by title (removed since) | 2 | 1.4 / 1.6 | 3.8 / 4.0 | 4.5 / 6.3 | 1.5 / 2.0 | 4.4 / 7.0 | 6.3 / 9.6 |
| Grid: sort by release (nullable) | 2 | 5.0 / 7.4 | 7.8 / 8.5 | 7.7 / 10.0 | 14.9 / 19.3 | 12.4 / 16.2 | 16.3 / 17.2 |
| Grid: text search "summer" | 2 | 2.8 / 3.7 | 16.2 / 19.9 | 18.0 / 24.5 | 3.0 / 3.9 | 5.9 / 6.3 | 8.0 / 9.9 |
| Grid: code prefix "SSIS" | 2 | 2.6 / 2.9 | 10.3 / 13.1 | 11.6 / 15.3 | 6.8 / 8.7 | 19.2 / 26.8 | 23.8 / 26.7 |
| Grid: actor filter | 2 | 5.5 / 8.3 | 2.8 / 3.6 | 3.9 / 4.3 | 17.1 / 23.9 | 3.3 / 5.1 | 4.2 / 5.6 |
| Grid: library options (facets) | 16 | 134.5 / 156.3 | 174.1 / 196.8 | 172.0 / 199.6 | 506.9 / 546.4 | 456.3 / 496.1 | 456.5 / 535.9 |
| Search box "sum" | 3 | 7.6 / 8.7 | 19.3 / 20.4 | 20.1 / 29.4 | 19.9 / 20.4 | 48.2 / 56.3 | 49.5 / 56.0 |
| Movie detail by code (case-insensitive) | 3 | 1.2 / 1.4 | 2.8 / 3.7 | 2.8 / 3.4 | 1.2 / 1.3 | 2.8 / 3.5 | 2.5 / 2.9 |
| Actor by route name (NOCASE) | 3, 4 | 0.5 / 0.6 | 2.9 / 3.9 | 3.0 / 4.0 | 0.4 / 0.4 | 4.2 / 6.4 | 4.2 / 6.4 |
| Actor search "name12" | 1 | 2.0 / 2.3 | 7.0 / 7.6 | 7.4 / 8.9 | 5.8 / 6.1 | 18.4 / 22.9 | 18.3 / 23.3 |
| Actor cards (all actors) | 2 | 58.1 / 65.5 | 29.3 / 39.7 | 32.0 / 39.5 | 220.4 / 244.3 | 95.7 / 114.2 | 93.3 / 112.5 |
| Actors API: first page of 100 | 3 | 7.3 / 12.1 | 8.8 / 16.2 | 10.6 / 14.5 | 17.4 / 22.7 | 17.2 / 26.6 | 18.7 / 27.3 |
| Actors API: search "name12", 100 | 4 | 5.2 / 6.7 | 12.8 / 14.9 | 12.3 / 14.9 | 9.4 / 10.9 | 21.9 / 27.1 | 22.8 / 24.8 |
| Actors page: facets + first window of 60 | 11 | 14.0 / 17.3 | 23.7 / 32.3 | 27.2 / 32.6 | 40.6 / 45.8 | 60.3 / 73.8 | 55.2 / 65.5 |
| Actors page: window at 2,000, sorted by movies | 3 | 10.4 / 12.5 | 13.7 / 17.2 | 15.8 / 19.5 | 26.2 / 29.5 | 32.2 / 43.3 | 33.8 / 43.2 |
| Tags list (with usage) | 2 | 4.5 / 4.8 | 7.0 / 7.9 | 7.6 / 10.4 | 14.7 / 17.1 | 19.8 / 29.5 | 19.0 / 25.9 |
| Tag subtree ids | 1 | 0.1 / 0.1 | 0.2 / 0.2 | 0.2 / 0.3 | 0.1 / 0.1 | 0.2 / 0.3 | 0.2 / 0.3 |
| Scene wall first page | 28, 31 | 25.3 / 29.2 | 23.3 / 29.6 | 23.9 / 34.4 | 63.3 / 68.1 | 30.3 / 37.0 | 28.1 / 35.9 |
| Highlight wall first page | 26, 28 | 24.4 / 27.7 | 21.9 / 29.4 | 21.8 / 26.2 | 55.7 / 62.7 | 22.4 / 28.9 | 24.7 / 31.8 |
| Movie: cast | 3 | 0.4 / 0.5 | 1.1 / 1.7 | 1.1 / 1.4 | 0.4 / 0.5 | 0.9 / 1.2 | 1.1 / 1.2 |
| Movie: scenes, highlights, apexes | 24, 27 | 17.9 / 21.4 | 14.7 / 23.7 | 15.9 / 18.6 | 45.8 / 49.4 | 14.2 / 22.2 | 14.5 / 18.2 |
| Movie: missing highlight trickplay (40 highlights) | 42 | 4.8 / 7.6 | 12.4 / 18.9 | 13.3 / 16.0 | 4.8 / 7.9 | 12.4 / 19.0 | 12.2 / 14.3 |
| Scenes of 60 movies | 11, 12 | 20.0 / 24.6 | 13.6 / 18.8 | 12.0 / 14.8 | 48.4 / 57.8 | 16.3 / 23.7 | 16.4 / 19.9 |
| Highlights of 60 movies | 11, 12 | 25.1 / 28.7 | 16.9 / 22.9 | 17.1 / 21.2 | 53.5 / 58.6 | 17.6 / 23.1 | 18.9 / 22.9 |
| Actor page: first window of 60 | 5 | 12.4 / 13.5 | 3.6 / 5.0 | 3.5 / 4.9 | 44.1 / 49.9 | 3.2 / 4.1 | 3.0 / 6.5 |
| Actor page: whole filmography | 7, 8 | 13.5 / 15.5 | 7.7 / 9.4 | 8.1 / 11.0 | 52.1 / 55.1 | 6.4 / 8.8 | 6.6 / 10.7 |
| Cleanup: build the queue | 2 | 347.5 / 370.6 | 344.9 / 374.5 | 348.8 / 396.4 | 3104.4 / 3209.9 | 3029.8 / 3197.4 | 3106.6 / 3327.7 |
| Statistics | 19 | 25.5 / 33.2 | 88.1 / 109.2 | 83.7 / 99.1 | 77.6 / 81.5 | 200.1 / 225.3 | 209.4 / 250.5 |
| Task: actor names for matching | 1 | 8.6 / 10.8 | 5.2 / 8.4 | 4.7 / 7.5 | 26.9 / 33.7 | 13.8 / 21.4 | 15.2 / 23.8 |
| Task: every movie's main file (trickplay) | 1 | 36.6 / 42.4 | 28.0 / 34.1 | 28.9 / 34.6 | 135.6 / 151.6 | 105.2 / 135.0 | 118.2 / 143.2 |
| Write: image cache pair upsert | 1 | 0.2 / 0.3 | 0.7 / 1.1 | 0.6 / 0.8 | 0.2 / 0.4 | 0.8 / 1.2 | 0.7 / 1.0 |
| Write: toggle favorite (tracked) | 2 | 1.1 / 1.2 | 3.1 / 4.6 | 2.1 / 3.4 | 1.2 / 1.5 | 1.8 / 2.8 | 2.9 / 3.4 |
| Write: add + delete tag | 2 | 0.9 / 1.0 | 2.3 / 5.9 | 1.6 / 2.2 | 0.9 / 1.0 | 1.9 / 2.5 | 1.7 / 3.0 |
| Mixed load: reads, ops/s / p95 ms |  | 123 / 797.1 | 151 / 337.3 | 151 / 345.3 | 19 / 4266.2 | 26 / 1202.4 | 24 / 1164.0 |
| Mixed load: writes, ops/s / p95 ms |  | 2,562 / 20.6 | 4,454 / 6.8 | 4,648 / 6.4 | 2,581 / 22.3 | 4,433 / 6.9 | 4,522 / 6.7 |
| Backup snapshot, seconds |  | 0.1 | 12.2 | 13.6 | 0.1 | 30.3 | 30.3 |

The mixed load at 30,000 movies was dominated by its cleanup-queue reads, which took about 3 seconds each on either provider.

### Changes since, 2026-12-23

The scenarios that changed with #429, #431, #436, #437, #438 and #440: before (the code of the table above) → after (as of #438), p50 / p95 in milliseconds unless the row says otherwise. Both versions were measured again in one session, on a machine with 8 cores and 15 GB of memory, with the same settings and library sizes, each on its own databases: three runs per column in changing order, median of the three. PgBouncer was left out, and Postgres was reached through Docker's published port on localhost, so compare before with after here, not with the table above.

| Scenario | Trips | SQLite 10k | Postgres 10k | SQLite 30k | Postgres 30k |
|---|---:|---:|---:|---:|---:|
| Grid: actor filter | 2 | 6.1 / 7.7 → 1.6 / 1.8 | 2.9 / 3.4 → 3.6 / 4.7 | 17.8 / 19.5 → 1.9 / 2.3 | 3.6 / 5.5 → 3.8 / 4.4 |
| Grid: library options (facets) | 16 | 142.8 / 169.0 → 116.4 / 130.5 | 173.7 / 198.8 → 88.2 / 116.2 | 489.2 / 547.5 → 362.2 / 415.9 | 433.6 / 468.6 → 191.9 / 214.0 |
| Scene wall first page | 28, 31 → 30 | 24.8 / 30.2 → 13.8 / 20.3 | 25.2 / 32.6 → 24.6 / 34.3 | 60.3 / 69.9 → 21.9 / 26.0 | 30.3 / 40.1 → 26.1 / 35.5 |
| Highlight wall first page | 26, 28 → 27, 26 | 24.2 / 28.9 → 11.9 / 14.3 | 24.2 / 31.3 → 22.9 / 31.2 | 51.1 / 60.7 → 16.9 / 20.6 | 23.6 / 27.9 → 22.4 / 26.0 |
| Movie: scenes, highlights, apexes | 24, 27 → 27 | 17.5 / 20.6 → 5.3 / 7.8 | 16.7 / 21.3 → 16.6 / 21.1 | 40.3 / 44.1 → 5.7 / 8.7 | 15.7 / 17.5 → 14.8 / 18.5 |
| Movie: missing highlight trickplay (40 highlights) | 42 → 3 | 4.7 / 7.5 → 0.8 / 1.0 | 15.5 / 20.6 → 1.7 / 2.1 | 4.4 / 7.1 → 0.9 / 1.2 | 14.9 / 21.4 → 1.5 / 1.7 |
| Scenes of 60 movies | 11, 12 → 14, 12 | 21.1 / 26.4 → 11.2 / 13.6 | 15.1 / 18.7 → 16.2 / 23.1 | 45.7 / 52.9 → 10.0 / 13.4 | 17.2 / 19.6 → 15.4 / 21.7 |
| Highlights of 60 movies | 11, 12 → 14, 12 | 25.5 / 30.9 → 15.7 / 18.6 | 17.8 / 24.0 → 17.5 / 24.8 | 47.3 / 52.7 → 17.0 / 21.0 | 19.2 / 25.2 → 17.6 / 23.1 |
| Actor page: first window of 60 | 5 | 13.1 / 15.0 → 1.1 / 1.4 | 3.8 / 5.8 → 3.8 / 4.5 | 41.6 / 46.2 → 1.2 / 1.4 | 3.5 / 6.0 → 3.5 / 4.4 |
| Cleanup: build the queue | 2 | 353.3 / 390.0 → 22.0 / 25.1 | 342.5 / 380.6 → 19.2 / 29.6 | 3002.8 / 3159.4 → 90.3 / 106.7 | 3045.4 / 3184.5 → 47.1 / 64.7 |
| Statistics | 19 | 31.3 / 36.2 → 18.5 / 21.8 | 87.3 / 96.5 → 36.0 / 52.5 | 80.2 / 89.2 → 68.6 / 80.0 | 200.3 / 223.8 → 100.9 / 116.4 |
| Mixed load: reads, ops/s / p95 ms |  | 122 / 813.6 → 180 / 406.1 | 154 / 325.1 → 327 / 146.3 | 19 / 4777.6 → 61 / 1048.8 | 25 / 1149.3 → 142 / 383.8 |
| Mixed load: writes, ops/s / p95 ms |  | 1,991 / 34.2 → 2,025 / 33.8 | 3,820 / 7.6 → 3,742 / 7.8 | 2,056 / 34.2 → 1,996 / 33.7 | 3,969 / 7.3 → 3,721 / 7.9 |
| Backup snapshot, seconds |  | 0.1 → 0.1 | 13.7 → 9.1 | 0.3 → 0.3 | 31.0 → 19.2 |

- The other scenarios stayed within the noise. A few looked more than 20% slower in the three runs (the Actors page, the actor cards and a movie by code on Postgres, the Actors page on SQLite at 10,000 movies); measured again with 100 to 200 iterations, with each version on both versions' databases, the difference was gone.
- Nothing here got clearly slower. Mixed writes and, on Postgres, the clip queries and the actor filter are unchanged within the noise. One case the harness doesn't have did get slower with #440: filtering on an actor who is in more than about 30% of the library, by up to about 20 ms on SQLite at 30,000 movies.
- The mixed load gained mostly from the cleanup queue, which no longer takes seconds.

Later the same day, before → after at 30,000 movies, p50 in ms, both versions run in turns on a shared, loaded machine:

- An actor's whole filmography is looked up through the cast index too: 49 → 3 on SQLite, unchanged on Postgres (9.7 → 9.4).
- The library options work out ages once per actor: 386 → 268 on SQLite, 259 → 227 on Postgres, where the difference is within the noise. The same query for the Highlights and Apexes filters takes about 8 ms longer on Postgres (about 22 → 30), which no longer runs it in parallel.
- Clips and their casts are read once per load instead of twice. Trips, SQLite and Postgres: a movie's clips 27 → 18 and 27 → 15, the scene wall 30 → 21 and 30 → 18, the highlight wall 27 → 21 and 26 → 18, the scenes or highlights of 60 movies 14 → 11 and 12 → 8. A movie's clips take 6.5 → 4.4 on SQLite and 25 → 18 on Postgres.

The sections on latency, queries per page and settings below were measured before these changes.

### What stands out

- **PgBouncer costs next to nothing** compared with a direct connection.
- **Postgres is slower at text matching** (text search, search box, actor search, code prefix). Its case-insensitive `citext` comparison costs more CPU per row than SQLite's `LIKE`, and `citext LIKE 'SSIS%'` can't use the index on the code, where SQLite searches a range of it. At 10,000 movies the text search also gets a poor plan: Postgres scans and sorts every movie instead of walking the date index.
- **Statistics** take 1.5–2 times as long on Postgres.
- **Many small queries add up on Postgres**: a query that takes 0.1 ms in SQLite, which runs inside the app, takes about 0.3 ms. It only shows where a page sends dozens.
- **SQLite slows down more as the library grows** where it reads many rows: the actor cards take about twice as long as on Postgres at 30,000 movies, and the Movies filter options somewhat longer. The actor page and the actor filter look up only the actor's movies.
- **Clips** are as fast on SQLite as on Postgres or faster, and no longer slow down much with the size of the library.
- **The backup snapshot** takes about 9 seconds at 10,000 movies and 19 at 30,000 on Postgres, because every row is inserted into the portable SQLite file through EF Core. SQLite copies its file in under a second.

### With network latency

The same Postgres 30k database with 0.75 ms added to every packet the Postgres container sends, two runs. Each round trip adds about 0.75–1 ms, so the time to expect on another network is roughly the time above plus trips × latency.

| Scenario | Trips | p50 ms | with 0.75 ms latency |
|---|---:|---:|---:|
| Grid: first page, newest added | 2 | 4.4 | 7.3 |
| Movie detail by code | 3 | 2.8 | 5.4 |
| Scene wall first page | 31 | 30.3 | 53 |
| Movie: scenes, highlights, apexes | 27 | 14.2 | 38 |
| Movie: missing highlight trickplay (40 highlights) | 42 | 12.4 | 47 |

### Queries per page

Commands (plus commits, on Postgres only) sent for one page load against the 30k library, counted in the running app with warm caches and images blocked. The query counts are the same on both providers. The prerender is the HTTP request; the interactive render follows over the Blazor circuit. Times are the prerender's p50 in milliseconds, from two runs.

| Page | Prerender | Interactive | SQLite | Postgres | Postgres, 0.75 ms latency |
|---|---:|---:|---:|---:|---:|
| Movies | 12 | 2 | 22–26 | 36 | 41–44 |
| Movie Detail, 3 scenes and 3 highlights | 64+3 | 23 | 104–111 | 64–69 | 99–103 |
| Movie Detail, 40 highlights | 213+3 | 135 | 137–140 | 123–124 | 299–327 |
| Actor Detail, the actor with most movies | 85+7 | 99+7 | 220 | 52–59 | 94–103 |
| Actors | 13 | 13 | 52–59 | 68–87 | 79–93 |
| Scenes (not prerendered) | 2 | 41+3 | 2–5 | 2–5 | 2–5 |
| Statistics (not prerendered) | 2 | 21 | 2–5 | 2–5 | 2–5 |

About 160 of the 213 queries on the page with 40 highlights are four small lookups per highlight for its trickplay.

Since then, #414 made those lookups one batch and stopped both detail pages from loading the same clips twice. On a 3,000-movie library, Movie Detail now takes 46+3 commands on Postgres and 49 on SQLite for the prerender and 7 for the interactive render, with 3 highlights or with 40; Actor Detail takes 52+4 and 58+4 on Postgres, 55 and 61 on SQLite.

### Connection and server settings

Postgres 30k, three runs of 20 iterations, 16 workers in the mixed load. The slowest scenarios (cleanup queue, library options, actor cards, statistics and the tasks) were left out, so these ops/s don't compare with the table above.

| Connection | Mixed reads, ops/s | Mixed writes, ops/s | Movie's clips, p50 ms | Scenes of 60 movies, p50 ms |
|---|---:|---:|---:|---:|
| Direct, defaults | 313 | 3,961 | 15.6 | 19.9 |
| Direct, `Max Auto Prepare=20` | 317 | 5,439 | 11.7 | 12.0 |
| Direct, `Max Auto Prepare=100` | 344 | 4,901 | 10.1 | 9.8 |
| Direct, `No Reset On Close=true` | 315 | 4,679 | 17.7 | 20.7 |
| PgBouncer | 284 | 3,438 | 21.4 | 18.6 |
| PgBouncer, `No Reset On Close=true` | 299 | 4,181 | 16.5 | 18.8 |
| PgBouncer, `No Reset On Close=true;Max Auto Prepare=100` | 330 | 5,475 | 10.9 | 10.4 |

- `Max Auto Prepare` helps where many small queries are sent; the search box, actor search and tags list, whose time goes into matching text or reading rows, don't change.
- **Don't combine `Max Auto Prepare` with PgBouncer**, although it is as fast there. Without `No Reset On Close=true` the load failed with `prepared statement did not exist` both times it was tried. With it the load ran without errors, but a save that Postgres aborts to break a deadlock then fails its retry with `prepared statement name is already in use`: `ClipActorRefreshDeadlockTests` failed 6 out of 6 times that way, and passed 6 out of 6 times through PgBouncer without `Max Auto Prepare` and directly with it.
- `Maximum Pool Size` made no clear difference between 10 and 100 with 64 workers; 5 was roughly 10–20% slower.
- `Pooling=false` through PgBouncer (two runs) made pages with many queries 4–5 times slower at p50, with stalls of about 5 seconds, and the mixed load dropped to 8–9 reads and 18–19 writes per second.
- Multiplexing wasn't measured: Npgsql 11, which Javbuddy uses, [removed it](https://www.npgsql.org/doc/release-notes/11.0.html).

`random_page_cost` tells Postgres how much a random read costs compared with a sequential one. Its default of 4 suits hard disks; 1.1 is the usual value for SSDs. Two runs each, direct connection, p50 ms:

| Scenario | 10k, default (4) | 10k, 1.1 | 30k, default (4) | 30k, 1.1 |
|---|---:|---:|---:|---:|
| Grid: page 100, newest added | 13.1 | 8.0 | 12.5 | 6.1 |
| Grid: text search "summer" | 18.0 | 5.7 | 5.4 | 3.8 |
| Grid: code prefix "SSIS" | 10.9 | 10.0 | 19.6 | 3.8 |
| Statistics | 79.9 | 79.4 | 191.1 | 170.1 |

The other scenarios got slightly faster or stayed within the noise. The library fits in memory here, so this shows better plans, not faster disks.
