using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;

namespace Javbuddy.Data;

/// <summary>Whole-database PostgreSQL upkeep that EF Core has no API for: refreshing planner statistics, reporting the
/// size and server version, and emptying the tables and resetting their identity sequences around a restore. Table and
/// column names come from the EF model only, never from input.</summary>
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

    /// <summary>The connected server's version, e.g. <c>18.6</c>, without the build details some packages append
    /// (<c>18.6 (Debian 18.6-1.pgdg13+1)</c>). The server reports it on every new
    /// connection, so this runs no query and follows a server upgraded while the app runs. Npgsql's own
    /// <c>ServerVersion</c> doesn't: it is read once per process.</summary>
    public static async Task<string> GetServerVersionAsync(DatabaseFacade database, CancellationToken ct)
    {
        await database.OpenConnectionAsync(ct);
        try
        {
            return ((NpgsqlConnection)database.GetDbConnection()).PostgresParameters["server_version"].Split(' ')[0];
        }
        finally
        {
            await database.CloseConnectionAsync();
        }
    }

    /// <summary>Empties every table in the model in one statement (so foreign keys between them don't matter) and restarts
    /// their identity sequences. Run it inside the restore's transaction, so a failed restore leaves the data as it was.</summary>
    public static Task TruncateAllAsync(DatabaseFacade database, IModel model, CancellationToken ct)
    {
        var tables = model.GetEntityTypes().Select(e => Quote(e.GetTableName()!)).Distinct();
        // Built from the model's own (quoted) table names, never from input.
        var sql = $"TRUNCATE TABLE {string.Join(", ", tables)} RESTART IDENTITY CASCADE;";
        return database.ExecuteSqlRawAsync(sql, ct);
    }

    /// <summary>The highest key each identity column has ever given out, by table name, which can be past the highest one
    /// still in the table. A table whose sequence hasn't been used isn't listed.</summary>
    public static async Task<IReadOnlyDictionary<string, long>> GetLastKeysAsync(DatabaseFacade database, IModel model, CancellationToken ct)
    {
        var lastKeys = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (table, column, _) in IdentityColumns(model))
        {
            // Null for a sequence that hasn't been used. Built from the model's own names, never from input.
            var sql = "SELECT (SELECT last_value FROM pg_sequences WHERE format('%I.%I', schemaname, sequencename) = "
                + $"{SequenceOf(table, column)}) AS \"Value\"";
            if (await database.SqlQueryRaw<long?>(sql).SingleAsync(ct) is { } last)
            {
                lastKeys[table] = last;
            }
        }
        return lastKeys;
    }

    /// <summary>Moves every identity column's sequence past the largest key now in its table, since rows copied in with
    /// their original keys don't advance it, and the next insert would otherwise collide with one of them. A table with a
    /// higher key in <paramref name="lastKeys"/> (by table name) continues after that one, so the key of a row deleted
    /// before the backup isn't given to a new one; an empty table without one starts at 1.</summary>
    public static async Task ResetIdentitySequencesAsync(
        DatabaseFacade database, IModel model, CancellationToken ct, IReadOnlyDictionary<string, long>? lastKeys = null)
    {
        foreach (var (table, column, maxKey) in IdentityColumns(model))
        {
            // One the sequence can't take, or that would leave it no key to give, is only possible in a damaged backup.
            var given = lastKeys is not null && lastKeys.TryGetValue(table, out var key) && key > 0 && key < maxKey ? key : 0;
            // Built from the model's own names and a number, never from input. The last argument says the value has been
            // given out, so the next one follows it, and GetLastKeysAsync reads it back.
            var last = $"GREATEST(COALESCE(MAX({Quote(column)}), 0), {given.ToString(CultureInfo.InvariantCulture)})";
            var sql = $"SELECT setval({SequenceOf(table, column)}, GREATEST({last}, 1), {last} > 0) FROM {Quote(table)};";
            await database.ExecuteSqlRawAsync(sql, ct);
        }
    }

    private static IEnumerable<(string Table, string Column, long MaxKey)> IdentityColumns(IModel model) =>
        from entityType in model.GetEntityTypes()
        let key = entityType.FindPrimaryKey()?.Properties
        where key is [{ ValueGenerated: ValueGenerated.OnAdd }] && (key[0].ClrType == typeof(int) || key[0].ClrType == typeof(long))
        select (entityType.GetTableName()!, key[0].GetColumnName(), key[0].ClrType == typeof(int) ? int.MaxValue : long.MaxValue);

    /// <summary>The SQL for the name of a column's sequence. pg_get_serial_sequence parses its table argument as SQL (so
    /// it's quoted) and takes the column as a plain name.</summary>
    private static string SequenceOf(string table, string column) =>
        $"pg_get_serial_sequence('{Quote(table).Replace("'", "''")}', '{column.Replace("'", "''")}')";

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
}
