using System.Data.Common;
using System.Globalization;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Fills and reads a database at any migration, for tests of an upgrade. It goes by the database's own columns, so
/// it also covers the ones this build no longer has, which its model can't write.</summary>
public static class OlderDatabase
{
    /// <summary>The id of every table's (first) seeded row: not 1, which a migration may have given a row of its own.</summary>
    private const int Id = 7;

    private static readonly DateTime Timestamp = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    /// <summary>Puts one row in every table this build still has, with a value in every column and every foreign key set
    /// (except one to its own table). A table that references itself gets a second row, which refers to the first.</summary>
    public static async Task SeedEveryTableAsync(AppDbContext db)
    {
        var columnsByTable = (await ColumnsAsync(db)).ToLookup(c => c.Table);
        foreach (var entityType in DatabaseCopier.TablesInInsertOrder(db.Model).Where(e => columnsByTable.Contains(e.GetTableName()!)))
        {
            var table = StoreObjectIdentifier.Table(entityType.GetTableName()!, entityType.GetSchema());
            var properties = entityType.GetProperties().ToDictionary(p => p.GetColumnName(table)!);
            var columns = columnsByTable[table.Name].Select(c => (c.Name, c.Type, c.MaxLength)).ToList();
            var rows = entityType.GetForeignKeys().Any(fk => fk.PrincipalEntityType == entityType) ? 2 : 1;
            for (var row = 0; row < rows; row++)
            {
                await InsertAsync(db, table.Name, columns, properties, row);
            }
        }
    }

    /// <summary>Lets this build's model write rows into an older database whose <c>Movies</c> still has the NOT NULL column
    /// <c>HasBrokenBFrames</c>, which the model no longer names: the column gets a default. Call it before the first row.</summary>
    public static async Task DefaultRemovedColumnsAsync(AppDbContext db)
    {
        // SQLite can't change a column's default, so there the (still empty) column is made anew.
        await db.Database.ExecuteSqlRawAsync(db.Database.IsSqlite()
            ? """
              ALTER TABLE "Movies" DROP COLUMN "HasBrokenBFrames";
              ALTER TABLE "Movies" ADD COLUMN "HasBrokenBFrames" INTEGER NOT NULL DEFAULT 0;
              """
            : """ALTER TABLE "Movies" ALTER COLUMN "HasBrokenBFrames" SET DEFAULT FALSE""");
    }

