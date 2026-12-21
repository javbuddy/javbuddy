using System.Reflection;
using Javbuddy.Data;
using Microsoft.Data.Sqlite;

namespace Javbuddy.Services.Backups;

/// <summary>Applies a restore staged by <see cref="BackupService.StageRestoreAsync"/> at startup. SQLite: swaps the file
/// in before migrations and before anything has the database open, because the file can't be replaced under a running
/// app's pooled connections. Postgres: after migrations, replaces every row in one transaction. Either way the database
/// being replaced is first kept as a <c>pre-restore</c> backup; if that or the restore fails, the current database stays
/// as it was. Also keeps the <c>pre-upgrade</c> backup <see cref="DatabaseStartup"/> takes before migrating.</summary>
public static class BackupRestoreApplier
{
    /// <summary>True when a staged restore replaced the SQLite database. A restore that fails is kept staged (and logged),
    /// so it is retried at the next start instead of silently vanishing; one that succeeds is consumed.</summary>
    public static async Task<bool> ApplyPendingAsync(BackupLocation location, TimeProvider time, ILogger logger, CancellationToken ct = default)
    {
        if (!File.Exists(location.PendingDatabasePath))
        {
            return false;
        }

        // Staged next to the database so the final move is a same-volume rename, whatever Backup__Path says.
        var swapPath = location.DatabasePath + ".restoring";
        try
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(location.DatabasePath))
            {
                await KeepPreRestoreBackupAsync(location, time, logger, ct);
            }

            File.Copy(location.PendingDatabasePath, swapPath, overwrite: true);
            // Anything still in the old database's log belongs to the database being replaced, and is in the
            // pre-restore backup.
            File.Delete(location.DatabasePath + "-wal");
            File.Delete(location.DatabasePath + "-shm");
            File.Move(swapPath, location.DatabasePath, overwrite: true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Applying the staged database restore failed; keeping the current database and the staged restore.");
            TryDelete(swapPath, logger);
            return false;
        }

