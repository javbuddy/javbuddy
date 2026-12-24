using System.Reflection;
using Javbuddy.Data;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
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
    /// so it is retried at the next start instead of silently vanishing; one that succeeds is consumed. Throws only when
    /// the current database was moved aside and can't be put back (<see cref="DatabaseSetAsideException"/>, already logged),
    /// and then the app must not start: it would create an empty one in its place.</summary>
    public static async Task<bool> ApplyPendingAsync(
        BackupLocation location, TimeProvider time, ILogger logger,
        Func<string, (string Root, long Available)>? volumeOf = null, CancellationToken ct = default)
    {
        // Before anything else, so a start after an interrupted restore finds the database where it belongs.
        var leftoversGone = RecoverInterruptedSwap(location.DatabasePath, logger);
        if (!File.Exists(location.PendingDatabasePath))
        {
            return false;
        }

        // Staged next to the database so the final move is a same-volume rename, whatever Backup__Path says.
        var swapPath = location.DatabasePath + ".restoring";
        try
        {
            if (!leftoversGone)
            {
                throw new IOException($"The files an earlier restore set aside ({location.DatabasePath}{AsideSuffix}*) are in the way.");
            }
            // What a start killed partway through a restore left is as large as the database, and would count against the
            // room this attempt needs.
            BackupArchive.RemoveLeftoverWorkFolders(location.Folder, logger);
            TryDelete(swapPath, logger);
            ThrowIfNoRoomToApply(location, volumeOf);
            SqliteConnection.ClearAllPools();
            if (File.Exists(location.DatabasePath))
            {
                await KeepPreRestoreBackupAsync(location, time, logger, ct);
            }

            File.Copy(location.PendingDatabasePath, swapPath, overwrite: true);
            using (var staged = new FileStream(swapPath, FileMode.Open, FileAccess.ReadWrite))
            {
                // On the disk before the current database makes way for it.
                staged.Flush(flushToDisk: true);
            }
            SwapIn(swapPath, location.DatabasePath, logger);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or DatabaseSetAsideException))
        {
            logger.LogError(ex, "Applying the staged database restore failed; keeping the current database and the staged restore.");
            TryDelete(swapPath, logger);
            return false;
        }

        logger.LogWarning("Restored the database from a staged backup; the previous database is kept as a pre-restore backup.");
        RemovePendingFolder(location, logger);
        return true;
    }

    /// <summary>What the current database's files are renamed to while a restore replaces them.</summary>
    private const string AsideSuffix = ".replaced";

    private static readonly string[] SidecarSuffixes = ["-wal", "-shm"];

    /// <summary>Replaces the database with <paramref name="newPath"/>: its files are renamed out of the way, the write-ahead
    /// log with them (it can hold commits the main file doesn't), the new file is renamed in, and the old ones are deleted.
    /// If any rename fails, the old files go back and it throws. The main file is the first to move aside and the last to
    /// come back or be deleted, so while it is aside <see cref="RecoverInterruptedSwap"/> can tell how far a run that was
    /// killed got.</summary>
    public static void SwapIn(string newPath, string databasePath, ILogger logger)
    {
        try
        {
            foreach (var suffix in (string[])["", .. SidecarSuffixes])
            {
                if (File.Exists(databasePath + suffix))
                {
                    File.Move(databasePath + suffix, databasePath + AsideSuffix + suffix);
                }
            }
            File.Move(newPath, databasePath);
        }
        catch (Exception)
        {
            PutBack(databasePath, logger);
            throw;
        }
        DeleteAside(databasePath, logger);
    }

    /// <summary>Finishes or undoes a swap that a killed process left halfway. With the main file aside and none in its
    /// place, the new database never arrived, so the old one goes back; with one in its place, it did, and the old files
    /// (kept in the pre-restore backup) are deleted. False when some of those couldn't be deleted.</summary>
    private static bool RecoverInterruptedSwap(string databasePath, ILogger logger)
    {
        if (File.Exists(databasePath + AsideSuffix) && !File.Exists(databasePath))
        {
            PutBack(databasePath, logger);
            logger.LogWarning("Put the database back after a restore that was interrupted.");
            return true;
        }
        return DeleteAside(databasePath, logger);
    }

    private static void PutBack(string databasePath, ILogger logger)
    {
        try
        {
            foreach (var suffix in (string[])[.. SidecarSuffixes, ""])
            {
                if (File.Exists(databasePath + AsideSuffix + suffix))
                {
                    File.Move(databasePath + AsideSuffix + suffix, databasePath + suffix);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogCritical(ex, "Could not put the database back after a failed restore, so Javbuddy will not start: it would create an "
                + "empty one. Nothing is lost: the database is at {Aside}. Fix the cause and start again to have it put back, or do it by hand: "
                + "rename {Aside}-wal (if it exists) to {Database}-wal, then {Aside} to {Database}.",
                databasePath + AsideSuffix, databasePath + AsideSuffix, databasePath, databasePath + AsideSuffix, databasePath);
            throw new DatabaseSetAsideException(databasePath + AsideSuffix, ex);
        }
    }

    /// <summary>Sidecars first: one left without its main file would be taken for part of a later swap.</summary>
    private static bool DeleteAside(string databasePath, ILogger logger) =>
        SidecarSuffixes.All(suffix => TryDelete(databasePath + AsideSuffix + suffix, logger))
        && TryDelete(databasePath + AsideSuffix, logger);

    /// <summary>The database is still where <see cref="SwapIn"/> set it aside, so there is none to start with.</summary>
    internal sealed class DatabaseSetAsideException(string path, Exception inner)
        : IOException($"The database could not be put back from {path} after a failed restore.", inner);

    /// <summary>True when a staged restore replaced the Postgres database's contents. Call it after migrations, so the
    /// schema exists. As with SQLite, a failed restore stays staged and the data stays as it was; unlike SQLite, a current
    /// database that can't be snapshotted first blocks the restore, since there are no files to keep a copy of instead.
    /// <paramref name="keptBeforeUpgrade"/> says a pre-upgrade backup of the current data was written at this start (just
    /// before the migrations): that one is the safety net then, so no second snapshot of the same data is taken.</summary>
    public static async Task<bool> ApplyPendingToPostgresAsync(
        BackupLocation location, TimeProvider time, ILogger logger, bool keptBeforeUpgrade = false,
        Func<string, (string Root, long Available)>? volumeOf = null, CancellationToken ct = default)
    {
        if (!File.Exists(location.PendingDatabasePath))
        {
            return false;
        }

        Directory.CreateDirectory(location.Folder);
        // What a start killed partway through a restore left would count against the room this attempt needs.
        BackupArchive.RemoveLeftoverWorkFolders(location.Folder, logger);
        var work = BackupArchive.CreateWorkFolder(location.Folder);
        try
        {
            ThrowIfNoRoomToApply(location, volumeOf);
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

    /// <summary>Before the pre-restore backup, so a restore that can't fit doesn't leave another backup behind at every start
    /// while it stays staged.</summary>
    private static void ThrowIfNoRoomToApply(BackupLocation location, Func<string, (string Root, long Available)>? volumeOf)
    {
        var size = new FileInfo(location.PendingDatabasePath).Length;
        if (FindRestoreSpaceShortfall(location, size, staged: true, volumeOf ?? DiskSpaceGuard.VolumeOf) is { } shortfall)
        {
            throw new IOException(shortfall);
        }
    }

    /// <summary>Why the disk has too little room to restore a database of <paramref name="databaseBytes"/>, or null. Counts
    /// everything up to the end of the restore at the next start, where running out would only show in the log: the staged
    /// database (unless it is <paramref name="staged"/> already), then on SQLite the snapshot of the current database for the
    /// pre-restore backup, and after it the copy next to the database; on Postgres the working copy. It is the least a restore
    /// needs: how far the pre-restore backup compresses, and the size of a Postgres database's snapshot, aren't known.
    /// Staging over an earlier restore frees that one's space, but only once the new one is unpacked.</summary>
    internal static string? FindRestoreSpaceShortfall(
        BackupLocation location, long databaseBytes, bool staged, Func<string, (string Root, long Available)> volumeOf)
    {
        const string purpose = "to restore this backup";
        var replaced = new FileInfo(location.PendingDatabasePath) is { Exists: true } earlier ? earlier.Length : 0;
        long InBackupFolder(long atStartup) =>
            staged ? atStartup : databaseBytes + Math.Max(0, atStartup - replaced);

        if (location.Provider != DatabaseProvider.Sqlite)
        {
            return FindShortfall(location.Folder, InBackupFolder(databaseBytes), purpose, volumeOf);
        }

        var snapshot = SqliteFilesSize(location);
        var databaseFolder = Path.GetDirectoryName(Path.GetFullPath(location.DatabasePath))!;
        return volumeOf(RealPath(location.Folder)).Root == volumeOf(RealPath(databaseFolder)).Root
            ? FindShortfall(location.Folder, InBackupFolder(Math.Max(snapshot, databaseBytes)), purpose, volumeOf)
            : FindShortfall(location.Folder, InBackupFolder(snapshot), purpose, volumeOf)
                ?? FindShortfall(databaseFolder, databaseBytes, purpose, volumeOf);
    }

    /// <summary>Says how much is needed where when the volume of <paramref name="folder"/> has less than
    /// <paramref name="needed"/> bytes free, else null.</summary>
    internal static string? FindShortfall(
        string folder, long needed, string purpose, Func<string, (string Root, long Available)> volumeOf)
    {
        var (root, available) = volumeOf(RealPath(folder));
        return available >= needed ? null
            : $"Not enough free disk space {purpose}: it needs at least {ByteSizeFormatter.Format(needed)} free on {root} "
                + $"(the volume holding {folder}), which has {ByteSizeFormatter.Format(available)}.";
    }

    /// <summary>The folder with the links in its path followed, such as a data folder linked to another disk, so that disk is
    /// measured. The folder itself needn't exist yet. Best effort: the path as given when a link can't be read.</summary>
    private static string RealPath(string folder)
    {
        var path = Path.GetFullPath(folder);
        try
        {
            for (var part = path; part is not null; part = Path.GetDirectoryName(part))
            {
                if (Directory.Exists(part) && Directory.ResolveLinkTarget(part, returnFinalTarget: true) is { } target)
                {
                    // The target's own path can go through links too.
                    return RealPath(Path.Combine(target.FullName, Path.GetRelativePath(part, path)));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return path;
    }

    private static long SqliteFilesSize(BackupLocation location) =>
        new[] { "", "-wal" }
            .Select(suffix => new FileInfo(location.DatabasePath + suffix))
            .Where(file => file.Exists)
            .Sum(file => file.Length);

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
    /// whether or not automatic backups are on. If a <c>pre-upgrade</c> backup already holds exactly what the new one
    /// would (an upgrade that keeps failing), that one is kept instead. Returns where it was kept; throws when nothing
    /// could be kept, and then the database must not be migrated.</summary>
    public static Task<KeptBackup> KeepPreUpgradeBackupAsync(BackupLocation location, TimeProvider time, ILogger logger, CancellationToken ct = default)
    {
        // Nothing else would when every start is killed while it writes the backup: they'd pile up until the disk is full.
        BackupArchive.RemoveLeftoverWorkFolders(location.Folder, logger);
        ThrowIfNoRoomForSqliteBackup(location, DiskSpaceGuard.VolumeOf);
        return KeepBackupAsync(BackupKind.PreUpgrade, location, time, logger, ct);
    }

    /// <summary>Throws, saying how much is needed where, when the backup folder's volume has less free space than the
    /// SQLite database's files take, the least a snapshot of them needs; rather than filling the disk partway through it.
    /// A Postgres database's size says little about its SQLite snapshot's, so it isn't checked.
    /// <paramref name="volumeOf"/> maps a path to its volume's root and free bytes.</summary>
    public static void ThrowIfNoRoomForSqliteBackup(BackupLocation location, Func<string, (string Root, long Available)> volumeOf)
    {
        if (location.Provider != DatabaseProvider.Sqlite)
        {
            return;
        }
        if (FindShortfall(location.Folder, SqliteFilesSize(location), "for the backup", volumeOf) is { } shortfall)
        {
            throw new IOException(shortfall);
        }
    }

    /// <summary>The newest pre-upgrade backup whose database holds the same data as <paramref name="snapshot"/>, or null.
    /// Each candidate is read to its end and compared page by page, so a damaged or incomplete archive never matches.</summary>
    private static async Task<string?> FindSamePreUpgradeBackupAsync(string folder, string snapshot, ILogger logger, CancellationToken ct)
    {
        var candidates = Directory.EnumerateFiles(folder, "*.zip")
            .Where(path => BackupArchive.ParseKind(Path.GetFileName(path)) == BackupKind.PreUpgrade)
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal);
        foreach (var path in candidates)
        {
            try
            {
                if (await BackupArchive.HoldsSameDatabaseAsync(path, snapshot, ct))
                {
                    return path;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
            {
                logger.LogWarning(ex, "Could not read the earlier backup {Path}; it won't be reused.", path);
            }
        }
        return null;
    }

    private static async Task<KeptBackup> KeepBackupAsync(BackupKind kind, BackupLocation location, TimeProvider time, ILogger logger, CancellationToken ct)
    {
        Directory.CreateDirectory(location.Folder);
        var work = BackupArchive.CreateWorkFolder(location.Folder);
        try
        {
            var snapshot = Path.Combine(work.FullName, BackupArchive.DatabaseEntryName);
            await BackupDatabase.SnapshotAsync(location, snapshot, ct);
            if (kind == BackupKind.PreUpgrade && await FindSamePreUpgradeBackupAsync(location.Folder, snapshot, logger, ct) is { } same)
            {
                return new KeptBackup(same, Reused: true);
            }
            var manifest = await BuildManifestAsync(snapshot, time.GetUtcNow().UtcDateTime, ct);

            // Built in the scratch folder and moved, so an interrupted write never leaves a half archive in the list.
            var zip = Path.Combine(work.FullName, "backup.zip");
            await BackupArchive.CreateAsync(zip, snapshot, manifest, ct);
            var target = BackupService.UniquePath(location.Folder, kind, manifest.CreatedUtc);
            File.Move(zip, target);
            return new KeptBackup(target, Reused: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && location.Provider == DatabaseProvider.Sqlite)
        {
            var kindName = BackupArchive.KindName(kind);
            logger.LogWarning(ex, "Could not snapshot the current database; keeping a plain copy of its files as the {Kind} backup.", kindName);
            // Closes this process's connections, so the write-ahead log is in the main file where it can be.
            SqliteConnection.ClearAllPools();
            if (kind == BackupKind.PreUpgrade && await FindSamePlainCopyAsync(location, logger, ct) is { } same)
            {
                return new KeptBackup(same, Reused: true);
            }
            var copy = Directory.CreateDirectory(Path.Combine(location.Folder, $"{kindName}-files-{time.GetUtcNow().UtcDateTime:yyyyMMdd-HHmmss}"));
            try
            {
                foreach (var suffix in new[] { "", "-wal", "-shm" })
                {
                    if (File.Exists(location.DatabasePath + suffix))
                    {
                        File.Copy(location.DatabasePath + suffix, Path.Combine(copy.FullName, Path.GetFileName(location.DatabasePath) + suffix), overwrite: true);
                    }
                }
            }
            catch (Exception)
            {
                // Half a copy (a full disk) is no backup, and each restart would leave another.
                TryDeleteFolder(copy.FullName, logger);
                throw;
            }
            logger.LogWarning("The current database files were copied to {Folder}.", copy.FullName);
            return new KeptBackup(copy.FullName, Reused: false);
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    /// <summary>The newest plain copy an earlier start kept that holds the same data as the database now, or null. Only
    /// compares databases without a write-ahead log, whose file is all there is.</summary>
    private static async Task<string?> FindSamePlainCopyAsync(BackupLocation location, ILogger logger, CancellationToken ct)
    {
        static bool HasLog(string path) => new FileInfo(path + "-wal") is { Exists: true, Length: > 0 };

        if (!File.Exists(location.DatabasePath) || HasLog(location.DatabasePath))
        {
            return null;
        }
        foreach (var folder in Directory.EnumerateDirectories(location.Folder, $"{BackupArchive.KindName(BackupKind.PreUpgrade)}-files-*")
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal))
        {
            var copy = Path.Combine(folder, Path.GetFileName(location.DatabasePath));
            if (!File.Exists(copy) || HasLog(copy))
            {
                continue;
            }
            try
            {
                await using var first = File.OpenRead(copy);
                await using var second = File.OpenRead(location.DatabasePath);
                if (first.Length == second.Length && await SnapshotComparer.HoldSameDataAsync(first, second, ct))
                {
                    return folder;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not compare the database with the earlier copy in {Path}; it won't be reused.", folder);
            }
        }
        return null;
    }

    private static void TryDeleteFolder(string path, ILogger logger)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not remove {Path}.", path);
        }
    }

    private static bool TryDelete(string path, ILogger logger)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not remove {Path}.", path);
            return false;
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

/// <summary>Where the database was kept, and whether that is a backup an earlier start made.</summary>
public sealed record KeptBackup(string Path, bool Reused);
