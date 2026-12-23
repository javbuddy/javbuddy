using System.Text.RegularExpressions;

namespace Javbuddy.Services.Infrastructure;

/// <summary>The folders Javbuddy's temporary files are in: <paramref name="SqliteTmpDir"/> is <c>SQLITE_TMPDIR</c> (null when
/// unset), <paramref name="TempPath"/> the system temp folder.</summary>
public sealed record TempFolders(string? SqliteTmpDir, string TempPath)
{
    /// <summary>Those of this process's environment.</summary>
    public static TempFolders FromEnvironment() =>
        new(Environment.GetEnvironmentVariable(StartupTempFiles.SqliteTmpDirVariable), Path.GetTempPath());
}

/// <summary>Boot-time housekeeping for the temp directories: makes sure the folder named by
/// <c>SQLITE_TMPDIR</c> exists (SQLite silently falls back to <c>/tmp</c> when it doesn't, which would put
/// VACUUM's full temporary copy of the database back on the container's writable layer), and removes the
/// scratch folders and files Javbuddy creates (and SQLite's <c>etilqs_*</c> temp files) that a crash or kill
/// left behind. Only entries older than <see cref="MinAge"/> are removed, so another process sharing the
/// temp folder isn't disturbed; Library Maintenance removes those once they are older than <see cref="SweepAge"/>. Only the
/// exact names Javbuddy gives them count (<see cref="ScratchName"/>), so a backup saved to the temp folder
/// (<c>javbuddy-manual-….zip</c>) is left alone. Best effort: a failure is logged, never fatal.</summary>
public static partial class StartupTempFiles
{
    public const string SqliteTmpDirVariable = "SQLITE_TMPDIR";

    /// <summary>At startup, entries younger than this are left alone.</summary>
    public static readonly TimeSpan MinAge = TimeSpan.FromHours(1);

    /// <summary>While the app runs, entries younger than this are left alone. No job may still be using what is older: whole-video
    /// ffmpeg runs have no time limit and take hours, a trickplay run's folder also waits, empty, for the one slot such runs
    /// share, and the stills dialog keeps its frames for as long as it is open.</summary>
    public static readonly TimeSpan SweepAge = TimeSpan.FromDays(7);

    /// <summary>The folder SQLite writes its temporary files (VACUUM's copy of the database) to: <c>SQLITE_TMPDIR</c>
    /// when it names an existing folder, otherwise <paramref name="fallback"/> (the system temp folder).</summary>
    public static string SqliteTempPath(string? sqliteTmpDir, string fallback) =>
        !string.IsNullOrWhiteSpace(sqliteTmpDir) && Directory.Exists(sqliteTmpDir) ? sqliteTmpDir : fallback;

    /// <summary><see cref="SqliteTempPath(string?, string)"/> for this process's environment.</summary>
    public static string SqliteTempPath() =>
        SqliteTempPath(Environment.GetEnvironmentVariable(SqliteTmpDirVariable), Path.GetTempPath());

