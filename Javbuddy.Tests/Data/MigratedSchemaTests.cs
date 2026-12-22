using System.Text.RegularExpressions;
using Javbuddy.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Data;

/// <summary>The other SQLite tests run on an <c>EnsureCreated()</c> schema, built from the model; users run on the
/// migrated one. This compares the two, so a hand-written <c>migrationBuilder.Sql</c> or an edited migration can't make
/// them drift apart unnoticed. SQLite only: the Postgres tests already run on a migrated database.</summary>
public sealed partial class MigratedSchemaTests
{
    [Fact]
    public void AMigratedDatabase_HasTheSchemaOfTheModel()
    {
        var migrated = Schema(context => context.Database.Migrate());
        var created = Schema(context => context.Database.EnsureCreated());

        // The comparison really reads what only the table SQL shows.
        Assert.Contains(created, line => line.Contains("COLLATE NOCASE", StringComparison.Ordinal));
        Assert.Contains(created, line => line.StartsWith("Movies.DateAdded ", StringComparison.Ordinal) && line.Contains(" AS (", StringComparison.Ordinal));
        // Compared as whole lists, so the failure shows every line that differs.
        Assert.True(
            migrated.SequenceEqual(created),
            "Only in the migrated database:\n" + string.Join("\n", migrated.Except(created))
            + "\nOnly in the model's:\n" + string.Join("\n", created.Except(migrated)));
    }

    /// <summary>One line per column, foreign key and index of a fresh database built by <paramref name="build"/>,
    /// sorted. Column order is left out, since a column added by a migration comes last in its table.</summary>
    private static List<string> Schema(Action<AppDbContext> build)
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection, JavbuddyDatabase.ConfigureSqlite).Options;
        using (var context = new AppDbContext(options))
        {
            build(context);
        }

        var lines = new List<string>();
        var tables = Query(connection, "SELECT name, sql FROM sqlite_master WHERE type = 'table' AND name NOT LIKE '\\_\\_EF%' ESCAPE '\\' AND name NOT LIKE 'sqlite\\_%' ESCAPE '\\'");
        foreach (var table in tables)
        {
            var (name, sql) = (table[0], table[1]);
            var definitions = Definitions(sql);
            foreach (var column in Query(connection, $"SELECT name, type, \"notnull\", pk, hidden FROM pragma_table_xinfo('{name}')"))
            {
                // Collations, generated expressions and AUTOINCREMENT only show in the table's SQL.
                var definition = definitions.Single(d => d.StartsWith($"\"{column[0]}\" ", StringComparison.Ordinal));
                // EF quotes the name (COLLATE "NOCASE"), a hand-written migration may not.
                var collation = Collation().Match(definition).Value.Replace("\"", "", StringComparison.Ordinal);
                var generated = Generated().Match(definition).Value;
                lines.Add($"{name}.{column[0]} {column[1]} notnull={column[2]} pk={column[3]} hidden={column[4]} {collation} {generated} autoincrement={definition.Contains("AUTOINCREMENT", StringComparison.Ordinal)}");
            }

            lines.AddRange(definitions.Where(d => d.Contains("CHECK", StringComparison.Ordinal)).Select(d => $"{name}: {d}"));
            lines.AddRange(Query(connection, $"SELECT \"table\", \"from\", \"to\", on_update, on_delete FROM pragma_foreign_key_list('{name}')")
                .Select(k => $"{name} foreign key {k[1]} -> {k[0]}.{k[2]} on update {k[3]} on delete {k[4]}"));

            foreach (var index in Query(connection, $"SELECT name, \"unique\", origin, partial FROM pragma_index_list('{name}')"))
            {
                var columns = Query(connection, $"SELECT name, \"desc\", coll FROM pragma_index_xinfo('{index[0]}') WHERE key = 1 ORDER BY seqno")
                    .Select(c => $"{c[0]} desc={c[1]} {c[2]}");
                var indexSql = Query(connection, $"SELECT coalesce(sql, '') FROM sqlite_master WHERE type = 'index' AND name = '{index[0]}'")[0][0];
                var where = indexSql.IndexOf(" WHERE ", StringComparison.OrdinalIgnoreCase) is var at and >= 0 ? indexSql[at..] : "";
                // The automatic indexes' numbers depend on the order of the table's constraints.
                var indexName = index[2] == "c" ? index[0] : "(automatic)";
                lines.Add($"{name} index {indexName} unique={index[1]} origin={index[2]} ({string.Join(", ", columns)}){where}");
            }
        }

        lines.AddRange(Query(connection, "SELECT type, name, sql FROM sqlite_master WHERE type IN ('view', 'trigger')").Select(r => string.Join(" ", r)));
        lines.Sort(StringComparer.Ordinal);
        return lines;
    }

    private static List<string[]> Query(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<string[]>();
        while (reader.Read())
        {
            rows.Add([.. Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetValue(i).ToString() ?? "")]);
        }
        return rows;
    }

    /// <summary>The comma-separated definitions inside a CREATE TABLE's parentheses.</summary>
    private static List<string> Definitions(string sql)
    {
        var definitions = new List<string>();
        var (depth, start) = (0, 0);
        for (var i = 0; i < sql.Length; i++)
        {
            if (sql[i] == '(' && depth++ == 0)
            {
                start = i + 1;
            }
            else if ((sql[i] == ')' && --depth == 0) || (sql[i] == ',' && depth == 1))
            {
                definitions.Add(sql[start..i].Trim());
                start = i + 1;
            }
        }
        return definitions;
    }

    [GeneratedRegex("COLLATE \"?\\w+\"?")]
    private static partial Regex Collation();

    [GeneratedRegex(@"\bAS \(.*\)( STORED| VIRTUAL)?", RegexOptions.Singleline)]
    private static partial Regex Generated();
}
