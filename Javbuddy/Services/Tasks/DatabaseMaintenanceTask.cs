using Javbuddy.Data;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Tasks;

/// <summary>Keeps the SQLite database healthy: refreshes the query planner's statistics, without which it guesses how
/// selective each index is, and vacuums the file to return the free pages that deleted rows leave behind (nothing
/// else ever shrinks it). The vacuum rewrites the whole file and holds the write lock meanwhile, so it only runs once
/// free pages make up a worthwhile share of the file (or when asked for, <see cref="Compact"/>), and waits
/// until no other background work is running, which waits for it in turn (<see cref="DatabaseMaintenanceGate"/>). On Postgres
/// it runs <c>VACUUM (ANALYZE)</c> instead, which makes the space reusable without locking anyone out or rewriting the files
/// (autovacuum also runs it on its own schedule).</summary>
public sealed class DatabaseMaintenanceTask(IDbContextFactory<AppDbContext> dbFactory, DatabaseMaintenanceGate maintenanceGate) : IScheduledTask
{
    private const double MinFreeShareToVacuum = 0.10;
    private static readonly TimeSpan WaitNoticeDelay = TimeSpan.FromSeconds(2);

    public const string TaskName = "Database Maintenance";

    public string Name => TaskName;

    public string Slug => "database-maintenance";

    public string Description => "Refreshes the database's query planner statistics and vacuums it to reclaim unused space.";

    public bool EntersMaintenanceGateItself => true;

    /// <summary>Set for System &gt; Tasks' "Compact database": this run vacuums however few pages are free, so that deleted
    /// data is no longer in the file, and fails when the disk has no room for it instead of skipping the vacuum. SQLite only.</summary>
    public bool Compact { get; set; }

    /// <summary>How long the vacuum keeps trying to empty the write-ahead log while other connections use it.</summary>
    public TimeSpan LogWait { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Maps a path to its volume's root and free bytes.</summary>
    public Func<string, (string Root, long Available)> VolumeOf { get; init; } = DiskSpaceGuard.VolumeOf;

    public TimeSpan GetInterval() => TimeSpan.FromDays(7);

    public async Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!db.Database.IsSqlite())
        {
            return await RunPostgresAsync(db, ct, progress);
        }

        progress.Report(new TaskProgress(0, 2, "Optimizing query planner statistics"));
        await SqliteMaintenance.OptimizeAsync(db.Database, ct);

        progress.Report(new TaskProgress(1, 2, "Vacuuming"));
        if (await FindReasonToSkipVacuumAsync(db, ct) is { } reason)
        {
            ThrowIfCompacting(reason);
            progress.Report(new TaskProgress(2, 2, "Vacuuming"));
            return $"optimized statistics, skipped vacuum{reason}";
        }

        using var access = await EnterExclusiveAsync(ct, progress);
        // The wait can take hours, over which free pages get reused and the disk fills up.
        if (await FindReasonToSkipVacuumAsync(db, ct) is { } laterReason)
        {
            ThrowIfCompacting(laterReason);
            progress.Report(new TaskProgress(2, 2, "Vacuuming"));
            return $"optimized statistics, skipped vacuum{laterReason}";
        }

        var sizeBefore = await SqliteMaintenance.GetSizeBytesAsync(db.Database, ct);
        var logTruncated = await SqliteMaintenance.VacuumAsync(db.Database, LogWait, ct);
        var sizeAfter = await SqliteMaintenance.GetSizeBytesAsync(db.Database, ct);
        progress.Report(new TaskProgress(2, 2, "Vacuuming"));

