using Javbuddy.Data;
using Javbuddy.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;

namespace Javbuddy.Tests.Data;

/// <summary>A lock left in <c>__EFMigrationsLock</c> by a killed upgrade is cleared, and one whose holder is still migrating
/// isn't. A start that hung on it would fail these through their timeout.</summary>
[Collection(SqlitePoolCollection.Name)]
[Trait(SerialTests.Trait, SerialTests.Value)]
public sealed class SqliteMigrationLockTests : IDisposable
{
    private const int TimeoutMs = 60_000;
    private const string TakenAt = "2026-12-24 08:00:00.1234567+00:00";

    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("javbuddy-migration-lock-");
    private readonly ListLogger<SqliteMigrationLockTests> logger = new();

    /// <summary>Only the second between two probes is faked: the locks they look at are the real ones.</summary>
    private readonly SignalingFakeTimeProvider time = new();

    private string DatabasePath => Path.Combine(root.FullName, "Javbuddy.db");

    [Theory(Timeout = TimeoutMs)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MigrateAtStartupAsync_LockLeftByAKilledUpgrade_IsClearedAndTheUpgradeFinishes(bool wal)
    {
        await CreateDatabaseAsync(wal);
        await TakeLockAsync();

        await using var db = OpenContext();
        Assert.True(await FinishAsync(DatabaseMigrations.MigrateAtStartupAsync(db.Database, logger, time)));

        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(0, await LockCountAsync());
        var cleared = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning).Message;
        Assert.Contains("the lock was cleared", cleared, StringComparison.Ordinal);
        Assert.Contains(TakenAt, cleared, StringComparison.Ordinal);
    }

    /// <summary>A newer build's database is refused before anything in it is changed.</summary>
    [Fact(Timeout = TimeoutMs)]
    public async Task MigrateAtStartupAsync_LockInANewerBuildsDatabase_IsLeftAlone()
    {
        await CreateDatabaseAsync();
        await TakeLockAsync();
        await ExecuteAsync("INSERT INTO __EFMigrationsHistory VALUES ('29991231235959_FromANewerBuild', '11.0.0');");

        await using var db = OpenContext();
        Assert.False(await DatabaseMigrations.MigrateAtStartupAsync(db.Database, logger, time));

        Assert.Equal(1, await LockCountAsync());
    }

    /// <summary>Another process of this version holds the lock file while it backs up and migrates, so this one waits, and
    /// says so, however quiet the database is.</summary>
    [Fact(Timeout = TimeoutMs)]
    public async Task MigrateAtStartupAsync_LockFileHeldByAnotherProcess_WaitsAndSaysSo()
    {
        await CreateDatabaseAsync();
        await TakeLockAsync();
        await using var other = OpenContext();
        var held = await SqliteMigrationLock.AcquireAsync(other.Database, logger, time);

        await using var db = OpenContext();
        var starting = DatabaseMigrations.MigrateAtStartupAsync(db.Database, logger, time);
        await time.WaitForTimerAsync();
        AssertLogged("Another Javbuddy process is preparing or upgrading this database");
        await ProbeAgainAsync(MoreProbesThanClearingTakes);
        Assert.False(starting.IsCompleted);
        Assert.Equal(1, await LockCountAsync());

        held.Dispose();
        Assert.True(await FinishAsync(starting));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    /// <summary>An older version doesn't take the lock file, but holds SQLite's write lock while it migrates.</summary>
    [Fact(Timeout = TimeoutMs)]
    public async Task ClearLeftoverAsync_AnOlderVersionIsStillMigrating_WaitsAndSaysSo()
    {
        await CreateDatabaseAsync();
        await TakeLockAsync();
        await using var older = new SqliteConnection($"Data Source={DatabasePath};Pooling=False");
        await older.OpenAsync();
        var migration = older.BeginTransaction();

        await using var db = OpenContext();
        using var migrationLock = await SqliteMigrationLock.AcquireAsync(db.Database, logger, time);
        // Off this thread: SQLite waits for a busy database without yielding.
        var clearing = Task.Run(() => migrationLock.ClearLeftoverAsync(logger));
        await time.WaitForTimerAsync();
        AssertLogged("another process has it open");
        // Its next migration, after an instant in which nothing was locked, and which a probe falls into.
        await migration.CommitAsync();
        await ProbeAgainAsync(1);
        migration = older.BeginTransaction();
        await ProbeAgainAsync(MoreProbesThanClearingTakes);
        Assert.False(clearing.IsCompleted);
        Assert.Equal(1, await LockCountAsync());

        await using (var release = older.CreateCommand())
        {
            release.Transaction = migration;
            release.CommandText = "DELETE FROM __EFMigrationsLock;";
            await release.ExecuteNonQueryAsync();
        }
        await migration.CommitAsync();
        Assert.True(await FinishAsync(clearing));
        Assert.DoesNotContain(logger.Entries, e => e.Message.Contains("the lock was cleared", StringComparison.Ordinal));
    }

    /// <summary>A migration that has just committed holds no write lock while SQLite copies the write-ahead log into the
    /// database, which takes minutes for a large one. Its connection being open is all there is to see then.</summary>
    [Fact(Timeout = TimeoutMs)]
    public async Task ClearLeftoverAsync_AnOlderVersionHasTheDatabaseOpenWithoutWriting_WaitsUntilItIsGone()
    {
        await CreateDatabaseAsync();
        await TakeLockAsync();
        var older = new SqliteConnection($"Data Source={DatabasePath};Pooling=False");
        await older.OpenAsync();
        await using (var read = older.CreateCommand())
        {
            read.CommandText = "SELECT COUNT(*) FROM __EFMigrationsHistory;";
            await read.ExecuteScalarAsync();
        }

        await using var db = OpenContext();
        using var migrationLock = await SqliteMigrationLock.AcquireAsync(db.Database, logger, time);
        var clearing = Task.Run(() => migrationLock.ClearLeftoverAsync(logger));
        await time.WaitForTimerAsync();
        AssertLogged("another process has it open");
        await ProbeAgainAsync(MoreProbesThanClearingTakes);
        Assert.False(clearing.IsCompleted);
        Assert.Equal(1, await LockCountAsync());

        await older.DisposeAsync();
        Assert.True(await FinishAsync(clearing));
        Assert.Equal(0, await LockCountAsync());
    }

    /// <summary>Without the lock file there is no telling whether the holder is alive, so the app says why it stops instead
    /// of clearing the lock or waiting for it.</summary>
    [Fact(Timeout = TimeoutMs)]
    public async Task MigrateAtStartupAsync_LockFileCannotBeOpened_RefusesOnlyWhenTheLockIsTaken()
    {
        await CreateDatabaseAsync();
        await TakeLockAsync();
        // A folder in its place can't be opened as a file by any user.
        Directory.CreateDirectory(DatabasePath + SqliteMigrationLock.FileSuffix);

        await using var db = OpenContext();
        Assert.False(await DatabaseMigrations.MigrateAtStartupAsync(db.Database, logger, time));
        Assert.Equal(1, await LockCountAsync());
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Critical && e.Message.Contains(TakenAt, StringComparison.Ordinal));

        await ExecuteAsync("DELETE FROM __EFMigrationsLock;");
        Assert.True(await DatabaseMigrations.MigrateAtStartupAsync(db.Database, logger, time));
    }

