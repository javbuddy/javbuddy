using System.Reflection;
using System.Text.Json;
using Javbuddy.Data;
using Microsoft.Data.Sqlite;

namespace Javbuddy.Services.Backups;

/// <summary>The files of a restore that waits for the next start, and how far it got. The staged database is renamed
/// (<see cref="Claim"/>) just before it replaces the current one, and only its first name starts a restore. So one that was
/// applied is never applied again, even when its folder can't be deleted. Renaming takes the same right to the folder as
/// deleting, so where the staged file can't be cleared away it isn't applied at all.</summary>
internal static class StagedRestore
{
    /// <summary>Whether a restore waits for a start: staged, or on SQLite claimed by a start that was stopped before the new
    /// database was in place. That one still has its copy next to the database, which the swap renames away.</summary>
    public static bool IsPending(BackupLocation location) =>
        File.Exists(location.PendingDatabasePath) || IsClaimUnfinished(location);

    /// <summary>Whether an earlier start applied the restore, but couldn't delete its files. On Postgres also when that start
    /// was stopped while it committed.</summary>
    public static bool IsConsumed(BackupLocation location) =>
        File.Exists(location.ClaimedDatabasePath) && !IsPending(location);

    private static bool IsClaimUnfinished(BackupLocation location) =>
        location.Provider == DatabaseProvider.Sqlite
        && File.Exists(location.ClaimedDatabasePath)
        && File.Exists(location.SwapDatabasePath);

    /// <summary>Throws when the staged file couldn't be claimed. For before the pre-restore backup, so a restore that can't be
    /// applied doesn't leave another backup behind at every start.</summary>
    public static void ThrowIfNotClaimable(BackupLocation location)
    {
        var probe = Path.Combine(location.PendingFolder, ".writable");
        try
        {
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw NotClaimable(location, ex);
        }
    }