        var summary = $"optimized statistics, vacuumed {ByteSizeFormatter.Format(sizeBefore)} → {ByteSizeFormatter.Format(sizeAfter)}";
        if (logTruncated) return summary;
        return summary + (Compact
            ? "; the database was in use, so deleted data can still be in its files: compact it again to remove it"
            : "; the write-ahead log was in use and shrinks at its next checkpoint");
    }

    private void ThrowIfCompacting(string reason)
    {
        if (Compact) throw new InvalidOperationException($"The database was not compacted{reason}.");
    }

    private async Task<IDisposable> EnterExclusiveAsync(CancellationToken ct, IProgress<TaskProgress> progress)
    {
        var entering = maintenanceGate.EnterExclusiveAsync(ct);
        // Reported only once the wait outlasts the run's progress throttle, which would drop it right after the last report.
        if (await Task.WhenAny(entering, Task.Delay(WaitNoticeDelay, CancellationToken.None)) != entering)
        {
            progress.Report(new TaskProgress(1, 2, "Waiting for other background work to finish"));
        }
        var access = await entering;
        progress.Report(new TaskProgress(1, 2, "Vacuuming"));
        return access;
    }

    /// <summary>Why a vacuum isn't worth it or possible now, to follow "skipped vacuum" in the summary; null to go ahead.</summary>
    private async Task<string?> FindReasonToSkipVacuumAsync(AppDbContext db, CancellationToken ct)
    {
        var size = await SqliteMaintenance.GetSizeBytesAsync(db.Database, ct);
        var freeBytes = await SqliteMaintenance.GetFreeBytesAsync(db.Database, ct);
        if (!Compact && freeBytes < size * MinFreeShareToVacuum)
        {
            return $" ({ByteSizeFormatter.Format(freeBytes)} free of {ByteSizeFormatter.Format(size)})";
        }

        if (new SqliteConnectionStringBuilder(db.Database.GetConnectionString()).DataSource is { Length: > 0 } dataSource
            && dataSource != ":memory:"
            && FindDiskSpaceShortfall(size - freeBytes, Path.GetFullPath(dataSource), Path.GetFullPath(StartupTempFiles.SqliteTempPath()), VolumeOf) is { } shortfall)
        {
            // In quotes, so that the API can replace all of a path with spaces in it (RedactPaths).
            return $": it needs {ByteSizeFormatter.Format(shortfall.Needed)} free on \"{shortfall.Root}\", which has {ByteSizeFormatter.Format(shortfall.Available)}";
        }
        return null;
    }

    private static async Task<string> RunPostgresAsync(AppDbContext db, CancellationToken ct, IProgress<TaskProgress> progress)
    {
        progress.Report(new TaskProgress(0, 1, "Vacuuming and analyzing"));
        var sizeBefore = await PostgresMaintenance.GetSizeBytesAsync(db.Database, ct);
        // A large or bloated database takes longer than the 30-second default; cancelling the task still stops it.
        db.Database.SetCommandTimeout(0);
        await PostgresMaintenance.VacuumAnalyzeAsync(db.Database, ct);
        var sizeAfter = await PostgresMaintenance.GetSizeBytesAsync(db.Database, ct);
        progress.Report(new TaskProgress(1, 1, "Vacuuming and analyzing"));
        return $"vacuumed and analyzed the database ({ByteSizeFormatter.Format(sizeBefore)} → {ByteSizeFormatter.Format(sizeAfter)})";
    }

    /// <summary>The volume that lacks room for a vacuum of <paramref name="liveBytes"/> of data, or null when both have
    /// it. A vacuum writes a copy of the live pages to a temp file and, in WAL mode, all of them again to the log next
    /// to the database, so each volume needs the live size once per use (twice when they're the same one).
    /// <paramref name="availableSpace"/> maps a path to its volume's root and free bytes.</summary>
    public static (string Root, long Needed, long Available)? FindDiskSpaceShortfall(
        long liveBytes, string databasePath, string tempPath, Func<string, (string Root, long Available)> availableSpace)
    {
        var volumes = new[] { availableSpace(databasePath), availableSpace(tempPath) };
        return volumes
            .GroupBy(v => v.Root, StringComparer.Ordinal)
            .Select(g => (Root: g.Key, Needed: liveBytes * g.Count(), g.First().Available))
            .Where(v => v.Available < v.Needed)
            .Select(v => ((string, long, long)?)v)
            .FirstOrDefault();
    }
}
