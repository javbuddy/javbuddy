using System.Collections.Concurrent;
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
public sealed class SqliteMigrationLockTests : IDisposable
{
    private const int TimeoutMs = 60_000;
    private const string TakenAt = "2026-12-24 08:00:00.1234567+00:00";

    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("javbuddy-migration-lock-");
    private readonly ListLogger logger = new();

    private string DatabasePath => Path.Combine(root.FullName, "Javbuddy.db");

    [Theory(Timeout = TimeoutMs)]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MigrateAtStartupAsync_LockLeftByAKilledUpgrade_IsClearedAndTheUpgradeFinishes(bool wal)
    {
        await CreateDatabaseAsync(wal);
        await TakeLockAsync();

        await using var db = OpenContext();
        Assert.True(await DatabaseMigrations.MigrateAtStartupAsync(db.Database, logger));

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
        Assert.False(await DatabaseMigrations.MigrateAtStartupAsync(db.Database, logger));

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
        var held = await SqliteMigrationLock.AcquireAsync(other.Database, logger);

        await using var db = OpenContext();
        var starting = DatabaseMigrations.MigrateAtStartupAsync(db.Database, logger);
        await logger.WaitForAsync("Another Javbuddy process is preparing or upgrading this database");
        // Longer than an abandoned lock takes to be cleared.
        await Task.Delay(TimeSpan.FromSeconds(7));
        Assert.False(starting.IsCompleted);
        Assert.Equal(1, await LockCountAsync());

        held.Dispose();
        Assert.True(await starting);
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
        using var migrationLock = await SqliteMigrationLock.AcquireAsync(db.Database, logger);
        // Off this thread: SQLite waits for a busy database without yielding.
        var clearing = Task.Run(() => migrationLock.ClearLeftoverAsync(logger));
        await logger.WaitForAsync("another process has it open");
        // Its next migration, after an instant in which nothing was locked.
        await migration.CommitAsync();
        migration = older.BeginTransaction();
        await Task.Delay(TimeSpan.FromSeconds(7));
        Assert.False(clearing.IsCompleted);
        Assert.Equal(1, await LockCountAsync());

        await using (var release = older.CreateCommand())
        {
            release.Transaction = migration;
            release.CommandText = "DELETE FROM __EFMigrationsLock;";
            await release.ExecuteNonQueryAsync();
        }
        await migration.CommitAsync();
        Assert.True(await clearing);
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
        using var migrationLock = await SqliteMigrationLock.AcquireAsync(db.Database, logger);
        var clearing = Task.Run(() => migrationLock.ClearLeftoverAsync(logger));
        await logger.WaitForAsync("another process has it open");
        // Longer than an abandoned lock takes to be cleared.
        await Task.Delay(TimeSpan.FromSeconds(10));
        Assert.False(clearing.IsCompleted);
        Assert.Equal(1, await LockCountAsync());

        await older.DisposeAsync();
        Assert.True(await clearing);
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
        Assert.False(await DatabaseMigrations.MigrateAtStartupAsync(db.Database, logger));
        Assert.Equal(1, await LockCountAsync());
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Critical && e.Message.Contains(TakenAt, StringComparison.Ordinal));

        await ExecuteAsync("DELETE FROM __EFMigrationsLock;");
        Assert.True(await DatabaseMigrations.MigrateAtStartupAsync(db.Database, logger));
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

    public void Dispose() => root.Delete(recursive: true);

    private sealed class ListLogger : ILogger
    {
        public ConcurrentQueue<(LogLevel Level, string Message)> Entries { get; } = [];

        public async Task WaitForAsync(string text)
        {
            while (!Entries.Any(e => e.Message.Contains(text, StringComparison.Ordinal)))
            {
                await Task.Delay(50);
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Enqueue((logLevel, formatter(state, exception)));
    }
}
