using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Javbuddy.Data;

/// <summary>Whole-database SQLite upkeep that EF Core has no API for: refreshing the query planner's statistics and
/// rebuilding the file to reclaim the free pages deletes leave behind; and carrying the AUTOINCREMENT counters through a
/// backup.</summary>
public static class SqliteMaintenance
{
    private static readonly TimeSpan LogRetryDelay = TimeSpan.FromSeconds(1);

    /// <summary>Runs <c>PRAGMA optimize</c> over every table (0x10000), analyzing those whose statistics are missing
    /// or stale (0x02). Plain <c>optimize</c> only looks at tables this connection has queried, so on a fresh one it
    /// does nothing. SQLite caps each analysis, so it stays quick on a large table.</summary>
    public static Task OptimizeAsync(DatabaseFacade database, CancellationToken ct) =>
        database.ExecuteSqlRawAsync("PRAGMA optimize=0x10002;", ct);

    /// <summary>Rebuilds the database file without its free pages, then checkpoints the write-ahead log (which the
    /// rebuild runs through in WAL mode) and truncates it, so the space is returned to the disk. The saves that
    /// queued up during the rebuild run right after it, and the checkpoint one of them starts makes this one fail at once,
    /// so it's tried again for up to <paramref name="logWait"/>. Returns false when the log was in use all that time; it
    /// shrinks at a later checkpoint instead.
    /// The rebuild holds the write lock throughout: other writers wait only up to their command timeout, and a WAL-less
    /// database blocks readers too. Cancellation is only checked before it starts, so keep it to when it's worth it.</summary>
    public static async Task<bool> VacuumAsync(DatabaseFacade database, TimeSpan logWait, CancellationToken ct)
    {
        await database.ExecuteSqlRawAsync("VACUUM;", ct);

        await database.OpenConnectionAsync(ct);
        try
        {
            var waited = Stopwatch.StartNew();
            while (!await TryTruncateLogAsync(database, ct))
            {
                if (waited.Elapsed >= logWait) return false;
                await Task.Delay(LogRetryDelay, ct);
            }
            return true;
        }
        finally
        {
            await database.CloseConnectionAsync();
        }
    }

    private static async Task<bool> TryTruncateLogAsync(DatabaseFacade database, CancellationToken ct)
    {
        await using var command = database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
        await using var reader = await command.ExecuteReaderAsync(ct);
        // The first column is 1 when another connection blocked the checkpoint (0 on a database not in WAL mode).
        return !await reader.ReadAsync(ct) || reader.GetInt32(0) == 0;
    }

    /// <summary>The database's size in bytes (page count × page size), excluding the write-ahead log.</summary>
    public static async Task<long> GetSizeBytesAsync(DatabaseFacade database, CancellationToken ct) =>
        await database.SqlQueryRaw<long>("SELECT page_count * page_size AS \"Value\" FROM pragma_page_count(), pragma_page_size()")
            .SingleAsync(ct);

    /// <summary>The highest key each AUTOINCREMENT table has ever given out, by table name, which can be past the highest one
    /// still in it. A table that never had a row isn't listed, and neither is a counter that isn't a positive whole number:
    /// SQLite lets anyone write to the table it keeps them in, which has no types or unique key.</summary>
    public static async Task<IReadOnlyDictionary<string, long>> GetLastKeysAsync(DatabaseFacade database, CancellationToken ct) =>
        (await database.SqlQueryRaw<TableSequence>(
            "SELECT name AS \"Name\", seq AS \"Seq\" FROM sqlite_sequence "
            + "WHERE typeof(name) = 'text' AND typeof(seq) = 'integer' AND seq > 0").ToListAsync(ct))
        // Grouped here, not in SQL: names that differ there can read as the same string (invalid UTF-8).
        .GroupBy(s => s.Name, StringComparer.Ordinal)
        .ToDictionary(g => g.Key, g => g.Max(s => s.Seq), StringComparer.Ordinal);

    /// <summary>Raises the AUTOINCREMENT counters to at least <paramref name="lastKeys"/> (by table name), so a key that was
    /// given out before isn't given out again.</summary>
    public static async Task RaiseLastKeysAsync(DatabaseFacade database, IReadOnlyDictionary<string, long> lastKeys, CancellationToken ct)
    {
        foreach (var (table, last) in lastKeys)
        {
            // A table without rows so far has no counter to update yet; the table SQLite keeps them in has no unique key to upsert on.
            if (await database.ExecuteSqlAsync($"UPDATE sqlite_sequence SET seq = MAX(seq, {last}) WHERE name = {table}", ct) == 0)
            {
                await database.ExecuteSqlAsync($"INSERT INTO sqlite_sequence (name, seq) VALUES ({table}, {last})", ct);
            }
        }
    }

    private sealed record TableSequence(string Name, long Seq);

    /// <summary>The bytes taken by free pages, which <see cref="VacuumAsync"/> reclaims.</summary>
    public static async Task<long> GetFreeBytesAsync(DatabaseFacade database, CancellationToken ct) =>
        await database.SqlQueryRaw<long>("SELECT freelist_count * page_size AS \"Value\" FROM pragma_freelist_count(), pragma_page_size()")
            .SingleAsync(ct);
}
