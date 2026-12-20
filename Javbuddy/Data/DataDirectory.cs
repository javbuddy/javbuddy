using Microsoft.Data.Sqlite;

namespace Javbuddy.Data;

/// <summary>
/// Where Javbuddy keeps the local files that belong with its database: backups, the r18.dev reference database.
/// With SQLite that's the database file's folder (as it always was); with Postgres there's no file, so it's
/// <c>Data:Path</c> (<c>/data</c> in Docker), falling back to the given base folder.
/// </summary>
public static class DataDirectory
{
    /// <summary>The full path of the SQLite database file, or null when the database is Postgres. A relative path is taken
    /// from <paramref name="baseDirectory"/> (the working directory when null, which is where SQLite opens it).</summary>
    public static string? SqliteDatabasePath(IConfiguration configuration, string? baseDirectory = null)
    {
        var provider = JavbuddyDatabase.GetProvider(configuration);
        if (provider != DatabaseProvider.Sqlite)
        {
            return null;
        }

        var dataSource = new SqliteConnectionStringBuilder(JavbuddyDatabase.GetConnectionString(configuration, provider)).DataSource;
        return FullPath(dataSource, baseDirectory);
    }

    /// <summary>The data folder: the SQLite file's folder, or <c>Data:Path</c> on Postgres. Relative paths are taken from
    /// <paramref name="baseDirectory"/> (the working directory when null).</summary>
    public static string Resolve(IConfiguration configuration, string? baseDirectory = null)
    {
        if (SqliteDatabasePath(configuration, baseDirectory) is { } databasePath)
        {
            return Path.GetDirectoryName(databasePath)!;
        }

        var configured = configuration["Data:Path"];
        var path = string.IsNullOrWhiteSpace(configured) ? "." : configured;
        return FullPath(path, baseDirectory);
    }

    private static string FullPath(string path, string? baseDirectory) =>
        Path.GetFullPath(baseDirectory is null || Path.IsPathRooted(path) ? path : Path.Combine(baseDirectory, path));
}