        logger.LogWarning("Restored the database from a staged backup; the previous database is kept as a pre-restore backup.");
        RemovePendingFolder(location, logger);
        return true;
    }

    /// <summary>True when a staged restore replaced the Postgres database's contents. Call it after migrations, so the
    /// schema exists. As with SQLite, a failed restore stays staged and the data stays as it was; unlike SQLite, a current
    /// database that can't be snapshotted first blocks the restore, since there are no files to keep a copy of instead.
    /// <paramref name="keptBeforeUpgrade"/> says a pre-upgrade backup of the current data was written at this start (just
    /// before the migrations): that one is the safety net then, so no second snapshot of the same data is taken.</summary>
    public static async Task<bool> ApplyPendingToPostgresAsync(
        BackupLocation location, TimeProvider time, ILogger logger, bool keptBeforeUpgrade = false, CancellationToken ct = default)
    {
        if (!File.Exists(location.PendingDatabasePath))
        {
            return false;
        }

        Directory.CreateDirectory(location.Folder);
        var work = BackupArchive.CreateWorkFolder(location.Folder);
        try
        {
            // A working copy, since migrating the backup to the current schema writes to it.
            var copy = Path.Combine(work.FullName, BackupArchive.DatabaseEntryName);
            File.Copy(location.PendingDatabasePath, copy);
            // Before the pre-restore backup, so a backup Postgres would refuse anyway doesn't leave another full snapshot
            // behind at every start while it stays staged.
            await BackupDatabase.CheckRestorableIntoPostgresAsync(copy, location.ConnectionString, ct);
            if (!keptBeforeUpgrade)
            {
                await KeepPreRestoreBackupAsync(location, time, logger, ct);
            }
            var rows = await BackupDatabase.RestoreIntoPostgresAsync(copy, location.ConnectionString, ct);
            logger.LogWarning("Restored {Rows} rows from a staged backup; the previous database is kept as a {Kind} backup.",
                rows, BackupArchive.KindName(keptBeforeUpgrade ? BackupKind.PreUpgrade : BackupKind.PreRestore));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Applying the staged database restore failed; keeping the current database and the staged restore.");
            return false;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            work.Delete(recursive: true);
        }

        RemovePendingFolder(location, logger);
        return true;
    }

    private static void RemovePendingFolder(BackupLocation location, ILogger logger)
    {
        try
        {
            Directory.Delete(location.PendingFolder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not remove the staged restore folder {Folder}.", location.PendingFolder);
        }
    }

    /// <summary>Keeps what is about to be replaced: a pre-restore backup archive, or when SQLite can't read the
    /// database (the case where someone restores because it is damaged) a plain copy of its files in a
    /// <c>pre-restore-files-*</c> folder. Throws only when neither could be made (on Postgres, when the snapshot fails).</summary>
    internal static Task KeepPreRestoreBackupAsync(BackupLocation location, TimeProvider time, ILogger logger, CancellationToken ct) =>
        KeepBackupAsync(BackupKind.PreRestore, location, time, logger, ct);

    /// <summary>Keeps the database as it is before this build migrates it: a <c>pre-upgrade</c> backup archive (on
    /// SQLite, a plain copy of its files in a <c>pre-upgrade-files-*</c> folder if it can't be snapshotted). Written
    /// whether or not automatic backups are on. Returns where it was kept; throws when nothing could be kept, and then
    /// the database must not be migrated.</summary>
    public static Task<string> KeepPreUpgradeBackupAsync(BackupLocation location, TimeProvider time, ILogger logger, CancellationToken ct = default) =>
        KeepBackupAsync(BackupKind.PreUpgrade, location, time, logger, ct);

    private static async Task<string> KeepBackupAsync(BackupKind kind, BackupLocation location, TimeProvider time, ILogger logger, CancellationToken ct)
    {
        Directory.CreateDirectory(location.Folder);
        var work = BackupArchive.CreateWorkFolder(location.Folder);
        try
        {
            var snapshot = Path.Combine(work.FullName, BackupArchive.DatabaseEntryName);
            await BackupDatabase.SnapshotAsync(location, snapshot, ct);
            var manifest = await BuildManifestAsync(snapshot, time.GetUtcNow().UtcDateTime, ct);

            // Built in the scratch folder and moved, so an interrupted write never leaves a half archive in the list.
            var zip = Path.Combine(work.FullName, "backup.zip");
            await BackupArchive.CreateAsync(zip, snapshot, manifest, ct);
            var target = BackupService.UniquePath(location.Folder, kind, manifest.CreatedUtc);
            File.Move(zip, target);
            return target;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && location.Provider == DatabaseProvider.Sqlite)
        {
            var kindName = BackupArchive.KindName(kind);
            logger.LogWarning(ex, "Could not snapshot the current database; keeping a plain copy of its files as the {Kind} backup.", kindName);
            var copy = Directory.CreateDirectory(Path.Combine(location.Folder, $"{kindName}-files-{time.GetUtcNow().UtcDateTime:yyyyMMdd-HHmmss}"));
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                if (File.Exists(location.DatabasePath + suffix))
                {
                    File.Copy(location.DatabasePath + suffix, Path.Combine(copy.FullName, Path.GetFileName(location.DatabasePath) + suffix), overwrite: true);
                }
            }
            logger.LogWarning("The current database files were copied to {Folder}.", copy.FullName);
            return copy.FullName;
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    private static void TryDelete(string path, ILogger logger)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not remove {Path}.", path);
        }
    }

    /// <summary>The manifest for a database snapshot. Counts stay zero for a database too old or broken to count,
    /// since a backup of it is still worth keeping.</summary>
    internal static async Task<BackupManifest> BuildManifestAsync(string snapshotPath, DateTime createdUtc, CancellationToken ct)
    {
        var version = Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? "unknown";
        // A SemVer informational version carries the commit hash after '+'; the list shows just the release.
        version = version.Split('+')[0];
        try
        {
            var summary = await BackupDatabase.InspectAsync(snapshotPath, ct);
            return new BackupManifest(version, createdUtc, summary.MigrationId, summary.Movies, summary.Actors, summary.Tags, summary.Scenes);
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException)
        {
            return new BackupManifest(version, createdUtc, "", 0, 0, 0, 0);
        }
    }
}
