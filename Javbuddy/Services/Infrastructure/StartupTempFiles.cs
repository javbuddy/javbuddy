namespace Javbuddy.Services.Infrastructure;

/// <summary>Boot-time housekeeping for the temp directories: makes sure the folder named by
/// <c>SQLITE_TMPDIR</c> exists (SQLite silently falls back to <c>/tmp</c> when it doesn't, which would put
/// VACUUM's full temporary copy of the database back on the container's writable layer), and removes the
/// <c>javbuddy-*</c> scratch folders and files (and SQLite's <c>etilqs_*</c> temp files) that a crash or kill
/// left behind. Only entries older than <see cref="MinAge"/> are removed, so another process sharing the
/// temp folder isn't disturbed. Best effort: a failure is logged, never fatal.</summary>
public static class StartupTempFiles
{
    public const string SqliteTmpDirVariable = "SQLITE_TMPDIR";

    /// <summary>Entries younger than this are left alone.</summary>
    public static readonly TimeSpan MinAge = TimeSpan.FromHours(1);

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

            removed += Sweep(sqliteTmpDir, "etilqs_*", utcNow, logger);
            removed += Sweep(sqliteTmpDir, "javbuddy-*", utcNow, logger);
        }

        if (!string.IsNullOrWhiteSpace(tempPath)
            && !string.Equals(Path.GetFullPath(tempPath), sqliteTmpDir is null ? null : Path.GetFullPath(sqliteTmpDir), StringComparison.Ordinal))
        {
            removed += Sweep(tempPath, "javbuddy-*", utcNow, logger);
        }

        if (removed > 0)
            logger.LogInformation("Removed {Count} stale temp entries left by an earlier run", removed);
        return removed;
    }

    private static int Sweep(string folder, string pattern, DateTime utcNow, ILogger logger)
    {
        var removed = 0;
        try
        {
            if (!Directory.Exists(folder))
                return 0;
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos(pattern))
            {
                try
                {
                    if (utcNow - entry.LastWriteTimeUtc < MinAge)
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
}
