using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Javbuddy.Data;

/// <summary>Whole-database PostgreSQL upkeep that EF Core has no API for: refreshing planner statistics, reporting the
/// size, and emptying the tables and resetting their identity sequences around a restore. Table and column names come
/// from the EF model only, never from input.</summary>
public static class PostgresMaintenance
{
    /// <summary>Runs <c>VACUUM (ANALYZE)</c> over the database: marks dead rows' space reusable and refreshes the planner's
    /// statistics. Autovacuum does the same on its own schedule; this catches up after bulk changes. It doesn't block
    /// reads or writes, and tables the connecting role doesn't own are skipped by the server.</summary>
    public static Task VacuumAnalyzeAsync(DatabaseFacade database, CancellationToken ct) =>
        database.ExecuteSqlRawAsync("VACUUM (ANALYZE);", ct);

    /// <summary>The database's size on disk in bytes.</summary>
    public static async Task<long> GetSizeBytesAsync(DatabaseFacade database, CancellationToken ct) =>
        await database.SqlQueryRaw<long>("SELECT pg_database_size(current_database()) AS \"Value\"").SingleAsync(ct);

    /// <summary>Empties every table in the model in one statement (so foreign keys between them don't matter) and restarts
    /// their identity sequences. Run it inside the restore's transaction, so a failed restore leaves the data as it was.</summary>
    public static Task TruncateAllAsync(DatabaseFacade database, IModel model, CancellationToken ct)
    {
        var tables = model.GetEntityTypes().Select(e => Quote(e.GetTableName()!)).Distinct();
        // Built from the model's own (quoted) table names, never from input.
        var sql = $"TRUNCATE TABLE {string.Join(", ", tables)} RESTART IDENTITY CASCADE;";
        return database.ExecuteSqlRawAsync(sql, ct);
    }

    /// <summary>Moves every identity column's sequence past the largest key now in its table, since rows copied in with
    /// their original keys don't advance it, and the next insert would otherwise collide with one of them.</summary>
    public static async Task ResetIdentitySequencesAsync(DatabaseFacade database, IModel model, CancellationToken ct)
    {
        foreach (var entityType in model.GetEntityTypes())
        {
            if (entityType.FindPrimaryKey()?.Properties is not [{ ValueGenerated: ValueGenerated.OnAdd } key]
                || (key.ClrType != typeof(int) && key.ClrType != typeof(long)))
            {
                continue;
            }

            var table = Quote(entityType.GetTableName()!);
            var column = Quote(key.GetColumnName());
            // Built from the model's own names, never from input. pg_get_serial_sequence parses its table argument as SQL
            // (so it's quoted) and takes the column as a plain name.
            var sql = $"SELECT setval(pg_get_serial_sequence('{table.Replace("'", "''")}', '{key.GetColumnName().Replace("'", "''")}'), "
                + $"COALESCE(MAX({column}), 0) + 1, false) FROM {table};";
            await database.ExecuteSqlRawAsync(sql, ct);
        }
    }

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
}
