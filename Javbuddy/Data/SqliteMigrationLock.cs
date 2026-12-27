using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Javbuddy.Data;

/// <summary>Keeps two Javbuddy processes from migrating one SQLite database at once, and clears the lock a killed one left.
/// EF Core's own lock is a row it commits to <c>__EFMigrationsLock</c> before migrating and deletes afterwards. A process
/// killed in between leaves it there, and every later <c>Migrate</c> then waits for it for good, without logging anything.
/// The row holds only the time it was taken, which can't tell a dead holder from a live one: a migration of a large
/// database may take long, and the clock may have been changed or belong to another machine. So its age is only logged, and
/// two locks the operating system drops when their process dies decide instead:
/// <list type="number">
/// <item>The lock file (<see cref="FileSuffix"/>), held here from before the check until the migrations are done. While this
/// process holds it, no other process of a version that has this class is migrating.</item>
/// <item>SQLite's own locks, for older versions, which don't know the file. In WAL mode, which Javbuddy uses, every open
/// connection holds one, so the row is only cleared once no other process has the database open. In the other journal
/// modes only a transaction does, and a migration is outside one for an instant between two, so the row must also stay
/// unchanged and the database unused for <see cref="QuietProbes"/> probes in a row.</item>
/// </list>
/// Both need working file locks, which SQLite itself needs too. Postgres has no such problem: EF Core locks the history table
/// inside the migration's transaction there, which ends with the connection.</summary>
public sealed class SqliteMigrationLock : IDisposable
{
    /// <summary>Added to the database's file name. The file is empty and stays: deleting it on release would let a waiting
    /// process lock the deleted file while a third one locks its replacement.</summary>
    public const string FileSuffix = ".migrating";

    private const int QuietProbes = 5;
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LogInterval = TimeSpan.FromMinutes(1);

    private readonly DatabaseFacade _database;
    private readonly string? _connectionString;
    private readonly FileStream? _file;
    private readonly TimeProvider _time;

    private SqliteMigrationLock(DatabaseFacade database, string? connectionString, FileStream? file, TimeProvider time)
    {
        _database = database;
        _connectionString = connectionString;
        _file = file;
        _time = time;
    }

    /// <summary>Takes the lock file, waiting (and saying so in the log) while another process has it. Does nothing for a
    /// database that isn't a SQLite file. When the file can't be opened at all it goes on without, and
    /// <see cref="ClearLeftoverAsync"/> then won't clear anything.</summary>
    public static async Task<SqliteMigrationLock> AcquireAsync(DatabaseFacade database, ILogger logger, TimeProvider time, CancellationToken ct = default)
    {
        if (!database.IsSqlite())
        {
            return new SqliteMigrationLock(database, null, null, time);
        }
        var connection = new SqliteConnectionStringBuilder(database.GetConnectionString());
        // A URI is only used for in-memory databases: the rest of the app takes the data source for a path.
        if (connection.DataSource is "" or ":memory:" || connection.Mode == SqliteOpenMode.Memory
            || connection.DataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return new SqliteMigrationLock(database, null, null, time);
        }

        var path = Path.GetFullPath(connection.DataSource) + FileSuffix;
        var waiting = new WaitLog(time);
        while (true)
        {
            try
            {
                var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return new SqliteMigrationLock(database, connection.ConnectionString, file, time);
            }
            catch (IOException ex) when (IsHeldByAnother(ex))
            {
                if (waiting.IsDue())
                {
                    logger.LogWarning(
                        "Another Javbuddy process is preparing or upgrading this database (it holds {LockFile}). Waiting for it to finish.", path);
                }
                await Task.Delay(ProbeInterval, time, ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not open {LockFile}, which keeps two Javbuddy processes from upgrading the database at once.", path);
                return new SqliteMigrationLock(database, connection.ConnectionString, null, time);
            }
        }
    }

    /// <summary>Clears EF Core's lock if a killed process left it. While its holder still seems to be migrating, waits for it
    /// and says so in the log. False, after logging why, when the lock is there but can't be judged because the lock file
    /// couldn't be opened: the app must not start then, since migrating would wait forever.</summary>
    public async Task<bool> ClearLeftoverAsync(ILogger logger, CancellationToken ct = default)
    {
        // Nothing to open on a fresh install, and opening it would create the file.
        if (_connectionString is null || !File.Exists(new SqliteConnectionStringBuilder(_connectionString).DataSource))
        {
            return true;
        }

        // All an ordinary start does here.
        if (!await SqliteMaintenance.IsMigrationLockTakenAsync(_connectionString, ct))
        {
            return true;
        }
        if (_database.GetDbConnection() is SqliteConnection own)
        {
            // The checks before this one left a pooled connection open, which would pass for another process.
            SqliteConnection.ClearPool(own);
        }

        var waiting = new WaitLog(_time);
        string? takenAt = null;
        var quiet = 0;
        while (true)
        {
            var probe = await SqliteMaintenance.ProbeMigrationLockAsync(_connectionString, clearIfTakenAt: quiet == QuietProbes - 1 ? takenAt : null, ct);
            switch (probe.State)
            {
                case MigrationLockState.Free:
                    return true;
                case MigrationLockState.Cleared:
                    logger.LogWarning(
                        "An earlier start was interrupted while it upgraded the database, and left it locked since {TakenAt}. No other "
                        + "process is upgrading it, so the lock was cleared and the upgrade continues.", takenAt);
                    return true;
                case MigrationLockState.Taken when _file is null:
                    logger.LogCritical(
                        "Refusing to start. The database has been locked for an upgrade since {TakenAt}, and without its {Suffix} file Javbuddy "
                        + "can't tell whether another process is still upgrading it. Fix the cause in the warning above (usually the file's "
                        + "owner or permissions) and start again.", probe.TakenAt, FileSuffix);
                    return false;
                case MigrationLockState.Taken when probe.TakenAt == takenAt:
                    quiet++;
                    break;
                case MigrationLockState.Taken:
                    takenAt = probe.TakenAt;
                    quiet = 1;
                    break;
                case MigrationLockState.Busy:
                    quiet = 0;
                    takenAt = null;
                    if (waiting.IsDue())
                    {
                        logger.LogWarning("The database is locked for an upgrade, and another process has it open, so that upgrade may still be "
                            + "running. Waiting for that process to finish. Only one Javbuddy may run on a database; if no other one is "
                            + "running, close the program that has the database open.");
                    }
                    break;
            }
            await Task.Delay(ProbeInterval, _time, ct);
        }
    }

    public void Dispose() => _file?.Dispose();

    /// <summary>What .NET throws for a file another process has locked: a sharing violation on Windows, <c>EWOULDBLOCK</c> from
    /// <c>flock</c> on Linux and macOS.</summary>
    private static bool IsHeldByAnother(IOException ex) => ex.HResult ==
        (OperatingSystem.IsWindows() ? unchecked((int)0x80070020) : OperatingSystem.IsMacOS() ? 35 : 11);

    /// <summary>Lets a wait be logged at once and then every <see cref="LogInterval"/>.</summary>
    private sealed class WaitLog(TimeProvider time)
    {
        private long? _last;

        public bool IsDue()
        {
            if (_last is { } last && time.GetElapsedTime(last) < LogInterval)
            {
                return false;
            }
            _last = time.GetTimestamp();
            return true;
        }
    }
}
