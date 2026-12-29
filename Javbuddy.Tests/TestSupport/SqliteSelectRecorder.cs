using System.Data.Common;
using Javbuddy.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Records the SELECTs a test runs, to check their SQLite query plans.</summary>
internal sealed class SqliteSelectRecorder : DbCommandInterceptor
{
    public List<(string Sql, List<(string Name, object? Value)> Parameters)> Selects { get; } = [];

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        if (command.CommandText.StartsWith("SELECT", StringComparison.Ordinal))
        {
            Selects.Add((command.CommandText, [.. command.Parameters.Cast<DbParameter>().Select(p => (p.ParameterName, p.Value))]));
        }
        return ValueTask.FromResult(result);
    }

    /// <summary>Fails when a recorded SELECT reads a whole table, or when none of them reads one of the
    /// <paramref name="expectedTables"/>.</summary>
    public async Task AssertNoWholeTableReadAsync(AppDbContext db, params string[] expectedTables)
    {
        var selects = Selects.ToList();
        Assert.All(expectedTables, table => Assert.Contains(selects, s => s.Sql.Contains($"\"{table}\"", StringComparison.Ordinal)));

        foreach (var (sql, parameters) in selects)
        {
            var plan = await PlanAsync(db, sql, parameters);
            // A "virtual table" is json_each over the ids asked for. An automatic index is built from the whole table for one query.
            var wholeTables = plan.Where(step => step.StartsWith("MATERIALIZE", StringComparison.Ordinal)
                || step.Contains(" AUTOMATIC ", StringComparison.Ordinal)
                || (step.StartsWith("SCAN", StringComparison.Ordinal) && !step.Contains("VIRTUAL TABLE", StringComparison.Ordinal)));
            Assert.True(!wholeTables.Any(), $"SQLite reads a whole table:\n{string.Join('\n', plan)}\n\n{sql}");
        }
    }

    /// <summary>The steps SQLite takes for a recorded SELECT.</summary>
    public static async Task<List<string>> PlanAsync(AppDbContext db, string sql, List<(string Name, object? Value)> parameters)
    {
        await using var explain = ((SqliteConnection)db.Database.GetDbConnection()).CreateCommand();
        explain.CommandText = "EXPLAIN QUERY PLAN " + sql;
        foreach (var (name, value) in parameters) explain.Parameters.AddWithValue(name, value);
        var plan = new List<string>();
        await using var reader = await explain.ExecuteReaderAsync();
        while (await reader.ReadAsync()) plan.Add(reader.GetString(3));
        return plan;
    }
}
