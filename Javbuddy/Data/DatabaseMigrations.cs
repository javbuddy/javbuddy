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
    /// false, with the cause logged, when a migration fails. On SQLite, a lock that an interrupted upgrade left behind is
    /// cleared first (<see cref="SqliteMigrationLock"/>).</summary>
    public static async Task<bool> MigrateAtStartupAsync(
        DatabaseFacade database, ILogger logger, TimeProvider time, Func<CancellationToken, Task>? backupBeforeMigrating = null, CancellationToken ct = default)
    {
        using var migrationLock = await SqliteMigrationLock.AcquireAsync(database, logger, time, ct);
        // Checked before clearing the lock, to leave a newer build's database alone, and again after, since that may have
        // waited for a newer build to finish migrating.
        if (await RefuseNewerDatabaseAsync(database, logger, ct)
            || !await migrationLock.ClearLeftoverAsync(logger, ct)
            || await RefuseNewerDatabaseAsync(database, logger, ct))
        {
            return false;
        }

        if (backupBeforeMigrating is not null
            && (await database.GetPendingMigrationsAsync(ct)).ToList() is { Count: > 0 } pending
            && (await database.GetAppliedMigrationsAsync(ct)).Any())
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
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogCritical(ex, "Refusing to start. {Reason}", MigrationFailedMessage);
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
