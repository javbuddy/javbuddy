using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Backups;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Backups;

/// <summary>Backups on Postgres: the same SQLite archive as on SQLite, so a backup restores on either provider, which is
/// also how an existing SQLite library moves to Postgres.</summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class PostgresBackupTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("javbuddy-pg-backup-");
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 11, 1, 4, 0, 0, TimeSpan.Zero));
    private readonly List<string> databases = [];

    [PostgresFact]
    public async Task Backup_ThenRestore_PutsBackTheDataAsItWas_AndKeepsAPreRestoreBackup()
    {
        var (location, service, factory) = CreatePostgres();
        await AddTagsAsync(factory, "Kept", 3);
        var backup = await service.CreateAsync(BackupKind.Manual);
        Assert.Equal(3, backup.Manifest.Tags);
        await AddTagsAsync(factory, "Later", 2);

        Assert.True((await service.StageRestoreAsync(backup.FileName)).Success);
        Assert.True(await BackupRestoreApplier.ApplyPendingToPostgresAsync(location, time, NullLogger.Instance));

        await using var db = factory.CreateDbContext();
        Assert.Equal(["Kept 0", "Kept 1", "Kept 2"], (await db.Tags.Select(t => t.Name).ToListAsync()).Order(StringComparer.Ordinal));
        Assert.False(service.RestorePending);
        var preRestore = Assert.Single(await service.ListAsync(), e => e.Kind == BackupKind.PreRestore);
        Assert.Equal(5, preRestore.Manifest.Tags);
        // The identity sequence moved past the restored keys.
        db.Tags.Add(new Tag { Name = "After restore" });
        await db.SaveChangesAsync();
    }

    [PostgresFact]
    public async Task Restore_WithoutRoomForItsWorkingCopy_IsRefused_AndAtStartupLeavesTheData()
    {
        var (location, service, factory) = CreatePostgres();
        await AddTagsAsync(factory, "Kept", 3);
        var backup = await service.CreateAsync(BackupKind.Manual);
        await AddTagsAsync(factory, "Later", 2);
        var size = BackupArchive.ReadDatabaseSize(Path.Combine(location.Folder, backup.FileName));
        BackupService WithRoom(long available) => TestServices.BackupService(location, Substitute.For<IBackupSettingsService>(), time,
            NullLogger<BackupService>.Instance, maxImportBytes: 1000, volumeOf: _ => ("/data", available));

        Assert.Contains("Not enough free disk space", (await WithRoom(2 * size - 1).StageRestoreAsync(backup.FileName)).ErrorMessage);
        Assert.False(service.RestorePending);
        // Over the import limit too, which is only for imports.
        Assert.True((await WithRoom(2 * size).StageRestoreAsync(backup.FileName)).Success);

        Assert.False(await BackupRestoreApplier.ApplyPendingToPostgresAsync(location, time, NullLogger.Instance, volumeOf: _ => ("/data", size - 1)));
        await using (var db = factory.CreateDbContext())
        {
            Assert.Equal(5, await db.Tags.CountAsync());
        }
        Assert.Single(await service.ListAsync());
        Assert.Empty(Directory.GetDirectories(location.Folder, ".tmp-*"));

        Assert.True(await BackupRestoreApplier.ApplyPendingToPostgresAsync(location, time, NullLogger.Instance));
        await using var restored = factory.CreateDbContext();
        Assert.Equal(3, await restored.Tags.CountAsync());
    }

    [PostgresFact]
    public async Task SqliteBackup_RestoresIntoPostgres()
    {
        using var sqlite = new BackupTestEnvironment();
        await sqlite.AddTagsAsync(4);
        var sqliteBackup = await sqlite.Service.CreateAsync(BackupKind.Manual);

        var (location, service, factory) = CreatePostgres();
        await using (var archive = File.OpenRead(Path.Combine(sqlite.Location.Folder, sqliteBackup.FileName)))
        {
            Assert.True((await service.ImportAsync(archive)).Success);
        }
        var imported = Assert.Single(await service.ListAsync());
        Assert.True((await service.StageRestoreAsync(imported.FileName)).Success);
        Assert.True(await BackupRestoreApplier.ApplyPendingToPostgresAsync(location, time, NullLogger.Instance));

        await using var db = factory.CreateDbContext();
        Assert.Equal(4, await db.Tags.CountAsync());
    }

    [PostgresFact]
    public async Task SqliteBackup_RestoredIntoPostgres_NeverGivesOutADeletedRowsKeyAgain()
    {
        using var sqlite = new BackupTestEnvironment();
        await AddTagsAsync(sqlite.Factory, "Tag", 4);
        await using (var db = sqlite.Factory.CreateDbContext())
        {
            db.Actors.Add(new Actor { FirstName = "Mei" });
            await db.SaveChangesAsync();
            await db.Tags.Where(t => t.Id > 2).ExecuteDeleteAsync();
            await db.Actors.ExecuteDeleteAsync();
        }
        var backup = await sqlite.Service.CreateAsync(BackupKind.Manual);

        var (location, service, factory) = CreatePostgres();
        await using (var archive = File.OpenRead(Path.Combine(sqlite.Location.Folder, backup.FileName)))
        {
            Assert.True((await service.ImportAsync(archive)).Success);
        }
        await RestoreAsync(location, service, (await service.ListAsync()).Single().FileName);

        // Tags had 4 rows, Actors (now empty) had 1 and Movies never had any.
        Assert.Equal((5, 2, 1), await NextKeysAsync(factory));
    }

    [PostgresFact]
    public async Task PostgresBackup_RestoredTwice_NeverGivesOutADeletedRowsKeyAgain()
    {
        var (location, service, factory) = CreatePostgres();
        await AddTagsAsync(factory, "Tag", 4);
        await using (var db = factory.CreateDbContext())
        {
            db.Actors.Add(new Actor { FirstName = "Mei" });
            await db.SaveChangesAsync();
            await db.Tags.Where(t => t.Id > 2).ExecuteDeleteAsync();
            await db.Actors.ExecuteDeleteAsync();
        }

        await RestoreAsync(location, service, (await service.CreateAsync(BackupKind.Manual)).FileName);
        // Backed up again before anything is added, so the sequences are as the restore left them.
        time.Advance(TimeSpan.FromHours(1));
        await RestoreAsync(location, service, (await service.CreateAsync(BackupKind.Manual)).FileName);

        Assert.Equal((5, 2, 1), await NextKeysAsync(factory));
    }

    [PostgresFact]
    public async Task PostgresBackup_RestoredIntoSqlite_NeverGivesOutADeletedRowsKeyAgain()
    {
        var (location, service, factory) = CreatePostgres();
        await AddTagsAsync(factory, "Tag", 4);
        await using (var db = factory.CreateDbContext())
        {
            db.Actors.Add(new Actor { FirstName = "Mei" });
            await db.SaveChangesAsync();
            await db.Tags.Where(t => t.Id > 2).ExecuteDeleteAsync();
            await db.Actors.ExecuteDeleteAsync();
        }

        var backup = await service.CreateAsync(BackupKind.Manual);

        using var sqlite = new BackupTestEnvironment();
        await using (var archive = File.OpenRead(Path.Combine(location.Folder, backup.FileName)))
        {
            Assert.True((await sqlite.Service.ImportAsync(archive)).Success);
        }
        Assert.True((await sqlite.Service.StageRestoreAsync((await sqlite.Service.ListAsync()).Single().FileName)).Success);
        Assert.True(await BackupRestoreApplier.ApplyPendingAsync(sqlite.Location, time, NullLogger.Instance));

        Assert.Equal((5, 2, 1), await NextKeysAsync(sqlite.Factory));
    }

    [PostgresTheory]
    [InlineData("DELETE FROM sqlite_sequence", 3)]
    [InlineData("UPDATE sqlite_sequence SET seq = 'x'", 3)]
    [InlineData("UPDATE sqlite_sequence SET seq = NULL", 3)]
    [InlineData("UPDATE sqlite_sequence SET seq = -5", 3)]
    [InlineData("UPDATE sqlite_sequence SET seq = 1", 3)]
    [InlineData("UPDATE sqlite_sequence SET seq = 2147483647", 3)]
    [InlineData("UPDATE sqlite_sequence SET seq = 9223372036854775807", 3)]
    [InlineData("INSERT INTO sqlite_sequence (name, seq) VALUES ('Tags', 9), ('Nope', 4), (NULL, 4)", 10)]
    [InlineData("INSERT INTO sqlite_sequence (name, seq) VALUES (CAST(x'54FF' AS TEXT), 9), (CAST(x'54FE' AS TEXT), 9)", 3)]
    public async Task Restore_WithDamagedCounters_StillWorks_AndNeverReusesAKeyInUse(string damage, int nextTag)
    {
        using var sqlite = new BackupTestEnvironment();
        await AddTagsAsync(sqlite.Factory, "Tag", 2);
        var snapshot = Path.Combine(root.FullName, "damaged.db");
        await BackupDatabase.SnapshotAsync(sqlite.Location, snapshot, CancellationToken.None);
        await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={snapshot};Pooling=False"))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = damage;
            await command.ExecuteNonQueryAsync();
        }
        var (location, _, factory) = CreatePostgres();

        await BackupDatabase.RestoreIntoPostgresAsync(snapshot, location.ConnectionString, CancellationToken.None);

        Assert.Equal(nextTag, (await NextKeysAsync(factory)).Tag);
    }

    private async Task RestoreAsync(BackupLocation location, BackupService service, string fileName)
    {
        Assert.True((await service.StageRestoreAsync(fileName)).Success);
        Assert.True(await BackupRestoreApplier.ApplyPendingToPostgresAsync(location, time, NullLogger.Instance));
    }

    /// <summary>The keys a new tag, actor and movie get.</summary>
    private static async Task<(int Tag, int Actor, int Movie)> NextKeysAsync(IDbContextFactory<AppDbContext> factory)
    {
        await using var db = factory.CreateDbContext();
        var (tag, actor, movie) = (new Tag { Name = "New" }, new Actor { FirstName = "New" }, new Movie { Code = "NEW-001" });
        db.AddRange(tag, actor, movie);
        await db.SaveChangesAsync();
        return (tag.Id, actor.Id, movie.Id);
    }

    [PostgresFact]
    public async Task FailedRestore_LeavesTheDataAndKeepsTheRestoreStaged_WithoutAPreRestoreBackup()
    {
        var (location, service, factory) = CreatePostgres();
        await AddTagsAsync(factory, "Current", 2);
        // A backup that can't go into Postgres: tags SQLite tells apart (its NOCASE only folds A to Z) but citext doesn't.
        using var sqlite = new BackupTestEnvironment();
        await using (var db = sqlite.Factory.CreateDbContext())
        {
            db.Tags.AddRange(new Tag { Name = "Écolière" }, new Tag { Name = "écolière" });
            await db.SaveChangesAsync();
        }
        var bad = await sqlite.Service.CreateAsync(BackupKind.Manual);
        await using (var archive = File.OpenRead(Path.Combine(sqlite.Location.Folder, bad.FileName)))
        {
            Assert.True((await service.ImportAsync(archive)).Success);
        }
        Assert.True((await service.StageRestoreAsync((await service.ListAsync()).Single().FileName)).Success);

        Assert.False(await BackupRestoreApplier.ApplyPendingToPostgresAsync(location, time, NullLogger.Instance));

        await using var check = factory.CreateDbContext();
        Assert.Equal(2, await check.Tags.CountAsync());
        Assert.True(service.RestorePending);
        // Refused before the current data was snapshotted, so a restore that stays staged doesn't add a backup per start.
        Assert.DoesNotContain(await service.ListAsync(), e => e.Kind == BackupKind.PreRestore);
    }

    private (BackupLocation Location, BackupService Service, IDbContextFactory<AppDbContext> Factory) CreatePostgres()
    {
        var connectionString = TestPostgres.CreateMigratedDatabase();
        databases.Add(connectionString);
        var location = new BackupLocation(Path.Combine(root.FullName, $"backups-{databases.Count}"), "", connectionString, DatabaseProvider.Postgres);
        var factory = new PostgresFactory(connectionString);
        var settings = new BackupSettingsService(factory, new ConfigurationBuilder().Build());
        return (location, TestServices.BackupService(location, settings, time, NullLogger<BackupService>.Instance), factory);
    }

    private static async Task AddTagsAsync(IDbContextFactory<AppDbContext> factory, string prefix, int count)
    {
        await using var db = factory.CreateDbContext();
        db.Tags.AddRange(Enumerable.Range(0, count).Select(i => new Tag { Name = $"{prefix} {i}" }));
        await db.SaveChangesAsync();
    }

    public void Dispose()
    {
        foreach (var database in databases)
        {
            TestPostgres.Drop(database);
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        root.Delete(recursive: true);
    }

    private sealed class PostgresFactory(string connectionString) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<PostgresAppDbContext>();
            JavbuddyDatabase.Configure(options, DatabaseProvider.Postgres, connectionString);
            return new PostgresAppDbContext(options.Options);
        }
    }
}
