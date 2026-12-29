using Javbuddy.Data;

namespace Javbuddy.Services.Backups;

/// <summary>Which database is backed up and where its backups are kept. Backups default to a <c>backups</c> folder in the
/// data folder (next to the SQLite file, or <c>Data:Path</c> with Postgres; the <c>/data</c> volume in Docker);
/// <c>Backup__Path</c> moves them. <see cref="DatabasePath"/> is the SQLite file, and empty with Postgres.</summary>
public sealed record BackupLocation(string Folder, string DatabasePath, string ConnectionString, DatabaseProvider Provider = DatabaseProvider.Sqlite)
{
    /// <summary>Where a restore waits, hidden from the backup list, until the next startup applies it.</summary>
    public string PendingFolder => Path.Combine(Folder, ".restore-pending");

    public string PendingDatabasePath => Path.Combine(PendingFolder, BackupArchive.DatabaseEntryName);

    /// <summary>What <see cref="PendingDatabasePath"/> is renamed to when a start applies it (<see cref="StagedRestore"/>).</summary>
    public string ClaimedDatabasePath => PendingDatabasePath + ".applying";

    /// <summary>SQLite: the copy of the staged database next to the current one, from where it is renamed into place.</summary>
    public string SwapDatabasePath => DatabasePath + ".restoring";

    public static BackupLocation Resolve(IConfiguration configuration)
    {
        var provider = JavbuddyDatabase.GetProvider(configuration);
        var connectionString = JavbuddyDatabase.GetConnectionString(configuration, provider);
        // SQLite opens a relative path against the working directory, so that's what the database path means.
        var databasePath = DataDirectory.SqliteDatabasePath(configuration) ?? "";
        var configured = configuration["Backup:Path"];
        var folder = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(DataDirectory.Resolve(configuration), "backups")
            : Path.GetFullPath(configured);
        return new BackupLocation(folder, databasePath, connectionString, provider);
    }
}
