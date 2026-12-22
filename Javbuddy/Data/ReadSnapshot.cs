using System.Data;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Data;

/// <summary>Runs a split query on one snapshot of the database. A split query reads its rows and each of their collections in
/// separate statements; on Postgres another save can land between them, and EF Core then throws a
/// DbQueryConcurrencyException. SQLite needs nothing: the first statement is still open while the others run, which
/// keeps them on its snapshot.</summary>
public static class ReadSnapshot
{
    /// <summary>Runs <paramref name="read"/> in a repeatable-read transaction on Postgres. For a query with several
    /// collections or one inside another; one with a single collection uses <c>AsSingleQuery()</c> instead. Only for reading, and not inside a
    /// transaction (EF Core refuses a nested one).</summary>
    public static async Task<T> ReadSnapshotAsync<T>(this AppDbContext db, Func<Task<T>> read, CancellationToken ct = default)
    {
        if (!db.Database.IsNpgsql()) return await read();

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var result = await read();
        await transaction.CommitAsync(ct);
        return result;
    }
}