    /// <summary>A lock taken again since it was looked at belongs to someone else.</summary>
    [Fact]
    public async Task ProbeMigrationLockAsync_ClearsOnlyTheLockItWasAskedToClear()
    {
        await CreateDatabaseAsync();
        await TakeLockAsync();
        var connection = $"Data Source={DatabasePath}";

        Assert.Equal(new MigrationLockProbe(MigrationLockState.Taken, TakenAt),
            await SqliteMaintenance.ProbeMigrationLockAsync(connection, "2026-12-24 07:00:00+00:00", CancellationToken.None));
        Assert.Equal(1, await LockCountAsync());

        Assert.Equal(new MigrationLockProbe(MigrationLockState.Cleared, TakenAt),
            await SqliteMaintenance.ProbeMigrationLockAsync(connection, TakenAt, CancellationToken.None));
        Assert.Equal(0, await LockCountAsync());
    }

    /// <summary>Left one migration behind, as an older build leaves it.</summary>
    private async Task CreateDatabaseAsync(bool wal = true)
    {
        await using var db = OpenContext();
        await db.GetService<IMigrator>().MigrateAsync(db.Database.GetMigrations().SkipLast(1).Last());
        await ExecuteAsync($"PRAGMA journal_mode={(wal ? "WAL" : "DELETE")};");
    }

    /// <summary>What EF Core writes before it migrates, and a kill leaves.</summary>
    private Task TakeLockAsync() => ExecuteAsync($"INSERT INTO __EFMigrationsLock (Id, Timestamp) VALUES (1, '{TakenAt}');");

    private async Task<long> LockCountAsync() => (long)(await ExecuteAsync("SELECT COUNT(*) FROM __EFMigrationsLock;"))!;

    private async Task<object?> ExecuteAsync(string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={DatabasePath};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync();
    }

    private AppDbContext OpenContext() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseSqlite($"Data Source={DatabasePath};Pooling=False", JavbuddyDatabase.ConfigureSqlite)
        .AddInterceptors(new SqlitePragmaInterceptor())
        .Options);

    /// <summary>An abandoned lock is cleared at the fifth probe that finds it unused, and each test has seen one before
    /// these. SQLite takes a second over each probe of a database in use, so no more than needed.</summary>
    private const int MoreProbesThanClearingTakes = 5;

    /// <summary>Lets code that waits for its next probe do that many more. It is waiting again when this returns.</summary>
    private async Task ProbeAgainAsync(int times)
    {
        for (var i = 0; i < times; i++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await time.WaitForTimerAsync();
        }
    }

    /// <summary>Lets every wait pass until <paramref name="task"/> is done.</summary>
    private async Task<bool> FinishAsync(Task<bool> task)
    {
        while (!task.IsCompleted)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(task, Task.Delay(10));
        }
        return await task;
    }

    private void AssertLogged(string text) =>
        Assert.Contains(logger.Entries, e => e.Message.Contains(text, StringComparison.Ordinal));

    public void Dispose() => root.Delete(recursive: true);
}
