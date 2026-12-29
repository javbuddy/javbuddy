using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Javbuddy.Data;

/// <summary>Brings the app's database up to this build's schema at startup, and the check shared with backups that a
/// database wasn't migrated by a newer build than this one (EF Core's <c>Migrate</c> silently ignores applied migrations
/// it doesn't know, so an older build would otherwise run against a newer schema).</summary>
public static class DatabaseMigrations
{
    /// <summary>The migrations <paramref name="database"/> has applied that this build doesn't know, in the order they were
    /// applied: empty unless the database was migrated by a newer version of Javbuddy. Checks against the migrations of
    /// the context's own provider.</summary>
    public static async Task<IReadOnlyList<string>> FindUnknownAppliedAsync(DatabaseFacade database, CancellationToken ct = default)
    {
        var known = database.GetMigrations().ToHashSet(StringComparer.Ordinal);
        var applied = await database.GetAppliedMigrationsAsync(ct);
        return [.. applied.Where(m => !known.Contains(m))];
    }

    /// <summary>Why the app won't start on a database migrated by a newer build, naming the migrations it doesn't know.</summary>
    public static string NewerDatabaseMessage(IReadOnlyList<string> unknownMigrations) =>
        "The database was made by a newer version of Javbuddy than this one (it has migrations this version doesn't know: "
        + string.Join(", ", unknownMigrations)
        + "). Javbuddy doesn't support downgrading: update Javbuddy to at least the version that last ran on this "
        + "database, or restore a backup made by this version (see \"Upgrading\" in docs/getting-started.md).";

    /// <summary>Applies this build's pending migrations, unless the database was migrated by a newer build: then logs why
    /// and returns false without touching the database, and the app must not start. When migrations are pending on a
    /// database that already has some applied (not a fresh install), <paramref name="backupBeforeMigrating"/> runs first;
    /// if it throws, nothing is migrated and this returns false too, since an upgrade must not run without a backup. Also
    /// false, with the cause logged, when the database can't be opened or a migration fails. On SQLite, a lock that an interrupted upgrade left behind is
    /// cleared first (<see cref="SqliteMigrationLock"/>).</summary>
    /// <param name="migrationFailedMessage">Logged instead of <see cref="MigrationFailedMessage"/>, where that would name the
    /// wrong backup. Asked for after the backup was made, so it can name that one.</param>
    /// <param name="cannotOpenMessage">Logged instead of <see cref="CannotOpenMessage"/>, where this start already changed the
    /// database.</param>
    public static async Task<bool> MigrateAtStartupAsync(
        DatabaseFacade database, ILogger logger, TimeProvider time, Func<CancellationToken, Task>? backupBeforeMigrating = null,
        Func<string>? migrationFailedMessage = null, string? cannotOpenMessage = null, CancellationToken ct = default)
    {
        using var migrationLock = await SqliteMigrationLock.AcquireAsync(database, logger, time, ct);
        // Checked before clearing the lock, to leave a newer build's database alone, and again after, since that may have
        // waited for a newer build to finish migrating.
        bool refused;
        try
        {
            refused = await RefuseNewerDatabaseAsync(database, logger, ct);
        }
        // The first use of the database: a server that can't be reached, a wrong password, a file that isn't a database.
        catch (DbException ex)
        {
            logger.LogCritical(ex, "Refusing to start. {Reason}", cannotOpenMessage ?? CannotOpenMessage);
            return false;
        }
        if (refused
            || !await migrationLock.ClearLeftoverAsync(logger, ct)
            || await RefuseNewerDatabaseAsync(database, logger, ct))
        {
            return false;
        }

        var isNew = !(await database.GetAppliedMigrationsAsync(ct)).Any();
        var pending = (await database.GetPendingMigrationsAsync(ct)).ToList();
        if (backupBeforeMigrating is not null && !isNew && pending.Count > 0)
        {
            logger.LogInformation("Backing up the database before applying {Count} pending migrations ({Migrations}).",
                pending.Count, string.Join(", ", pending));
            try
            {
                await backupBeforeMigrating(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogCritical(ex, "Refusing to start. {Reason}", BackupFailedMessage);
                return false;
            }
        }

        try
        {
            await database.MigrateAsync(ct);
            return true;
        }
        // EF Core takes a SQLite file it can't open for one that doesn't exist yet, so the checks above passed. They only read,
        // so a read-only file passes too; with nothing to migrate it fails on EF Core's migration lock.
        catch (SqliteException ex) when (isNew && ex.SqliteErrorCode == SqliteCannotOpen || pending.Count == 0 && ex.SqliteErrorCode == SqliteReadOnly)
        {
            logger.LogCritical(ex, "Refusing to start. {Reason}", cannotOpenMessage ?? CannotOpenMessage);
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogCritical(ex, "Refusing to start. {Reason}", migrationFailedMessage?.Invoke() ?? MigrationFailedMessage);
            return false;
        }
    }

    private static async Task<bool> RefuseNewerDatabaseAsync(DatabaseFacade database, ILogger logger, CancellationToken ct)
    {
        var unknown = await FindUnknownAppliedAsync(database, ct);
        if (unknown.Count == 0)
        {
            return false;
        }
        logger.LogCritical("Refusing to start. {Reason}", NewerDatabaseMessage(unknown));
        return true;
    }

    /// <summary><c>SQLITE_CANTOPEN</c>.</summary>
    private const int SqliteCannotOpen = 14;

    /// <summary><c>SQLITE_READONLY</c>.</summary>
    private const int SqliteReadOnly = 8;

    /// <summary>Why the app won't start when the database can't be opened. Never names the connection string, which can hold a
    /// password.</summary>
    public const string CannotOpenMessage =
        "Javbuddy can't open its database; nothing was changed in it. " + CannotOpenAdvice;

    /// <summary>What to check when the database can't be opened.</summary>
    public const string CannotOpenAdvice =
        "With PostgreSQL, check that the server is running and that "
        + "ConnectionStrings__Default has the right host, port, database, user and password. With SQLite, check that the file it "
        + "names, and the folder that file is in, can be read and written by the user Javbuddy runs as. The cause is in the error below.";

    /// <summary>Why the app won't start when a migration failed. A SQLite migration that rebuilds a table commits partway, so
    /// one that failed or was killed there can't be run again, and only a backup from before the first attempt helps.</summary>
    public const string MigrationFailedMessage =
        "Upgrading the database failed, and it may be partly upgraded. Fix the cause in the error below if it names one (for "
        + "example a full disk) and start again. If it keeps failing, restore the pre-upgrade backup made before the first attempt: "
        + "the oldest one from this upgrade in the backup folder (/data/backups or Backup__Path). See \"Restoring by hand when "
        + "Javbuddy won't start\" in docs/getting-started.md.";

    /// <summary>Why the app won't start when the backup before an upgrade failed.</summary>
    public const string BackupFailedMessage =
        "This version of Javbuddy needs to upgrade the database, but backing it up first failed, so the database was left "
        + "as it was and nothing was migrated. Fix the cause in the error below (for example free disk space, or make the "
        + "backup folder, /data/backups or Backup__Path, writable) and start again, or go back to the version you ran "
        + "before, which still works on this database (see \"Upgrading\" in docs/getting-started.md).";
}
