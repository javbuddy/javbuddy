using Javbuddy.Data;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Backups;

/// <summary>Gets the database ready before anything else uses it at startup: applies a restore staged on System &gt;
/// Backups, keeps a <c>pre-upgrade</c> backup when this build is about to migrate an existing database (even with
/// automatic backups off), then migrates. One snapshot per start at most: after a SQLite restore the database is a
/// backup already in the list (and the replaced one is the pre-restore backup), and on Postgres a pre-upgrade backup
/// stands in for the pre-restore one, since both would hold the same data.</summary>
public static class DatabaseStartup
{
    /// <summary>False when the app must not start: the database was migrated by a newer build, or the backup before an
    /// upgrade failed (both logged, with the database left as it was).</summary>
    public static async Task<bool> PrepareAsync(
        IDbContextFactory<AppDbContext> factory, BackupLocation location, TimeProvider time, ILogger logger, CancellationToken ct = default)
    {
        // SQLite: the file is swapped in before anything opens it, and the migrations below bring an older backup up to date.
        var restored = location.Provider == DatabaseProvider.Sqlite
            && await BackupRestoreApplier.ApplyPendingAsync(location, time, logger, ct);

        var keptBeforeUpgrade = false;
        Func<CancellationToken, Task>? backup = restored ? null : async token =>
        {
            var kept = await BackupRestoreApplier.KeepPreUpgradeBackupAsync(location, time, logger, token);
            keptBeforeUpgrade = true;
            logger.LogWarning("Backed up the database before upgrading it: {Path}.", kept);
        };

        await using (var db = await factory.CreateDbContextAsync(ct))
        {
            // Refuses a database migrated by a newer build (after rolling back an image tag, say) rather than running
            // against a schema this build doesn't know.
            if (!await DatabaseMigrations.MigrateAtStartupAsync(db.Database, logger, backup, ct))
            {
                return false;
            }
            if (db.Database.IsSqlite())
            {
                SqlitePragmaInterceptor.EnableWal(db.Database, logger);
            }
        }

        if (location.Provider == DatabaseProvider.Postgres)
        {
            // Postgres restores into the migrated schema, row by row, before anything else reads the database.
            await BackupRestoreApplier.ApplyPendingToPostgresAsync(location, time, logger, keptBeforeUpgrade, ct);
        }
        return true;
    }
}
