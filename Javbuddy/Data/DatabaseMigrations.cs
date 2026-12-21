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
    /// if it throws, nothing is migrated and this returns false too, since an upgrade must not run without a backup.</summary>
    public static async Task<bool> MigrateAtStartupAsync(
        DatabaseFacade database, ILogger logger, Func<CancellationToken, Task>? backupBeforeMigrating = null, CancellationToken ct = default)
    {
        var unknown = await FindUnknownAppliedAsync(database, ct);
        if (unknown.Count > 0)
        {
            logger.LogCritical("Refusing to start. {Reason}", NewerDatabaseMessage(unknown));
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

        await database.MigrateAsync(ct);
        return true;
    }

    /// <summary>Why the app won't start when the backup before an upgrade failed.</summary>
    public const string BackupFailedMessage =
        "This version of Javbuddy needs to upgrade the database, but backing it up first failed, so the database was left "
        + "as it was and nothing was migrated. Fix the cause in the error below (for example free disk space, or make the "
        + "backup folder, /data/backups or Backup__Path, writable) and start again, or go back to the version you ran "
        + "before, which still works on this database (see \"Upgrading\" in docs/getting-started.md).";
}
