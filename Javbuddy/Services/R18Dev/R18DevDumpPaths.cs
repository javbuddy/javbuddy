using Javbuddy.Data;
using Microsoft.Data.Sqlite;

namespace Javbuddy.Services.R18Dev;

/// <summary>Resolves the file path for the r18.dev dump's local SQLite side-database — a sibling of the main SQLite
/// database (<c>Javbuddy.db</c> → <c>Javbuddy.r18dev.db</c>), or <c>Javbuddy.r18dev.db</c> in the data folder
/// (<c>Data:Path</c>) when the main database is Postgres. Never referenced by the main AppDbContext; purely a
/// regenerable cache, so deleting it and re-importing is always safe.</summary>
public static class R18DevDumpPaths
{
    public static string GetDbPath(IConfiguration configuration)
    {
        if (DataDirectory.SqliteDatabasePath(configuration) is { } databasePath)
        {
            var fileName = Path.GetFileNameWithoutExtension(databasePath) + ".r18dev.db";
            return Path.Combine(Path.GetDirectoryName(databasePath) ?? ".", fileName);
        }

        return Path.Combine(DataDirectory.Resolve(configuration), "Javbuddy.r18dev.db");
    }

    /// <summary>A closed connection for reading the dump. Every pooled reader comes from here: pools are kept per
    /// connection string, so <see cref="ClearReadPool"/> only reaches connections made with this one.</summary>
    public static SqliteConnection CreateReadConnection(string dbPath) => new(new SqliteConnectionStringBuilder
    {
        DataSource = dbPath,
        Mode = SqliteOpenMode.ReadOnly,
    }.ToString());

    /// <summary>Closes the readers' idle connections (not those of other databases, unlike ClearAllPools), and the busy ones
    /// once they're done. A pooled connection keeps the file it opened, so without this a read would still see a dump that
    /// has been deleted or replaced.</summary>
    public static void ClearReadPool(string dbPath)
    {
        using var connection = CreateReadConnection(dbPath);
        SqliteConnection.ClearPool(connection);
    }
}
