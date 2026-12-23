# Database Workflow

## Current state

- Two first-class providers through EF Core, chosen with `Database:Provider`: **SQLite** (default, a file next to the app) and **PostgreSQL** 18+ (including behind PgBouncer in transaction pooling mode). Always inject `IDbContextFactory<AppDbContext>`, never a scoped `DbContext` — see `docs/architecture.md` for why.
- `AppDbContext` carries the SQLite model and migrations; `PostgresAppDbContext` derives from it, adding no data, only Postgres store types (`Data/PostgresAppDbContext.cs`). The factory hands out whichever one the provider selects, so services never know which they got. Provider wiring lives in `Data/DatabaseProvider.cs` (`JavbuddyDatabase`).
- Existing databases must upgrade in place on both providers: every schema change ships an EF Core migration that preserves user data. Recreating a database from scratch is not an acceptable fallback.
- A second, independent SQLite database (`Javbuddy.r18dev.db`) holds an imported r18.dev reference dump, queried directly with raw SQL rather than through EF Core — see `docs/architecture.md`'s Data layer section. It stays SQLite whatever the main provider is.

## EF Core migrations

Each provider has its own migration set, so **every schema change needs a migration for both**, with the same name:

```sh
cd Javbuddy
dotnet ef migrations add <Name> --context AppDbContext         --output-dir Migrations/Sqlite
dotnet ef migrations add <Name> --context PostgresAppDbContext --output-dir Migrations/Postgres
```

Neither needs a database (design-time factories: `Data/DesignTimeDbContextFactories.cs`). `DatabaseModelTests` fails while either set is behind the model.

- Always inspect each freshly generated migration for spurious column renames before treating it as done — EF Core's migration diff can misread an add+drop as a rename when column order/type shifts, which silently loses data.
- A data fix-up a schema change needs (`migrationBuilder.Sql`) is written per provider, in that provider's SQL.
- **Never squash a released migration set**, on either provider. Every existing install's `__EFMigrationsHistory` and every backup ever made holds the released migration ids: after a squash, the startup check below refuses every existing database as "made by a newer version" (and without that check, the new `Baseline`'s `CreateTable` would fail on tables that already exist), and `BackupDatabase.ValidateAsync` rejects every older backup the same way. This holds for the SQLite set (installs since 0.1.0, and every backup, since backups are SQLite files) and equally for the Postgres set (installs since 0.16.0). Every migration id any release applied is still in its folder; keep it that way, and add new migrations on top. If a squash ever becomes unavoidable, it must ship with a compatibility step that runs before the startup check: detect a database whose history holds the old ids, verify its schema matches the new baseline's, and replace those history rows with the new baseline id; restore and import need the same step for older backups. Until such a step exists and is tested against databases from every released version, don't squash.
- The app applies pending migrations at startup (`Data/DatabaseMigrations.cs`, called from `Program.cs`), but first refuses to start when the database has applied a migration this build doesn't know, i.e. a newer build migrated it: EF Core's `Migrate` would silently ignore it. Restoring a backup runs the same check (`BackupDatabase.ValidateAsync`). Migrations are one-way; there is no downgrade path.
- Before applying pending migrations to a database that already has some applied (not a fresh install), startup writes a `pre-upgrade` backup (`Services/Backups/DatabaseStartup.cs`), whether or not automatic backups are on; if that backup fails, nothing is migrated and the app refuses to start. See "Pre-upgrade backups" below.
- Backups are SQLite files whichever provider made them (see below), so a SQLite migration must still upgrade an older backup's data even when only Postgres users run the new version.

## Writing provider-neutral queries

The providers differ in a few ways that LINQ hides until it doesn't:

