using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Backups;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Services.Backups;

[Collection(Javbuddy.Tests.TestSupport.SqlitePoolCollection.Name)]
[Trait(Javbuddy.Tests.TestSupport.SerialTests.Trait, Javbuddy.Tests.TestSupport.SerialTests.Value)]
public sealed class BackupDatabaseTests : IDisposable
{
    private readonly BackupTestEnvironment env = new();

    public void Dispose() => env.Dispose();

    [Fact]
    public async Task Snapshot_WhileAnotherConnectionBrieflyLocksTheLiveDatabase_WaitsForItInsteadOfFailing()
    {
        await env.AddTagsAsync(2);
        // The pool's idle connections would keep the blocker below from taking the database for itself.
        SqliteConnection.ClearAllPools();
        var blocker = LockExclusively(env.Location.ConnectionString);
        var probe = Path.Combine(env.Location.Folder, "probe.db");
        var snapshot = Path.Combine(env.Location.Folder, "snapshot.db");
        Directory.CreateDirectory(env.Location.Folder);

        // The lock really refuses a reader: the backup API on connections without a busy timeout (what Snapshot did
        // before) fails at once.
        var refused = Assert.Throws<SqliteException>(() => BackupWithoutBusyTimeout(env.Location.ConnectionString, probe));
        Assert.Equal(5, refused.SqliteErrorCode); // SQLITE_BUSY

        var release = Task.Run(async () =>
        {
            await Task.Delay(300);
            blocker.Dispose();
        });
        BackupDatabase.Snapshot(env.Location.ConnectionString, snapshot);
        await release;

        Assert.Equal(2, await env.TagCountAsync(snapshot));
    }

    [Fact]
    public async Task CopyIntoSnapshot_CarriesOverTheHighestKeysGivenOut_AlsoOfAnEmptiedTable()
    {
        await env.AddTagsAsync(4);
        await using (var db = env.Factory.CreateDbContext())
        {
            db.Actors.Add(new Actor { FirstName = "Mei" });
            await db.SaveChangesAsync();
            await db.Tags.Where(t => t.Id > 2).ExecuteDeleteAsync();
            await db.Actors.ExecuteDeleteAsync();
        }
        Directory.CreateDirectory(env.Location.Folder);
        var snapshot = Path.Combine(env.Location.Folder, "copy.db");

        await BackupDatabase.CopyIntoSnapshotAsync(schema => schema.OpenSqlite(env.Location.ConnectionString), snapshot, CancellationToken.None);

        await using var copy = OlderSchema.Current.OpenSqlite($"Data Source={snapshot};Pooling=False");
        var lastKeys = await SqliteMaintenance.GetLastKeysAsync(copy.Database, CancellationToken.None);
        Assert.Equal((4, 1, 0), (lastKeys["Tags"], lastKeys["Actors"], lastKeys.GetValueOrDefault("Movies")));
    }

    /// <summary>A connection holding the database file's exclusive lock, which a WAL database otherwise only takes
    /// while the last connection closes and checkpoints the log. Released when the connection is disposed.</summary>
    private static SqliteConnection LockExclusively(string connectionString)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder(connectionString) { Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA locking_mode=EXCLUSIVE; BEGIN EXCLUSIVE; COMMIT;";
        command.ExecuteNonQuery();
        return connection;
    }

    private static void BackupWithoutBusyTimeout(string connectionString, string destinationPath)
    {
        using var from = new SqliteConnection(new SqliteConnectionStringBuilder(connectionString) { Pooling = false }.ToString());
        using var to = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = destinationPath, Pooling = false }.ToString());
        from.Open();
        to.Open();
        from.BackupDatabase(to);
    }
}
