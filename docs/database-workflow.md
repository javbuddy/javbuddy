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
- To squash a set again, delete every file in its folder (the model snapshot too, or EF generates an empty migration), run `dotnet ef migrations add Baseline` for that context, and compare its schema with a database built by the old migrations. Squashing a set that has shipped breaks every existing database on that provider: their history holds migration ids the new build doesn't know, so the startup check below refuses them as made by a newer version. No shipped set has been squashed so far (every migration id any release applied is still in its folder).
- The app applies pending migrations at startup (`Data/DatabaseMigrations.cs`, called from `Program.cs`), but first refuses to start when the database has applied a migration this build doesn't know, i.e. a newer build migrated it: EF Core's `Migrate` would silently ignore it. Restoring a backup runs the same check (`BackupDatabase.ValidateAsync`). Migrations are one-way; there is no downgrade path.
- Backups are SQLite files whichever provider made them (see below), so a SQLite migration must still upgrade an older backup's data even when only Postgres users run the new version.

## Writing provider-neutral queries

The providers differ in a few ways that LINQ hides until it doesn't:

- **Case-insensitive text.** Columns that ignore case are declared with `CaseInsensitive(...)` in `AppDbContext` (SQLite `NOCASE`, Postgres `citext`); an equality or unique index on one just works. For an expression (a concatenation, a column that isn't case-insensitive) use `DbText.NoCase(expr)`, and for `LIKE` use `DbText.Like(match, SqlLike.Contains(term), SqlLike.EscapeChar)` — never `EF.Functions.Like` or `EF.Functions.Collate`, whose meaning differs per provider (Postgres `LIKE` is case-sensitive). SQLite folds ASCII case only, Postgres every letter; neither folds kana or width. Plain LINQ `StartsWith`/`EndsWith` on a text column have the same trap (SQLite turns them into a `LIKE` that ignores ASCII case, Postgres into a case-sensitive one), so match a prefix with `DbText.Like(match, SqlLike.StartsWith(term), SqlLike.EscapeChar)` instead; `Contains` on a column is case-sensitive on both.
- **String lengths.** Neither database enforces a `[StringLength]`/`HasMaxLength`: SQLite ignores it, and `PostgresAppDbContext` stores every string as unbounded `text` (or `citext`), because the app writes scraped and derived text with no limit and Postgres would refuse a whole save over one long value. A max length only validates a form; code that needs a hard limit truncates the value itself.
- **NULL ordering.** Postgres is configured to sort NULL where SQLite does, below every value (`Data/SqliteNullOrdering.cs`), for nullable columns. Text order otherwise follows the database collation on Postgres and binary order on SQLite, so a test that needs an exact order of case variants sorts in memory with an ordinal comparer.
- **Timestamps.** Postgres keeps microseconds, SQLite the full 100 ns tick. A `DateTime` compared to the tick with something outside the database (a file's last-write time) is declared with `FileTimestamp(...)` and named `…LastWrite…`, which stores it as exact ticks on Postgres; `DatabaseModelTests` checks every such column. Don't build ordering or identity out of sub-microsecond steps (`AddTicks(1)`); use `AddMicroseconds`. Every `DateTime` is UTC; Postgres stores an unspecified-kind value as UTC.
- **Concurrency.** Postgres runs writers concurrently where SQLite serializes them, so a check-then-insert can now race; catch the unique violation with `DbConstraintErrors.IsDuplicateKey` (both providers) as the existing upserts do.
- **Raw SQL** stays limited to the exceptions in `AGENTS.md`; the Postgres ones are in `Data/PostgresMaintenance.cs`.

## Backups

A backup archive always holds a SQLite database file. On SQLite it's SQLite's online backup; on Postgres every row is copied (`Data/DatabaseCopier.cs`, through EF Core) out of one repeatable-read transaction into a new SQLite file at the current schema. Restoring into Postgres migrates the archive's file to the current SQLite schema, then replaces every Postgres row in one transaction and resets the identity sequences. The same path moves an existing SQLite library to Postgres.

## Testing on PostgreSQL

The DB-backed tests run on SQLite by default. Point them at a PostgreSQL server they may create and drop databases on to run them there instead:

```sh
docker run -d --name javbuddy-test-pg -e POSTGRES_PASSWORD=postgres -p 5432:5432 postgres:18
JAVBUDDY_TEST_POSTGRES="Host=localhost;Port=5432;Username=postgres;Password=postgres" \
  dotnet test Javbuddy.Tests/Javbuddy.Tests.csproj
```

`TestDbContextFactory` then gives each test a copy of a migrated template database (`TestSupport/TestPostgres.cs`), and `ApiAppFactory` an empty one the app migrates at startup. The databases are named `jbtest_<run>_…`; whatever a run leaves behind (a test that doesn't dispose its factory, a run that was stopped) is dropped by the next run, which leaves alone the databases of runs still going. bUnit component tests stay on SQLite (`TestDbContextFactory.ForComponents()`): they rely on Microsoft.Data.Sqlite completing async calls synchronously. `[PostgresFact]` tests only run with the variable set; `[SqliteFact]` tests cover states only SQLite allows. CI runs the suite on both.

## Benchmarks

`Javbuddy.Benchmarks` times the real service queries, writes, backup and restore against one database at library scale; see its `README.md`.