- **Case-insensitive text.** Columns that ignore case are declared with `CaseInsensitive(...)` in `AppDbContext` (SQLite `NOCASE`, Postgres `citext`); an equality or unique index on one just works. For an expression (a concatenation, a column that isn't case-insensitive) use `DbText.NoCase(expr)`, and for `LIKE` use `DbText.Like(match, SqlLike.Contains(term), SqlLike.EscapeChar)` — never `EF.Functions.Like` or `EF.Functions.Collate`, whose meaning differs per provider (Postgres `LIKE` is case-sensitive). SQLite folds ASCII case only, Postgres every letter; neither folds kana or width. Plain LINQ `StartsWith`/`EndsWith` on a text column have the same trap (SQLite turns them into a `LIKE` that ignores ASCII case, Postgres into a case-sensitive one), so match a prefix with `DbText.Like(match, SqlLike.StartsWith(term), SqlLike.EscapeChar)` instead; `Contains` on a column is case-sensitive on both.
- **String lengths.** Neither database enforces a `[StringLength]`/`HasMaxLength`: SQLite ignores it, and `PostgresAppDbContext` stores every string as unbounded `text` (or `citext`), because the app writes scraped and derived text with no limit and Postgres would refuse a whole save over one long value. A max length only validates a form; code that needs a hard limit truncates the value itself.
- **NULL ordering.** Postgres is configured to sort NULL where SQLite does, below every value (`Data/SqliteNullOrdering.cs`), for nullable columns. Text order otherwise follows the database collation on Postgres and binary order on SQLite, so a test that needs an exact order of case variants sorts in memory with an ordinal comparer.
- **Timestamps.** Postgres keeps microseconds, SQLite the full 100 ns tick. A `DateTime` compared to the tick with something outside the database (a file's last-write time) is declared with `FileTimestamp(...)` and named `…LastWrite…`, which stores it as exact ticks on Postgres; `DatabaseModelTests` checks every such column. Don't build ordering or identity out of sub-microsecond steps (`AddTicks(1)`); use `AddMicroseconds`. Every `DateTime` is UTC; Postgres stores an unspecified-kind value as UTC.
- **Concurrency.** Postgres runs writers concurrently where SQLite serializes them, so a check-then-insert can now race; catch the unique violation with `DbConstraintErrors.IsDuplicateKey` (both providers) as the existing upserts do. Writers can also deadlock there, each holding a row the other waits for, and Postgres then aborts one of them (`40P01`). `PostgresDeadlockRetryStrategy` runs a save, `ExecuteUpdate` or `ExecuteDelete` again when that happens, but not inside an explicit transaction, which is aborted or still holds its earlier locks. So a transaction that writes several movies takes them in id order: one `SaveChanges` does (EF Core sorts its updates by key), while one `ExecuteUpdate` over many rows, or several saves in a row, may not.
- **Split queries.** Queries split by default (one statement per collection). On Postgres a save that lands between two of those statements makes EF Core throw `DbQueryConcurrencyException`; SQLite keeps them on one snapshot. It throws when it reads a child whose parent wasn't in the rows read before. A lookup by primary key, or by a fixed list of them, is therefore safe, unless it loads a collection inside a collection (a movie's cast with each actor's aliases). That, any other list, or a `FirstOrDefault` that several rows can match needs one of these (the last two in `Data/ReadSnapshot.cs`):
  - `AsSingleQuery()` when it loads one collection straight from its table, such as an actor's aliases or a movie's files.
  - `AsSingleQueryOnPostgres(db)` when it loads one collection whose rows are joined to further tables (`Include(s => s.SceneActors).ThenInclude(...)`). As a single query, SQLite first builds that join for the whole table (`MATERIALIZE` and `SCAN` in `EXPLAIN QUERY PLAN`), so it gets slower as the library grows; split, it looks the rows up by index.
  - `db.ReadSnapshotAsync(...)` when it loads several collections, which a single query would multiply.

  `ReadSnapshotAsync` opens a transaction, so it can't run inside one. Cover a new one in `SplitQueryConsistencyTests`, and compare its SQLite plan with the split form's: a list of a few movies must not scan a table (`ClipQueryPlanTests`).
- **Editing movies.** `Movie.Version` is a concurrency token that `AppDbContext` raises on every save that edits a movie or its cast links, tag links or file rows (`Data/MovieConcurrency.cs`). A save that lost to another is merged when the two changed different fields (but not when both changed the movie's files: its status, content type, VR format, media details and file rows go together), and otherwise throws `MovieConflictException`. A service method redoes its work with `MovieConcurrency.RunAsync` (or `RetryAsync`), which must read everything again on a fresh context; a batch uses `SaveSkippingConflictsAsync` and redoes or leaves out the ids it returns, so one conflict never ends a run. A column that only records what the app did belongs in `MovieVersioning.Bookkeeping`: it raises no version and never conflicts. `ExecuteUpdate` bypasses all this, so use it on `Movies` only for those columns.
- **In-process locks.** Javbuddy is one process, so work that reads several rows and writes a result takes a lock: `TagNormalization.LockCatalogAsync` for the tag catalog, `ApexGroupMaintenance.LockAsync` for apexes. Take the tag catalog lock before `ClipTagSync`'s, take either before opening a transaction, and release the apex lock before calling `ClipTagSync`.
- **Raw SQL** stays limited to the exceptions in `AGENTS.md`; the Postgres ones are in `Data/PostgresMaintenance.cs`.

## Backups

A backup archive always holds a SQLite database file. On SQLite it's SQLite's online backup; on Postgres every row is copied (`Data/DatabaseCopier.cs`, through EF Core) out of one repeatable-read transaction into a new SQLite file at the current schema. EF Core's SQLite provider runs a new command for every inserted row, and SQLite parses each one again, so the file is written over a connection that hands EF Core the same command object again (`Data/ReusedCommandConnection.cs`), which keeps the parsed statement while the SQL stays the same. EF Core still writes and runs every command. Restoring into Postgres migrates the archive's file to the current SQLite schema, then replaces every Postgres row in one transaction and resets the identity sequences. The same path moves an existing SQLite library to Postgres.

The id counters (SQLite's `sqlite_sequence`, Postgres's identity sequences) travel with the rows, so a restore doesn't give a deleted row's id to a new one. A SQLite migration that rebuilds a table (EF Core does that for `DropColumn` and `AlterColumn`, for example) sets that table's counter back to the highest id left in it, in an ordinary upgrade as well as when an older backup is migrated. That only matters for a table whose ids are used outside the database's own foreign keys, such as clips, highlights and apexes, whose images are looked up by id.

### Pre-upgrade backups

`DatabaseStartup.PrepareAsync` (called from `Program.cs`) keeps a `javbuddy-pre-upgrade-*.zip` through the same snapshot and archive code as every other backup, just before `MigrateAsync`, whenever migrations are pending on a database that already has applied ones. Like pre-restore backups, retention never deletes them. It takes one snapshot per start at most: right after a staged SQLite restore it takes none (the restored database came from a backup, and the replaced one is the pre-restore backup), and on Postgres, where a staged restore applies after the migrations, the pre-upgrade backup replaces that restore's pre-restore snapshot. A failed backup stops the start with the database untouched, so the previous version still runs on it.

On SQLite the snapshot is a copy of the file, so it keeps the older schema and the previous version can restore it. On Postgres the snapshot is copied through EF Core into a SQLite file at the current schema, but the database is still at its older migration then, so the copy reads it as the schema it has (`Data/OlderSchema.cs`): it compares this build's model with the target model of the database's last applied migration (metadata only, no SQL) and builds both contexts without the tables and columns the older schema lacks. Those stay as this build's SQLite migrations create them: new tables empty (or seeded), new columns at their migration default. So a Postgres pre-upgrade backup only restores into this version or a newer one, and a data fix-up a migration does (backfilling a new column, say) isn't in it. What the copy can't read: a column or table this build drops or renames (it isn't in this build's model, so it's left out), and a column whose type this build reads differently (the backup fails, so the upgrade refuses to start). `DatabaseStartupTests.Postgres_EveryReleasedOlderSchema_IsBackedUpAsItWas_ThenMigrated` backs up every released schema since 0.16.0 in CI and catches the latter; `Postgres_SchemaWithoutAColumnThisBuildAdded_IsBackedUp_AndTheBackupRestores` covers an added column.

## Testing on PostgreSQL

The DB-backed tests run on SQLite by default. Point them at a PostgreSQL server they may create and drop databases on to run them there instead:

```sh
docker run -d --name javbuddy-test-pg -e POSTGRES_PASSWORD=postgres -p 5432:5432 postgres:18
JAVBUDDY_TEST_POSTGRES="Host=localhost;Port=5432;Username=postgres;Password=postgres" \
  dotnet test Javbuddy.Tests/Javbuddy.Tests.csproj
```

`TestDbContextFactory` then gives each test a copy of a migrated template database (`TestSupport/TestPostgres.cs`), and `ApiAppFactory` an empty one the app migrates at startup. The databases are named `jbtest_<run>_…`; whatever a run leaves behind (a test that doesn't dispose its factory, a run that was stopped) is dropped by the next run, which leaves alone the databases of runs still going. bUnit component tests stay on SQLite (`TestDbContextFactory.ForComponents()`): they rely on Microsoft.Data.Sqlite completing async calls synchronously. `[PostgresFact]` tests only run with the variable set; `[SqliteFact]` tests cover states only SQLite allows. CI runs the suite on SQLite, and everything but the `Javbuddy.Tests.Components` namespace on PostgreSQL, so a test that needs the PostgreSQL run doesn't belong there.

## Benchmarks

`Javbuddy.Benchmarks` times the real service queries, writes, backup and restore against one database at library scale; see its `README.md`.
