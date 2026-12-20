using Javbuddy.Data;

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
}
