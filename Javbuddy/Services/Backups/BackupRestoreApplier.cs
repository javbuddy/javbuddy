using System.Reflection;
using Javbuddy.Data;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace Javbuddy.Services.Backups;

/// <summary>Applies a restore staged by <see cref="BackupService.StageRestoreAsync"/> at startup. SQLite: swaps the file
/// in before migrations and before anything has the database open, because the file can't be replaced under a running
/// app's pooled connections. Postgres: after migrations, replaces every row in one transaction. Either way the database
/// being replaced is first kept as a <c>pre-restore</c> backup; if that or the restore fails, the current database stays
/// as it was. Also keeps the <c>pre-upgrade</c> backup <see cref="DatabaseStartup"/> takes before migrating.</summary>
public static class BackupRestoreApplier
{
    /// <summary>True when a staged restore replaced the SQLite database. A restore that fails is kept staged (and logged),
    /// so it is retried at the next start instead of silently vanishing; one that succeeds is consumed, and never applied
    /// again even if its files can't be deleted (<see cref="StagedRestore"/>). Throws only when
    /// the current database was moved aside and can't be put back (<see cref="DatabaseSetAsideException"/>, already logged),
    /// and then the app must not start: it would create an empty one in its place.</summary>
    public static async Task<bool> ApplyPendingAsync(
        BackupLocation location, TimeProvider time, ILogger logger,
        Func<string, (string Root, long Available)>? volumeOf = null, CancellationToken ct = default)
    {
        // Before anything else, so a start after an interrupted restore finds the database where it belongs.
        var leftoversGone = RecoverInterruptedSwap(location.DatabasePath, logger);
        if (!StagedRestore.IsPending(location))
        {
            if (StagedRestore.IsConsumed(location))
            {
                logger.LogWarning("An earlier start already applied the restore in {Folder}, so it isn't applied again.", location.PendingFolder);
                StagedRestore.RemoveFolder(location, logger);
            }
            return false;
        }

        // Next to the database so the final move is a same-volume rename, whatever Backup__Path says.
        var swapPath = location.SwapDatabasePath;
        string? keptAt = null;
        try
        {
            if (!leftoversGone)
            {
                throw new IOException($"The files an earlier restore set aside ({location.DatabasePath}{AsideSuffix}*) are in the way.");
            }
            if (!File.Exists(location.PendingDatabasePath))
            {
                // Claimed by a start that was stopped before the swap. Before its copy next to the database is deleted: that
                // copy tells it from one that was applied.
                StagedRestore.Unclaim(location);
            }
            // What a start killed partway through a restore left is as large as the database, and would count against the
            // room this attempt needs.
            BackupArchive.RemoveLeftoverWorkFolders(location.Folder, logger);
            TryDelete(swapPath, logger);
            ThrowIfNoRoomToApply(location, volumeOf);
            StagedRestore.ThrowIfNotClaimable(location);
            // The staged file rather than the copy of it, which is only made once the pre-restore backup's scratch files are
            // gone: the disk needn't have room for both.
            await ThrowIfNotUsableAsync(location.PendingDatabasePath, logger, ct);
            SqliteConnection.ClearAllPools();
            if (File.Exists(location.DatabasePath))
            {
                keptAt = (await KeepPreRestoreBackupAsync(location, time, logger, ct)).Path;
            }

            File.Copy(location.PendingDatabasePath, swapPath, overwrite: true);
            // On the disk before the current database makes way for it.
            StagedRestore.FlushToDisk(swapPath);
            StagedRestore.Claim(location);
            SwapIn(swapPath, location.DatabasePath, logger);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or DatabaseSetAsideException))
        {
            logger.LogError(ex, RestoreFailedMessage);
            // While it stays claimed, the copy next to the database is what says it wasn't applied.
            if (File.Exists(location.PendingDatabasePath) || TryUnclaim(location, logger))
            {
                TryDelete(swapPath, logger);
            }
            return false;
        }