    /// <summary>Creates <paramref name="sqliteTmpDir"/> when set and sweeps it and <paramref name="tempPath"/>.
    /// Returns how many stale entries were removed.</summary>
    public static int Prepare(string? sqliteTmpDir, string tempPath, DateTime utcNow, ILogger logger)
    {
        var removed = 0;
        if (!string.IsNullOrWhiteSpace(sqliteTmpDir))
        {
            try
            {
                Directory.CreateDirectory(sqliteTmpDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not create {Variable} {Path}; SQLite falls back to the system temp folder", SqliteTmpDirVariable, sqliteTmpDir);
            }
        }

        removed += Sweep(new TempFolders(sqliteTmpDir, tempPath), MinAge, utcNow, logger);
        if (removed > 0)
            logger.LogInformation("Removed {Count} stale temp entries left by an earlier run", removed);
        return removed;
    }

    /// <summary>Removes the leftovers in both folders that nothing has written to for <paramref name="minAge"/>.
    /// <paramref name="inUse"/> is a path to keep whatever its age. Returns how many were removed.</summary>
    public static int Sweep(TempFolders folders, TimeSpan minAge, DateTime utcNow, ILogger logger, string? inUse = null)
    {
        var writtenBefore = utcNow - minAge;
        var removed = 0;
        if (!string.IsNullOrWhiteSpace(folders.SqliteTmpDir))
        {
            removed += SweepFolder(folders.SqliteTmpDir, SqliteTempName(), writtenBefore, logger, inUse);
        }

        string?[] scratchFolders = [folders.SqliteTmpDir, folders.TempPath];
        foreach (var folder in scratchFolders.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f!))).Distinct(StringComparer.Ordinal))
        {
            removed += SweepFolder(folder, ScratchName(), writtenBefore, logger, inUse);
            // Each run's own folder, not the one they share: another run may be about to add its own to that.
            var trickplay = new DirectoryInfo(Path.Combine(folder, TrickplayFolder));
            if (trickplay is { Exists: true, LinkTarget: null })
            {
                removed += SweepFolder(trickplay.FullName, RunFolderName(), writtenBefore, logger, inUse);
            }
        }
        return removed;
    }

    private static int SweepFolder(string folder, Regex name, DateTime writtenBefore, ILogger logger, string? inUse)
    {
        var removed = 0;
        try
        {
            if (!Directory.Exists(folder))
                return 0;
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos().Where(e => name.IsMatch(e.Name)))
            {
                try
                {
                    if (entry.FullName == inUse || LastWrite(entry) > writtenBefore)
                        continue;
                    // A symlink is unlinked, never followed: what it points at isn't ours to delete.
                    if (entry.LinkTarget is not null)
                        File.Delete(entry.FullName);
                    else if (entry is DirectoryInfo dir)
                        dir.Delete(recursive: true);
                    else
                        entry.Delete();
                    removed++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    logger.LogDebug(ex, "Could not remove stale temp entry {Path}", entry.FullName);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogDebug(ex, "Could not sweep temp folder {Path}", folder);
        }

        return removed;
    }

    /// <summary>When anything in the entry was last written: a folder's own time only changes as files come and go.</summary>
    private static DateTime LastWrite(FileSystemInfo entry)
    {
        var latest = entry.LastWriteTimeUtc;
        if (entry is not DirectoryInfo dir || entry.LinkTarget is not null) return latest;
        var all = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var inner in dir.EnumerateFileSystemInfos("*", all))
        {
            if (inner.LastWriteTimeUtc > latest) latest = inner.LastWriteTimeUtc;
        }
        return latest;
    }

    private const string TrickplayFolder = "javbuddy-trickplay";

    /// <summary>What Javbuddy creates in the temp folder besides <see cref="TrickplayFolder"/>, each with its own GUID: frames for a
    /// generated poster, extrafanart stills, ffmpeg's part list and chapters, an uploaded actor photo or clip, and the actor image
    /// staging folder (without a GUID in versions before 1.0). A new kind of temp file is added here.</summary>
    [GeneratedRegex(@"^javbuddy-(?:(?:frames|stills)-[0-9a-f]{32}|vr-merge-[0-9a-f]{32}\.(?:concat|metadata)\.txt|chapters-[0-9a-f]{32}\.metadata\.txt|actor-photo-[0-9a-f]{32}(?:\.[A-Za-z0-9]+)?|actor-image-staging(?:-[0-9a-f]{32})?)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ScratchName();

    [GeneratedRegex(@"^[0-9a-f]{32}\z", RegexOptions.CultureInvariant)]
    private static partial Regex RunFolderName();

    /// <summary>SQLite's own temp files, only looked for in the folder set aside for them.</summary>
    [GeneratedRegex(@"^etilqs_[A-Za-z0-9]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex SqliteTempName();
}
