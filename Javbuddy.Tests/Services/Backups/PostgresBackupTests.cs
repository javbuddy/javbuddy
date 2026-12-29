using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Backups;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Backups;

/// <summary>Backups on Postgres: the same SQLite archive as on SQLite, so a backup restores on either provider, which is
/// also how an existing SQLite library moves to Postgres.</summary>
[Collection(SqlitePoolCollection.Name)]
[Trait(SerialTests.Trait, SerialTests.Value)]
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
        await sqlite.Factory.AddRangeAsync(new Tag { Name = "Écolière" }, new Tag { Name = "écolière" });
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

    [PostgresFact]
    public async Task ARestoreThatKeepsFailing_MakesAnotherPreRestoreBackup_OnlyWhenTheDataChanged()
    {
        var (location, service, factory) = CreatePostgres();
        await AddTagsAsync(factory, "Current", 2);
        Assert.True((await service.StageRestoreAsync((await service.CreateAsync(BackupKind.Manual)).FileName)).Success);
        // In the way of marking the restore as applied, which comes after the last row.
        Directory.CreateDirectory(location.ClaimedDatabasePath);
        async Task<int> BackupsAfterAStartAsync()
        {
            Assert.False(await BackupRestoreApplier.ApplyPendingToPostgresAsync(location, time, NullLogger.Instance));
            return (await service.ListAsync()).Count(e => e.Kind == BackupKind.PreRestore);
        }

        Assert.Equal(1, await BackupsAfterAStartAsync());
        Assert.Equal(1, await BackupsAfterAStartAsync());
        await AddTagsAsync(factory, "Added", 1);
        Assert.Equal(2, await BackupsAfterAStartAsync());
        Assert.Equal(3, await CountTagsAsync(factory));
    }

    [PostgresTheory]
    [InlineData("garbage")]
    [InlineData("")] // SQLite opens an empty file as a database without tables, which would restore as an empty library
    public async Task Restore_OfAnUnreadableStagedFile_LeavesTheData_AndCanBeCancelled(string content)
    {
        var (location, service, factory) = CreatePostgres();
        await AddTagsAsync(factory, "Current", 2);
        Directory.CreateDirectory(location.PendingFolder);
        await File.WriteAllTextAsync(location.PendingDatabasePath, content);

        Assert.False(await BackupRestoreApplier.ApplyPendingToPostgresAsync(location, time, NullLogger.Instance));

        Assert.Equal(2, await CountTagsAsync(factory));
        Assert.Empty(await service.ListAsync());
        Assert.True(service.RestorePending);
        Assert.True((await service.CancelRestoreAsync()).Success);
        Assert.False(service.RestorePending);
        Assert.False(await BackupRestoreApplier.ApplyPendingToPostgresAsync(location, time, NullLogger.Instance));
    }

    [PostgresFact]
    public async Task AStagedRestoreThatCannotBeCleared_IsNotApplied()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess) return;

        var (location, service, factory) = await StageOverAsync(tagsInBackup: 2, tagsNow: 5);
        File.SetUnixFileMode(location.PendingFolder, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            for (var start = 0; start < 2; start++)
            {
                Assert.False(await BackupRestoreApplier.ApplyPendingToPostgresAsync(location, time, NullLogger.Instance));
            }
        }
        finally
        {
            File.SetUnixFileMode(location.PendingFolder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Assert.Equal(5, await CountTagsAsync(factory));
        Assert.Single(await service.ListAsync());
        Assert.True(await BackupRestoreApplier.ApplyPendingToPostgresAsync(location, time, NullLogger.Instance));
        Assert.Equal(2, await CountTagsAsync(factory));
    }

    [PostgresFact]
    public async Task AnAppliedRestoreWhoseFilesStay_IsNotAppliedAgain()
    {
        var (location, service, factory) = await StageOverAsync(tagsInBackup: 2, tagsNow: 5);
        var staged = await File.ReadAllBytesAsync(location.PendingDatabasePath);
        Assert.True(await BackupRestoreApplier.ApplyPendingToPostgresAsync(location, time, NullLogger.Instance));
        Directory.CreateDirectory(location.PendingFolder);
        await File.WriteAllBytesAsync(location.ClaimedDatabasePath, staged);
        await AddTagsAsync(factory, "Since", 1);

        Assert.False(service.RestorePending);
        Assert.False(await BackupRestoreApplier.ApplyPendingToPostgresAsync(location, time, NullLogger.Instance));

        Assert.Equal(3, await CountTagsAsync(factory));
        Assert.False(Directory.Exists(location.PendingFolder));
    }

    /// <summary>The restore is marked as applied just before the commit. An error at the commit means nothing was saved, so it
    /// is staged again; a lost connection could mean either, so it is never applied a second time.</summary>
    [PostgresTheory]
    [InlineData("RAISE EXCEPTION 'refused at the commit'", true)]
    [InlineData("PERFORM pg_terminate_backend(pg_backend_pid())", false)]
    public async Task ACommitThatFails_LeavesTheData_AndIsOnlyTriedAgainWhenNothingWasSaved(string atCommit, bool triedAgain)
    {
        var (location, service, factory) = await StageOverAsync(tagsInBackup: 2, tagsNow: 5);
        await ExecuteAsync(location, $"""
            CREATE FUNCTION fail_commit() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN {atCommit}; RETURN NULL; END $$;
            CREATE CONSTRAINT TRIGGER fail_commit AFTER INSERT ON "Tags" DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW EXECUTE FUNCTION fail_commit();
            """);

        Assert.False(await BackupRestoreApplier.ApplyPendingToPostgresAsync(location, time, NullLogger.Instance));

        Npgsql.NpgsqlConnection.ClearAllPools();
        Assert.Equal(5, await CountTagsAsync(factory));
        Assert.Equal(triedAgain, service.RestorePending);
        await ExecuteAsync(location, "DROP TRIGGER fail_commit ON \"Tags\";");
        Assert.Equal(triedAgain, await BackupRestoreApplier.ApplyPendingToPostgresAsync(location, time, NullLogger.Instance));
        Assert.Equal(triedAgain ? 2 : 5, await CountTagsAsync(factory));
        Assert.False(Directory.Exists(location.PendingFolder));
    }

    private async Task<(BackupLocation Location, BackupService Service, IDbContextFactory<AppDbContext> Factory)> StageOverAsync(int tagsInBackup, int tagsNow)
    {
        var (location, service, factory) = CreatePostgres();
        await AddTagsAsync(factory, "Kept", tagsInBackup);
        var backup = await service.CreateAsync(BackupKind.Manual);
        await AddTagsAsync(factory, "Later", tagsNow - tagsInBackup);
        Assert.True((await service.StageRestoreAsync(backup.FileName)).Success);
        return (location, service, factory);
    }

    private static async Task<int> CountTagsAsync(IDbContextFactory<AppDbContext> factory)
    {
        await using var db = factory.CreateDbContext();
        return await db.Tags.CountAsync();
    }

    private static async Task ExecuteAsync(BackupLocation location, string sql)
    {
        await using var connection = new Npgsql.NpgsqlConnection(location.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private (BackupLocation Location, BackupService Service, IDbContextFactory<AppDbContext> Factory) CreatePostgres()
    {
        var connectionString = TestPostgres.CreateMigratedDatabase();
        databases.Add(connectionString);
        var location = new BackupLocation(Path.Combine(root.FullName, $"backups-{databases.Count}"), "", connectionString, DatabaseProvider.Postgres);
        var factory = new PostgresFactory(connectionString);
        var settings = new BackupSettingsService(factory, TestConfig.Empty);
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
}