        logger.LogWarning("Restored the database from a staged backup; the previous database is kept as a pre-restore backup.");
        StagedRestore.WriteLastRestore(
            location, new RestoredBackup(StagedRestore.ReadSource(location), keptAt, time.GetUtcNow().UtcDateTime) { Build = RestoredBackup.ThisBuild }, logger);
        StagedRestore.RemoveFolder(location, logger);
        return true;
    }

    private const string RestoreFailedMessage =
        "Applying the staged database restore failed; keeping the current database and the staged restore. It is tried again at the next "
        + "start, unless you cancel it on System > Backups.";

    private static bool TryUnclaim(BackupLocation location, ILogger logger)
    {
        try
        {
            StagedRestore.Unclaim(location);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not rename {Claimed} back to {Pending}.", location.ClaimedDatabasePath, location.PendingDatabasePath);
            return false;
        }
    }

    /// <summary>Checks the database at <paramref name="path"/> again, as staging did: it may have been damaged since, or a
    /// power cut may have left it empty, which SQLite would open as a database without any rows.</summary>
    private static async Task ThrowIfNotUsableAsync(string path, ILogger logger, CancellationToken ct)
    {
        // Left by a start killed during this check. The database itself was staged without a log.
        foreach (var suffix in SidecarSuffixes)
        {
            TryDelete(path + suffix, logger);
        }
        if (await BackupDatabase.ValidateAsync(path, ct) is { } error)
        {
            throw new InvalidDataException($"The staged database can't be used: {error}");
        }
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
    /// before the migrations): that one is the safety net then, so no second snapshot of the same data is taken.
    /// The restore is marked as applied just before the commit, so a start stopped in between doesn't apply it, and none
    /// applies it twice (<see cref="StagedRestore"/>).</summary>
    public static async Task<bool> ApplyPendingToPostgresAsync(
        BackupLocation location, TimeProvider time, ILogger logger, bool keptBeforeUpgrade = false,
        Func<string, (string Root, long Available)>? volumeOf = null, CancellationToken ct = default)
    {
        if (!StagedRestore.IsPending(location))
        {
            if (StagedRestore.IsConsumed(location))
            {
                logger.LogWarning("An earlier start already applied the restore in {Folder}, or was stopped while the database saved it, so it isn't "
                    + "applied again. If the library doesn't hold what the backup did, restore the backup again.", location.PendingFolder);
                StagedRestore.RemoveFolder(location, logger);
            }
            return false;
        }

        var claimed = false;
        Directory.CreateDirectory(location.Folder);
        // What a start killed partway through a restore left would count against the room this attempt needs.
        BackupArchive.RemoveLeftoverWorkFolders(location.Folder, logger);
        var work = BackupArchive.CreateWorkFolder(location.Folder);
        try
        {
            ThrowIfNoRoomToApply(location, volumeOf);
            StagedRestore.ThrowIfNotClaimable(location);
            // A working copy, since migrating the backup to the current schema writes to it.
            var copy = Path.Combine(work.FullName, BackupArchive.DatabaseEntryName);
            File.Copy(location.PendingDatabasePath, copy);
            // Before the pre-restore backup, so a backup Postgres would refuse anyway doesn't leave another full snapshot
            // behind at every start while it stays staged.
            await ThrowIfNotUsableAsync(copy, logger, ct);
            await BackupDatabase.CheckRestorableIntoPostgresAsync(copy, location.ConnectionString, ct);
            if (!keptBeforeUpgrade)
            {
                await KeepPreRestoreBackupAsync(location, time, logger, ct);
            }
            var rows = await BackupDatabase.RestoreIntoPostgresAsync(copy, location.ConnectionString, ct, beforeCommit: () =>
            {
                StagedRestore.Claim(location);
                claimed = true;
            });
            logger.LogWarning("Restored {Rows} rows from a staged backup; the previous database is kept as a {Kind} backup.",
                rows, BackupArchive.KindName(keptBeforeUpgrade ? BackupKind.PreUpgrade : BackupKind.PreRestore));
        }
        // Once claimed, only the commit can fail. An error the server answered with means nothing was saved; a lost connection
        // says nothing about that, so then the restore isn't tried again.
        catch (Exception ex) when (ex is not OperationCanceledException && claimed && ex is not PostgresException { InvariantSeverity: "ERROR" })
        {
            logger.LogError(ex, "The connection to PostgreSQL failed while it saved the staged database restore, so Javbuddy can't tell whether the "
                + "restore was applied, and won't apply it again. The previous database is kept as a {Kind} backup. If the library doesn't hold "
                + "what the backup did, restore the backup again.",
                BackupArchive.KindName(keptBeforeUpgrade ? BackupKind.PreUpgrade : BackupKind.PreRestore));
            return false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, RestoreFailedMessage);
            if (!File.Exists(location.PendingDatabasePath))
            {
                TryUnclaim(location, logger);
            }
            return false;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            work.Delete(recursive: true);
        }

        StagedRestore.RemoveFolder(location, logger);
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

    /// <summary>Keeps what is about to be replaced: a pre-restore backup archive, or when SQLite can't read the
    /// database (the case where someone restores because it is damaged) a plain copy of its files in a
    /// <c>pre-restore-files-*</c> folder. If an earlier attempt at the same staged restore made one that holds exactly what
    /// the new one would, that one is kept instead, so a restore that keeps failing doesn't add one at every start. Throws
    /// only when neither could be made (on Postgres, when the snapshot fails).</summary>
    private static async Task<KeptBackup> KeepPreRestoreBackupAsync(BackupLocation location, TimeProvider time, ILogger logger, CancellationToken ct)
    {
        var kept = await KeepBackupAsync(BackupKind.PreRestore, location, time, logger, ct);
        if (kept.Reused)
        {
            logger.LogInformation("The database hasn't changed since the last attempt at this restore, so the backup made then is used: {Path}.", kept.Path);
        }
        else
        {
            StagedRestore.WriteKeptBackup(location, kept.Path, logger);
        }
        return kept;
    }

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

    /// <summary>The backups that can stand in for a new one of <paramref name="kind"/> if they hold the same data, newest
    /// first: every pre-upgrade backup, but only the pre-restore backup made for the restore that is staged now. To undo a
    /// restore, people look for the backup made at that time.</summary>
    private static IEnumerable<string> ReusableBackups(BackupKind kind, BackupLocation location)
    {
        var backups = Directory.EnumerateFiles(location.Folder, "*.zip")
            .Where(path => BackupArchive.ParseKind(Path.GetFileName(path)) == kind)
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal);
        return kind == BackupKind.PreRestore
            ? backups.Where(path => Path.GetFileName(path) == StagedRestore.ReadKeptBackupName(location))
            : backups;
    }

    /// <summary><see cref="ReusableBackups"/>, for the plain copies that stand in for a backup.</summary>
    private static IEnumerable<string> ReusablePlainCopies(BackupKind kind, BackupLocation location)
    {
        var copies = Directory.EnumerateDirectories(location.Folder, $"{BackupArchive.KindName(kind)}-files-*")
            .OrderByDescending(Path.GetFileName, StringComparer.Ordinal);
        return kind == BackupKind.PreRestore
            ? copies.Where(path => Path.GetFileName(path) == StagedRestore.ReadKeptBackupName(location))
            : copies;
    }

    /// <summary>The newest of the <see cref="ReusableBackups"/> whose database holds the same data as
    /// <paramref name="snapshot"/>, or null. Each candidate is read to its end and compared page by page, so a damaged or
    /// incomplete archive never matches.</summary>
    private static async Task<string?> FindSameBackupAsync(BackupKind kind, BackupLocation location, string snapshot, ILogger logger, CancellationToken ct)
    {
        foreach (var path in ReusableBackups(kind, location))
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
            if (await FindSameBackupAsync(kind, location, snapshot, logger, ct) is { } same)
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
            if (await FindSamePlainCopyAsync(kind, location, logger, ct) is { } same)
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

    /// <summary>The newest of the <see cref="ReusablePlainCopies"/> that holds the same data as the database now, or null:
    /// <see cref="SnapshotComparer"/> says so of two databases without a write-ahead log, whose file is all there is, or every
    /// file is the same byte for byte, which also tells for a database too damaged to be recognised as one.</summary>
    private static async Task<string?> FindSamePlainCopyAsync(BackupKind kind, BackupLocation location, ILogger logger, CancellationToken ct)
    {
        static bool HasLog(string path) => new FileInfo(path + "-wal") is { Exists: true, Length: > 0 };

        if (!File.Exists(location.DatabasePath))
        {
            return null;
        }
        foreach (var folder in ReusablePlainCopies(kind, location))
        {
            var copy = Path.Combine(folder, Path.GetFileName(location.DatabasePath));
            if (!File.Exists(copy))
            {
                continue;
            }
            try
            {
                if (await HoldsSameFilesAsync(folder, location.DatabasePath, ct))
                {
                    return folder;
                }
                if (HasLog(copy) || HasLog(location.DatabasePath))
                {
                    continue;
                }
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

    /// <summary>True when the plain copy in <paramref name="folder"/> holds the database's files as they are now: the same
    /// ones, each the same byte for byte.</summary>
    private static async Task<bool> HoldsSameFilesAsync(string folder, string databasePath, CancellationToken ct)
    {
        var current = ((string[])["", .. SidecarSuffixes]).Select(suffix => databasePath + suffix).Where(File.Exists).ToList();
        if (!Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).ToHashSet().SetEquals(current.Select(Path.GetFileName)))
        {
            return false;
        }
        var pairs = current.Select(path => (Now: path, Copy: Path.Combine(folder, Path.GetFileName(path)))).ToList();
        if (pairs.Any(pair => new FileInfo(pair.Now).Length != new FileInfo(pair.Copy).Length))
        {
            return false;
        }
        foreach (var (now, copy) in pairs)
        {
            await using var first = File.OpenRead(now);
            await using var second = File.OpenRead(copy);
            if (!await SnapshotComparer.AreIdenticalAsync(first, second, ct))
            {
                return false;
            }
        }
        return true;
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

    internal static bool TryDelete(string path, ILogger logger)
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
