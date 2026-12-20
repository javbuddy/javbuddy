# Javbuddy.Benchmarks

A console harness that times Javbuddy's real service queries (the movie grid, search, movie and actor detail, tags, the scene wall), a few writes, a concurrent mixed load, and backup/restore against one database, SQLite or PostgreSQL. It isn't part of CI. Run it by hand when a change could affect query performance, or to compare the providers.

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

Never point it at a database you care about. `--seed` writes about 470,000 rows, the write scenarios change data, and `--restore-from` replaces the whole database.

## Options

| Option | Default | Meaning |
|---|---|---|
| `--provider` | `sqlite` | `sqlite` or `postgres` |
| `--connection` | (required) | Connection string for the database to measure |
| `--seed` | off | Migrate the empty database, fill it with a synthetic library, then optimize/analyze it. Without it, the database is reused as it is. |
| `--scale` | `1` | Library size for `--seed`. `1` is 30,000 movies, 8,000 actors and 2,000 tags, plus files, cast, tags, scenes and cached images. The data is deterministic (fixed random seed). |
| `--iterations` | `30` | Timed runs per scenario |
| `--warmup` | `3` | Untimed runs per scenario before timing starts |
| `--concurrency` | `16` | Parallel workers in the mixed-load phase |
| `--seconds` | `15` | How long the mixed-load phase runs |
| `--label` | the provider | Heading for the results |
| `--output` | `benchmark-results.md` | Markdown file the results are appended to |
| `--restore-from` | none | Postgres only: also time restoring this SQLite backup file into the database, replacing its contents |

## What it reports

- With `--seed`: how long migrating the empty database and seeding took.
- p50, p95 and mean latency for each read and write scenario.
- The concurrent mixed load (mostly reads, some writes): operations per second, p95 latency and errors.
- How long a backup snapshot takes (on Postgres, copying the database into the portable SQLite file a backup zip holds).
- With `--restore-from`: how long restoring that backup into Postgres takes. This is the same path as moving an existing SQLite library to Postgres.