    private static async Task InsertAsync(
        AppDbContext db, string table, List<(string Name, string Type, int MaxLength)> columns, Dictionary<string, IProperty> properties, int row)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        for (var i = 0; i < columns.Count; i++)
        {
            DbParameter parameter;
            if (properties.TryGetValue(columns[i].Name, out var property))
            {
                var value = ValueFor(property, row);
                // Postgres enforced text lengths until 0.16.1.
                if (value is string text && text.Length > columns[i].MaxLength) value = text[..columns[i].MaxLength];
                parameter = property.GetRelationalTypeMapping().CreateParameter(command, $"@p{i}", value, property.IsNullable);
            }
            else
            {
                // A column a later migration drops.
                parameter = command.CreateParameter();
                parameter.ParameterName = $"@p{i}";
                parameter.Value = columns[i].Type switch { "INTEGER" => 1, "boolean" => true, _ => "dropped later" };
            }
            command.Parameters.Add(parameter);
        }
        command.CommandText = $"INSERT INTO \"{table}\" ({string.Join(", ", columns.Select(c => $"\"{c.Name}\""))}) "
            + $"VALUES ({string.Join(", ", columns.Select((_, i) => $"@p{i}"))})";
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Every table's rows, each as its values by column name.</summary>
    public static async Task<IReadOnlyDictionary<string, List<Dictionary<string, string?>>>> ReadEveryTableAsync(AppDbContext db)
    {
        var tables = new Dictionary<string, List<Dictionary<string, string?>>>();
        foreach (var columns in (await ColumnsAsync(db)).GroupBy(c => c.Table))
        {
            var names = columns.Select(c => c.Name).ToList();
            // A rebuild can put the columns in another order.
            var order = names.Contains("Id") ? "\"Id\"" : "1";
            var rows = new List<Dictionary<string, string?>>();
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = $"SELECT {string.Join(", ", names.Select(n => $"\"{n}\""))} FROM \"{columns.Key}\" ORDER BY {order}";
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add(names.Select((name, i) => (name, Value: reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture)))
                    .ToDictionary(c => c.name, c => c.Value));
            }
            tables[columns.Key] = rows;
        }
        return tables;
    }

    /// <summary>Every row is still there, with the value it had in every column both schemas have.</summary>
    public static void AssertKept(
        IReadOnlyDictionary<string, List<Dictionary<string, string?>>> before, IReadOnlyDictionary<string, List<Dictionary<string, string?>>> after)
    {
        foreach (var (table, rows) in before.Where(t => t.Value.Count > 0))
        {
            Assert.True(after.TryGetValue(table, out var kept), $"{table} is gone");
            Assert.True(rows.Count == kept.Count, $"{table} had {rows.Count} row(s) and has {kept.Count}");
            foreach (var (row, keptRow) in rows.Zip(kept))
            {
                foreach (var (column, value) in row.Where(c => keptRow.ContainsKey(c.Key)))
                {
                    Assert.True(value == keptRow[column], $"{table}.{column} was {value ?? "NULL"} and is {keptRow[column] ?? "NULL"}");
                }
            }
        }
    }

    private static object? ValueFor(IProperty property, int row)
    {
        if (property.IsForeignKey())
        {
            var ownTable = property.GetContainingForeignKeys().All(fk => fk.PrincipalEntityType == property.DeclaringType);
            return ownTable && row == 0 ? null : Id;
        }
        if (property.IsPrimaryKey() && property.ClrType == typeof(int))
        {
            return Id + row;
        }
        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        // Nothing here is what a new row or a new column gets by itself, so a value the upgrade loses is noticed.
        return type switch
        {
            _ when type == typeof(int) => Id,
            _ when type == typeof(long) => 7L,
            _ when type == typeof(double) => 7.5,
            _ when type == typeof(bool) => true,
            // Every start works this one out again from the code, so only the right key is kept.
            _ when type == typeof(string) && property.Name == nameof(DeletedMovie.CanonicalKey) =>
                CodeNormalization.GetCanonicalKey($"{nameof(DeletedMovie.Code)} of {property.DeclaringType.ShortName()}{(row == 0 ? "" : $" {row}")}"),
            _ when type == typeof(string) => $"{property.Name} of {property.DeclaringType.ShortName()}{(row == 0 ? "" : $" {row}")}",
            _ when type == typeof(DateTime) => Timestamp,
            _ when type == typeof(DateOnly) => DateOnly.FromDateTime(Timestamp),
            _ when type == typeof(Guid) => new Guid("11111111-2222-3333-4444-555555555555"),
            _ when type == typeof(List<string>) => new List<string> { "one", "two" },
            _ when type.IsEnum => Enum.GetValues(type).Cast<object>().Last(),
            _ when type.GetConstructor([]) is not null => Activator.CreateInstance(type),
            _ => throw new NotSupportedException($"Add a value for {type} ({property.DeclaringType.ShortName()}.{property.Name})."),
        };
    }

    private static async Task<List<(string Table, string Name, string Type, int MaxLength)>> ColumnsAsync(AppDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        // Neither lists a computed column that can't be written.
        command.CommandText = db.Database.IsSqlite()
            ? """
              SELECT t.name, c.name, c.type, NULL FROM sqlite_master t JOIN pragma_table_info(t.name) c
              WHERE t.type = 'table' AND t.name NOT LIKE 'sqlite\_%' ESCAPE '\' AND t.name NOT LIKE '\_\_EF%' ESCAPE '\'
              """
            : """
              SELECT table_name, column_name, data_type, character_maximum_length FROM information_schema.columns
              WHERE table_schema = 'public' AND is_generated = 'NEVER' AND table_name NOT LIKE '\_\_EF%' ORDER BY table_name, ordinal_position
              """;
        await using var reader = await command.ExecuteReaderAsync();
        var columns = new List<(string, string, string, int)>();
        while (await reader.ReadAsync())
        {
            columns.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? int.MaxValue : reader.GetInt32(3)));
        }
        return columns;
    }
}