    /// <summary>Marks the restore as applied. On the disk before it returns: the database can be on another one, and
    /// a power cut mustn't keep the restored database but lose the mark. Throws, with the restore still staged, when that fails.</summary>
    public static void Claim(BackupLocation location)
    {
        try
        {
            File.Move(location.PendingDatabasePath, location.ClaimedDatabasePath, overwrite: true);
            try
            {
                FlushToDisk(location.ClaimedDatabasePath);
            }
            catch (Exception)
            {
                Unclaim(location);
                throw;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw NotClaimable(location, ex);
        }
    }

    /// <summary>Stages a claimed restore again, when it is certain that it wasn't applied.</summary>
    public static void Unclaim(BackupLocation location) => File.Move(location.ClaimedDatabasePath, location.PendingDatabasePath);

    private static IOException NotClaimable(BackupLocation location, Exception inner) => new(
        $"Javbuddy can't change the files in {location.PendingFolder}, so it couldn't mark the restore as done and would apply it again "
        + "at every start. If you still want the restore, make that folder and the files in it writable for the user Javbuddy runs as. If you "
        + "don't, for example because an earlier start already applied it, delete the folder, or use Cancel restore on System > Backups.", inner);

    public static void FlushToDisk(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
        file.Flush(flushToDisk: true);
    }

    /// <summary>Deletes the staged database under either name; throws when one can't be. The claimed one goes first: with the
    /// other gone, an earlier unfinished restore would wait again. Last the copy next to the database that such a restore
    /// left, which by itself starts nothing.</summary>
    public static void Cancel(BackupLocation location, ILogger logger)
    {
        foreach (var path in new[] { location.ClaimedDatabasePath, location.PendingDatabasePath })
        {
            if (File.Exists(path)) File.Delete(path);
        }
        if (location.Provider == DatabaseProvider.Sqlite)
        {
            BackupRestoreApplier.TryDelete(location.SwapDatabasePath, logger);
        }
    }

    public static void RemoveFolder(BackupLocation location, ILogger logger)
    {
        try
        {
            if (Directory.Exists(location.PendingFolder)) Directory.Delete(location.PendingFolder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not remove the staged restore folder {Folder}. What is left in it isn't applied again; delete it by hand.",
                location.PendingFolder);
        }
    }

    private static string SourcePath(BackupLocation location) => Path.Combine(location.PendingFolder, "backup-name.txt");

    private static string KeptBackupPath(BackupLocation location) => Path.Combine(location.PendingFolder, "kept-backup.txt");

    /// <summary>Remembers the pre-restore backup made for this restore, so another attempt at it can use that one. Best effort:
    /// without it, that attempt makes a backup of its own.</summary>
    public static void WriteKeptBackup(BackupLocation location, string path, ILogger logger)
    {
        try
        {
            File.WriteAllText(KeptBackupPath(location), Path.GetFileName(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not note which backup was made before the staged restore.");
        }
    }

    /// <summary>The name of the backup an earlier attempt at this restore made, or null when there was none or it isn't known.
    /// The backup may be gone, damaged or out of date by now.</summary>
    public static string? ReadKeptBackupName(BackupLocation location)
    {
        try
        {
            return File.ReadAllText(KeptBackupPath(location));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Puts <paramref name="databasePath"/> in the pending folder as the staged restore of backup
    /// <paramref name="fileName"/>. An earlier restore's notes go first and the new name comes last, so a stop in between leaves
    /// a restore without a name rather than with another backup's.</summary>
    public static void Stage(BackupLocation location, string databasePath, string fileName, ILogger logger)
    {
        Directory.CreateDirectory(location.PendingFolder);
        File.Delete(SourcePath(location));
        File.Delete(KeptBackupPath(location));
        File.Move(databasePath, location.PendingDatabasePath, overwrite: true);
        // Of an earlier restore; the one just staged takes precedence over it either way.
        BackupRestoreApplier.TryDelete(location.ClaimedDatabasePath, logger);
        try
        {
            File.WriteAllText(SourcePath(location), fileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // It is staged, and the name only serves the log.
            logger.LogWarning(ex, "Could not note which backup is staged.");
            BackupRestoreApplier.TryDelete(SourcePath(location), logger);
        }
    }

    /// <summary>The file name of the staged backup, or null when it isn't known (one staged by an earlier version, or a stop just after staging).</summary>
    public static string? ReadSource(BackupLocation location)
    {
        try
        {
            return File.ReadAllText(SourcePath(location)) is { Length: > 0 } name ? name : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string LastRestorePath(BackupLocation location) => Path.Combine(location.Folder, ".last-restore.json");

    /// <summary>Remembers a SQLite restore until the restored database is migrated, since the starts after a failed migration
    /// have to name the right backups too. Best effort, as it only serves that message.</summary>
    public static void WriteLastRestore(BackupLocation location, RestoredBackup restored, ILogger logger)
    {
        try
        {
            File.WriteAllText(LastRestorePath(location), JsonSerializer.Serialize(restored));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not note which backup was restored.");
        }
    }

    /// <summary>The restore whose database this build still has to migrate, or null. A note that says nothing about the
    /// database that is there now is deleted: another build wrote it, or the database changed since the last start that
    /// failed to migrate it (an older version ran on it, or another one was put in its place).</summary>
    public static RestoredBackup? ReadLastRestore(BackupLocation location, ILogger logger)
    {
        RestoredBackup? note = null;
        try
        {
            if (!File.Exists(LastRestorePath(location))) return null;
            note = JsonSerializer.Deserialize<RestoredBackup>(File.ReadAllText(LastRestorePath(location)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Unreadable: deleted below.
        }
        if (location.Provider == DatabaseProvider.Sqlite && note?.Build == RestoredBackup.ThisBuild
            && (note.DatabaseStamp is null || note.DatabaseStamp == StampDatabase(location)))
        {
            return note;
        }
        ForgetLastRestore(location, logger);
        return null;
    }

    /// <summary>Tells whether the SQLite database was written to since: any other version of Javbuddy that starts on it does.
    /// Closes this process's connections first, which can still write when they close.</summary>
    public static string StampDatabase(BackupLocation location)
    {
        SqliteConnection.ClearAllPools();
        var file = new FileInfo(location.DatabasePath);
        var log = new FileInfo(location.DatabasePath + "-wal");
        return file.Exists ? $"{file.Length}:{file.LastWriteTimeUtc.Ticks}:{(log.Exists ? log.Length : 0)}" : "missing";
    }

    public static void ForgetLastRestore(BackupLocation location, ILogger logger) =>
        BackupRestoreApplier.TryDelete(LastRestorePath(location), logger);
}

/// <summary>A restored backup: its file name, if known, and where the database it replaced was kept, if there was one.</summary>
internal sealed record RestoredBackup(string? FileName, string? ReplacedKeptAt, DateTime RestoredUtc)
{
    public static string ThisBuild { get; } =
        typeof(RestoredBackup).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    /// <summary>The build that applied the restore. Null in a note without it, which then isn't used.</summary>
    public string? Build { get; init; }

    /// <summary><see cref="StagedRestore.StampDatabase"/> after the last start that failed to migrate the database; null while
    /// a start is at it, so also after one that was killed.</summary>
    public string? DatabaseStamp { get; init; }

    /// <summary>Why the app won't start when migrating the restored database failed. No pre-upgrade backup was made of it
    /// before the first attempt, so this names the backups that do help. A later attempt did make one,
    /// <paramref name="preUpgradeBackup"/>, which matters if the database was used in between.</summary>
    public string UpgradeFailedMessage(string? preUpgradeBackup) =>
        $"Upgrading the database that was restored {RestoredUtc:yyyy-MM-dd HH:mm} UTC from {FileName ?? "a backup"} failed, and it may be partly "
        + "upgraded. Fix the cause in the error below if it names one (for example a full disk) and start again. If it keeps failing, restore by hand "
        + (ReplacedKeptAt is null ? "" : $"the database from before the restore, kept at {ReplacedKeptAt}, or ")
        + $"{(FileName is null ? "the backup you restored" : FileName)} again, which also still works with the version of Javbuddy that made it. "
        + (preUpgradeBackup is null ? "" : $"If you have used Javbuddy since that restore, use the pre-upgrade backup instead, which holds the "
            + $"database as it was before this start: {preUpgradeBackup}. ")
        + "See \"Restoring by hand when Javbuddy won't start\" in docs/getting-started.md.";

    /// <summary>Why the app won't start when the database this start put in place can't be opened.</summary>
    public string CannotOpenMessage =>
        $"Javbuddy restored {FileName ?? "a backup"}, but can't open the restored database. "
        + (ReplacedKeptAt is null ? "" : $"The database it replaced is kept at {ReplacedKeptAt}. ")
        + DatabaseMigrations.CannotOpenAdvice;
}
