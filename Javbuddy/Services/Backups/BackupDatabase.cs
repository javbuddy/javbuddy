using System.Data;
using Javbuddy.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Javbuddy.Services.Backups;

/// <summary>What <see cref="BackupDatabase.InspectAsync"/> reads out of a database file.</summary>
public sealed record DatabaseSummary(IReadOnlyList<string> AppliedMigrations, int Movies, int Actors, int Tags, int Scenes)
{
    public string MigrationId => AppliedMigrations.LastOrDefault() ?? "";
}

/// <summary>The database operations behind backups. A backup is always a SQLite file, opened on a standalone connection
/// (never the app's pooled one): a consistent snapshot of the live database (SQLite or Postgres), reading or checking a
/// snapshot or staged copy, and restoring one into Postgres.</summary>
public static class BackupDatabase
{
    private const int RestoreTimeoutSeconds = 600;

    private static string Standalone(string path) => new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Pooling = false,
    }.ToString();

    /// <summary>Writes the live database to <paramref name="destinationPath"/> as one consistent SQLite snapshot while the
    /// app keeps reading and writing. SQLite: SQLite's online backup API, including whatever is still in the write-ahead
    /// log. Postgres: every row copied out of one repeatable-read (snapshot) transaction into a new SQLite file migrated
    /// to the current schema, so the archive is the same either way and restores on either provider. A Postgres database
    /// still at an older migration (the pre-upgrade backup, taken before migrating) is read as the schema it has: see
    /// <see cref="CopyIntoSnapshotAsync"/>.</summary>
    public static async Task SnapshotAsync(BackupLocation location, string destinationPath, CancellationToken ct)
    {
        if (location.Provider == DatabaseProvider.Sqlite)
        {
            // The snapshot call blocks while SQLite copies the file, so keep it off the caller's thread.
            await Task.Run(() => Snapshot(location.ConnectionString, destinationPath), ct);
            return;
        }

        await CopyIntoSnapshotAsync(schema => schema.OpenPostgres(location.ConnectionString), destinationPath, ct);
    }

    /// <summary>Copies every row of the database <paramref name="openSource"/> opens, out of one repeatable-read
    /// transaction, into a new SQLite file at <paramref name="destinationPath"/> migrated to the current schema. When the
    /// source is at an older migration, the copy leaves out the tables and columns it doesn't have yet
    /// (<see cref="OlderSchema"/>): the tables stay as the current schema's migrations left them, and the columns get the
    /// value their migration gives existing rows (<see cref="OlderSchema.ForWritingInto"/>). Restoring an older SQLite backup
    /// gives the same, except for any data fix-up a migration does.
    /// <paramref name="openSource"/> gets <see cref="OlderSchema.Current"/> first, to find the source's schema.</summary>
    public static async Task CopyIntoSnapshotAsync(Func<OlderSchema, AppDbContext> openSource, string destinationPath, CancellationToken ct)
    {
        OlderSchema schema;
        await using (var probe = openSource(OlderSchema.Current))
        {
            schema = await OlderSchema.OfAsync(probe, ct);
        }

        // Migrated through the full model: a trimmed one differs from the migrations' on purpose, which EF refuses.
        OlderSchema targetSchema;
        IReadOnlyDictionary<(Type Entity, string Property), object> missingValues;
        await using (var migrate = OpenContext(destinationPath))
        {
            await migrate.Database.MigrateAsync(ct);
            (targetSchema, missingValues) = schema.ForWritingInto(migrate);
        }
        await using var target = targetSchema.OpenSqlite(Standalone(destinationPath));
        await using var source = openSource(schema);
        await using var read = await source.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await using (var write = await target.Database.BeginTransactionAsync(ct))
        {
            await DatabaseCopier.CopyAllAsync(source, target, ct, missingValues);
            // The rows alone would forget the keys of deleted ones, and a restore would give those out again.
            var lastKeys = source.Database.IsSqlite()
                ? await SqliteMaintenance.GetLastKeysAsync(source.Database, ct)
                : await PostgresMaintenance.GetLastKeysAsync(source.Database, source.Model, ct);
            await SqliteMaintenance.RaiseLastKeysAsync(target.Database, lastKeys, ct);
            await write.CommitAsync(ct);
        }
        await read.CommitAsync(ct);
    }

    /// <summary>Copies the live SQLite database to <paramref name="destinationPath"/> as one consistent snapshot, including
    /// whatever is still in the write-ahead log, while the app keeps reading and writing.</summary>
    public static void Snapshot(string sourceConnectionString, string destinationPath)
    {
        var source = new SqliteConnectionStringBuilder(sourceConnectionString) { Pooling = false };
        // The mode would make the copy refuse to create the file, or open it read-only.
        source.Remove("Mode");
        using var from = new SqliteConnection(source.ToString());
        using var to = new SqliteConnection(Standalone(destinationPath));
        from.Open();
        to.Open();
        // The backup API reports SQLITE_BUSY at once instead of waiting, which the command timeout doesn't cover (it only
        // retries commands). A live database can briefly refuse a new reader, e.g. while the last pooled connection
        // closes and checkpoints the write-ahead log, or the app commits; wait the way the app's own connections do.
        SetBusyTimeout(from);
        SetBusyTimeout(to);
        from.BackupDatabase(to);
    }

    private static void SetBusyTimeout(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA busy_timeout={SqlitePragmaInterceptor.BusyTimeout};";
        command.ExecuteNonQuery();
    }

    /// <summary>Migrates the backup at <paramref name="backupPath"/> to the current schema and throws, naming every
    /// problem, if Postgres would refuse some of its rows (see <see cref="DatabaseCopier.FindIncompatibleValuesAsync"/>).
    /// Reads nothing from the Postgres database itself. Call it before <see cref="RestoreIntoPostgresAsync"/>, which
    /// doesn't check again.</summary>
    public static async Task CheckRestorableIntoPostgresAsync(string backupPath, string postgresConnectionString, CancellationToken ct)
    {
        // A backup made while an interrupted upgrade had left its lock would make the migration wait forever.
        await SqliteMaintenance.ClearMigrationLockInCopyAsync(Standalone(backupPath), ct);
        await using var source = OpenContext(backupPath);
        await source.Database.MigrateAsync(ct);
        await using var target = OpenPostgres(postgresConnectionString);
        await DatabaseCopier.ThrowIfIncompatibleAsync(source, target.Model, ct);
    }

    /// <summary>Replaces everything in the Postgres database with the rows of the SQLite backup at
    /// <paramref name="backupPath"/>, in one transaction: on any failure (such as a NUL character in text, which
    /// SQLite allows) nothing changes. The backup file is first migrated to the current schema, which
    /// brings a backup made by an older version up to date. New rows continue after the highest key the backed-up database
    /// had given out, as they would have there, or after the highest key left in a table those migrations rebuilt. Returns the
    /// number of rows restored. <paramref name="beforeCommit"/> runs once every row is in; if it throws, nothing changes.</summary>
    public static async Task<int> RestoreIntoPostgresAsync(
        string backupPath, string postgresConnectionString, CancellationToken ct, Action? beforeCommit = null)
    {
        // A backup made while an interrupted upgrade had left its lock would make the migration wait forever.
        await SqliteMaintenance.ClearMigrationLockInCopyAsync(Standalone(backupPath), ct);
        await using var source = OpenContext(backupPath);
        await source.Database.MigrateAsync(ct);
        await using var target = OpenPostgres(WithRestoreTimeout(postgresConnectionString));
        await using var transaction = await target.Database.BeginTransactionAsync(ct);
        await PostgresMaintenance.TruncateAllAsync(target.Database, target.Model, ct);
        var rows = await DatabaseCopier.CopyAllAsync(source, target, ct);
        await PostgresMaintenance.ResetIdentitySequencesAsync(
            target.Database, target.Model, ct, await SqliteMaintenance.GetLastKeysAsync(source.Database, ct));
        beforeCommit?.Invoke();
        await transaction.CommitAsync(ct);
        return rows;
    }

    /// <summary>The connection string with at least 10 minutes per statement: a large library's can outlast the 30-second
    /// default, and there is still a limit, since the app waits for the restore to start. Set here rather than on the
    /// context, because the commit only follows the connection string's timeout.</summary>
    private static string WithRestoreTimeout(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        // 0 means no limit.
        if (builder.CommandTimeout is > 0 and < RestoreTimeoutSeconds) builder.CommandTimeout = RestoreTimeoutSeconds;
        return builder.ToString();
    }

    /// <summary>A context on the Postgres database without the app's interceptors, so a copy is exact.</summary>
    private static PostgresAppDbContext OpenPostgres(string connectionString)
    {
        var options = new DbContextOptionsBuilder<PostgresAppDbContext>();
        JavbuddyDatabase.Configure(options, DatabaseProvider.Postgres, connectionString);
        return new PostgresAppDbContext(options.Options);
    }

    private static AppDbContext OpenContext(string path) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(Standalone(path)).Options);

    /// <summary>The migrations a database has applied and its main row counts. Throws when the file isn't a
    /// readable Javbuddy database.</summary>
    public static async Task<DatabaseSummary> InspectAsync(string path, CancellationToken ct)
    {
        await using var db = OpenContext(path);
        var applied = (await db.Database.GetAppliedMigrationsAsync(ct)).ToList();
        return new DatabaseSummary(
            applied,
            await db.Movies.CountAsync(ct),
            await db.Actors.CountAsync(ct),
            await db.Tags.CountAsync(ct),
            await db.Scenes.CountAsync(ct));
    }

    /// <summary>Null when <paramref name="path"/> is a sound Javbuddy database this build can open, else why not:
    /// not a database, failing SQLite's integrity check, or migrated by a newer build than this one.</summary>
    public static async Task<string?> ValidateAsync(string path, CancellationToken ct)
    {
        try
        {
            await using (var connection = new SqliteConnection(Standalone(path)))
            {
                await connection.OpenAsync(ct);
                await using var command = connection.CreateCommand();
                command.CommandText = "PRAGMA integrity_check;";
                if (await command.ExecuteScalarAsync(ct) as string != "ok")
                {
                    return "The backup's database failed SQLite's integrity check.";
                }
            }

            await using var db = OpenContext(path);
            if (!(await db.Database.GetAppliedMigrationsAsync(ct)).Any())
            {
                return "The backup doesn't contain a Javbuddy database.";
            }

            return (await DatabaseMigrations.FindUnknownAppliedAsync(db.Database, ct)).Count > 0
                ? "The backup was made by a newer version of Javbuddy than this one; update Javbuddy to restore it."
                : null;
        }
        catch (SqliteException)
        {
            return "The backup doesn't contain a readable SQLite database.";
        }
        catch (InvalidOperationException)
        {
            return "The backup doesn't contain a Javbuddy database.";
        }
    }
}
