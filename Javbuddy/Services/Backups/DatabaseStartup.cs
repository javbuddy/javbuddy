using Javbuddy.Data;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Backups;

/// <summary>Gets the database ready before anything else uses it at startup: applies a restore staged on System &gt;
/// Backups, keeps a <c>pre-upgrade</c> backup when this build is about to migrate an existing database (even with
/// automatic backups off), then migrates. One snapshot per start at most: after a SQLite restore the database is a
/// backup already in the list (and the replaced one is the pre-restore backup), and on Postgres a pre-upgrade backup
/// stands in for the pre-restore one, since both would hold the same data. Last, it brings the code keys stored in the
/// delete history up to date, whether the database was upgraded or restored.</summary>
public static class DatabaseStartup
{
    /// <summary>False when the app must not start: the database was migrated by a newer build, an upgrade or the
    /// backup before it failed, or a failed restore left the database set aside (all logged, with no data lost).</summary>
    public static async Task<bool> PrepareAsync(
        IDbContextFactory<AppDbContext> factory, BackupLocation location, TimeProvider time, ILogger logger, CancellationToken ct = default)
    {
        // SQLite: the file is swapped in before anything opens it, and the migrations below bring an older backup up to date.
        bool restored;
        try
        {
            restored = location.Provider == DatabaseProvider.Sqlite
                && await BackupRestoreApplier.ApplyPendingAsync(location, time, logger, ct: ct);
        }
        catch (BackupRestoreApplier.DatabaseSetAsideException)
        {
            return false;
        }

        // Also at the starts after the restore, until the restored database is migrated. Only for what the log says when that
        // fails: whether a pre-upgrade backup is made doesn't depend on it.
        var lastRestore = StagedRestore.ReadLastRestore(location, logger)
            ?? (restored ? new RestoredBackup(null, null, time.GetUtcNow().UtcDateTime) { Build = RestoredBackup.ThisBuild } : null);
        if (lastRestore is { DatabaseStamp: not null })
        {
            // This start is about to change the database, and may be killed.
            StagedRestore.WriteLastRestore(location, lastRestore with { DatabaseStamp = null }, logger);
        }

        string? keptBeforeUpgrade = null;
        Func<CancellationToken, Task>? backup = restored ? null : async token =>
        {
            var kept = await BackupRestoreApplier.KeepPreUpgradeBackupAsync(location, time, logger, token);
            keptBeforeUpgrade = kept.Path;
            if (kept.Reused)
            {
                logger.LogWarning("The database is unchanged since an earlier start backed it up before upgrading it, so that backup is kept: {Path}.", kept.Path);
            }
            else
            {
                logger.LogWarning("Backed up the database before upgrading it: {Path}.", kept.Path);
            }
        };

        bool migrated;
        await using (var db = await factory.CreateDbContextAsync(ct))
        {
            // Refuses a database migrated by a newer build (after rolling back an image tag, say) rather than running
            // against a schema this build doesn't know.
            migrated = await DatabaseMigrations.MigrateAtStartupAsync(db.Database, logger, time, backup,
                lastRestore is null ? null : () => lastRestore.UpgradeFailedMessage(keptBeforeUpgrade),
                restored ? lastRestore?.CannotOpenMessage : null, ct);
            if (migrated && db.Database.IsSqlite())
            {
                SqlitePragmaInterceptor.EnableWal(db.Database, logger);
            }
        }
        if (!migrated)
        {
            if (lastRestore is not null)
            {
                StagedRestore.WriteLastRestore(location, lastRestore with { DatabaseStamp = StagedRestore.StampDatabase(location) }, logger);
            }
            return false;
        }
        if (lastRestore is not null)
        {
            StagedRestore.ForgetLastRestore(location, logger);
        }

        if (location.Provider == DatabaseProvider.Postgres)
        {
            // Postgres restores into the migrated schema, row by row, before anything else reads the database.
            await BackupRestoreApplier.ApplyPendingToPostgresAsync(location, time, logger, keptBeforeUpgrade is not null, ct: ct);
        }

        await using (var db = await factory.CreateDbContextAsync(ct))
        {
            var updated = await DeletedMovieHistory.UpdateCanonicalKeysAsync(db, ct);
            if (updated > 0)
            {
                logger.LogInformation("Updated the code key of {Count} deleted movies to how this version matches codes.", updated);
            }
        }
        return true;
    }
}
