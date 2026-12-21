using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Backups;
using Javbuddy.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.Services.Backups;

/// <summary>The startup sequence around migrations: a database an older build left gets a <c>pre-upgrade</c> backup
/// before it is migrated, a fresh or current one gets none, a staged restore isn't snapshotted twice, and a failed backup
/// stops the upgrade.</summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class DatabaseStartupTests : IDisposable
{
    /// <summary>The oldest Postgres schema a released build left (0.16.0, the first with Postgres support).</summary>
    private const string OldestReleasedPostgresMigration = "20261220172539_CachedImagePreviewCodec";

    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("javbuddy-startup-");
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 11, 1, 4, 0, 0, TimeSpan.Zero));
    private readonly List<string> databases = [];

    private static readonly IReadOnlyList<string> SqliteMigrations = MigrationsOf(new AppDbContext(
        new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:").Options));

    [Fact]
    public async Task Sqlite_DatabaseFromAnOlderBuild_IsBackedUpAsItWas_ThenMigrated()
    {
        var previous = SqliteMigrations[^2];
        using var env = new BackupTestEnvironment(migrateTo: previous);
        await env.AddTagsAsync(3);

        Assert.True(await DatabaseStartup.PrepareAsync(env.Factory, env.Location, env.Time, NullLogger.Instance));

        var backup = Assert.Single(await env.Service.ListAsync());
        Assert.Equal(BackupKind.PreUpgrade, backup.Kind);
        Assert.StartsWith("javbuddy-pre-upgrade-", backup.FileName, StringComparison.Ordinal);
        // The schema before the upgrade, so the build that left it can restore it.
        Assert.Equal(previous, backup.Manifest.MigrationId);
        Assert.Equal(3, backup.Manifest.Tags);
        await using var db = env.Factory.CreateDbContext();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    /// <summary>Automatic backups being off doesn't matter: the pre-upgrade backup is the upgrade's safety net.</summary>
    [Fact]
    public async Task Sqlite_DatabaseFromAnOlderBuild_IsBackedUpEvenWithAutomaticBackupsOff()
    {
        using var env = new BackupTestEnvironment(new() { ["Backup:Enabled"] = "false" }, migrateTo: SqliteMigrations[^2]);

        Assert.True(await DatabaseStartup.PrepareAsync(env.Factory, env.Location, env.Time, NullLogger.Instance));

        Assert.Equal(BackupKind.PreUpgrade, Assert.Single(await env.Service.ListAsync()).Kind);
    }

    [Fact]
    public async Task Sqlite_CurrentDatabase_IsNotBackedUp()
    {
        using var env = new BackupTestEnvironment();

        Assert.True(await DatabaseStartup.PrepareAsync(env.Factory, env.Location, env.Time, NullLogger.Instance));

        Assert.Empty(await env.Service.ListAsync());
    }

    [Fact]
    public async Task Sqlite_FreshInstall_IsNotBackedUp()
    {
        var location = new BackupLocation(
            Path.Combine(root.FullName, "backups"), Path.Combine(root.FullName, "Javbuddy.db"),
            $"Data Source={Path.Combine(root.FullName, "Javbuddy.db")}");
        var factory = new BackupTestEnvironment.FileDbFactory(location.ConnectionString);

        Assert.True(await DatabaseStartup.PrepareAsync(factory, location, time, NullLogger.Instance));

        Assert.False(Directory.Exists(location.Folder) && Directory.EnumerateFileSystemEntries(location.Folder).Any());
        await using var db = factory.CreateDbContext();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    /// <summary>The restored database is a backup already, and the one it replaced is the pre-restore backup; a
    /// pre-upgrade backup of the restored one would only duplicate the backup that was restored.</summary>
    [Fact]
    public async Task Sqlite_StagedRestoreOfAnOlderBackup_KeepsOnlyThePreRestoreBackup()
    {
        using var env = new BackupTestEnvironment(migrateTo: SqliteMigrations[^2]);
        await env.AddTagsAsync(2);
        var older = await env.Service.CreateAsync(BackupKind.Manual);
        await env.AddTagsAsync(4);
        Assert.True((await env.Service.StageRestoreAsync(older.FileName)).Success);

        Assert.True(await DatabaseStartup.PrepareAsync(env.Factory, env.Location, env.Time, NullLogger.Instance));

        var kinds = (await env.Service.ListAsync()).Select(e => e.Kind).Order().ToList();
        Assert.Equal([BackupKind.Manual, BackupKind.PreRestore], kinds);
        Assert.Equal(2, await env.TagCountAsync());
        await using var db = env.Factory.CreateDbContext();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    [Fact]
    public async Task Sqlite_BackupFails_RefusesToStartWithoutMigrating()
    {
        var previous = SqliteMigrations[^2];
        using var env = new BackupTestEnvironment(migrateTo: previous);
        // A file where the backup folder should be: the folder can't be created.
        var blocked = Path.Combine(root.FullName, "not-a-folder");
        await File.WriteAllTextAsync(blocked, "");

        Assert.False(await DatabaseStartup.PrepareAsync(env.Factory, env.Location with { Folder = blocked }, env.Time, NullLogger.Instance));

        await using var db = env.Factory.CreateDbContext();
        Assert.Equal(previous, (await db.Database.GetAppliedMigrationsAsync()).Last());
    }

    /// <summary>Every schema a released build can leave on Postgres must be readable by this build's snapshot, or
    /// upgrading from it would refuse to start. A migration that adds a table or column fails this test: see
    /// "Pre-upgrade backups" in docs/database-workflow.md.</summary>
    [PostgresFact]
    public async Task Postgres_EveryReleasedOlderSchema_IsBackedUpAsItWas_ThenMigrated()
    {
        var migrations = MigrationsOf(OpenPostgres(TestPostgres.ServerConnectionString!));
        var olderSchemas = migrations.SkipWhile(m => m != OldestReleasedPostgresMigration).SkipLast(1).ToList();
        Assert.NotEmpty(olderSchemas);

        foreach (var migration in olderSchemas)
        {
            var (location, service, factory) = await CreatePostgresAtAsync(migration);
            await AddTagsAsync(factory, "Before upgrade", 3);

            Assert.True(await DatabaseStartup.PrepareAsync(factory, location, time, NullLogger.Instance), migration);

            var backup = Assert.Single(await service.ListAsync());
            Assert.Equal(BackupKind.PreUpgrade, backup.Kind);
            Assert.Equal(3, backup.Manifest.Tags);
            await using var db = factory.CreateDbContext();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        }
    }

    [PostgresFact]
    public async Task Postgres_CurrentDatabase_IsNotBackedUp()
    {
        var (location, service, factory) = await CreatePostgresAtAsync(migration: null);

        Assert.True(await DatabaseStartup.PrepareAsync(factory, location, time, NullLogger.Instance));

        Assert.Empty(await service.ListAsync());
    }

    /// <summary>On Postgres a staged restore applies after the migrations; the pre-upgrade backup already holds the
    /// data it replaces, so it isn't snapshotted a second time as a pre-restore backup.</summary>
    [PostgresFact]
    public async Task Postgres_UpgradeWithAStagedRestore_KeepsOnlyThePreUpgradeBackup()
    {
        var migrations = MigrationsOf(OpenPostgres(TestPostgres.ServerConnectionString!));
        var (location, service, factory) = await CreatePostgresAtAsync(migrations[^2]);
        await AddTagsAsync(factory, "Current", 2);
        using (var sqlite = new BackupTestEnvironment())
        {
            await sqlite.AddTagsAsync(4);
            var backup = await sqlite.Service.CreateAsync(BackupKind.Manual);
            await using var archive = File.OpenRead(Path.Combine(sqlite.Location.Folder, backup.FileName));
            Assert.True((await service.ImportAsync(archive)).Success);
        }
        Assert.True((await service.StageRestoreAsync((await service.ListAsync()).Single().FileName)).Success);

        Assert.True(await DatabaseStartup.PrepareAsync(factory, location, time, NullLogger.Instance));

        var preUpgrade = Assert.Single(await service.ListAsync(), e => e.Kind == BackupKind.PreUpgrade);
        Assert.Equal(2, preUpgrade.Manifest.Tags);
        Assert.DoesNotContain(await service.ListAsync(), e => e.Kind == BackupKind.PreRestore);
        Assert.False(service.RestorePending);
        await using var db = factory.CreateDbContext();
        Assert.Equal(4, await db.Tags.CountAsync());
    }

    private static List<string> MigrationsOf(AppDbContext db)
    {
        using (db)
        {
            return [.. db.Database.GetMigrations()];
        }
    }

    /// <summary>A Postgres database left at <paramref name="migration"/> (null: the current schema), with its backup
    /// folder and a service to list it.</summary>
    private async Task<(BackupLocation Location, BackupService Service, IDbContextFactory<AppDbContext> Factory)> CreatePostgresAtAsync(string? migration)
    {
        string connectionString;
        if (migration is null)
        {
            connectionString = TestPostgres.CreateMigratedDatabase();
            databases.Add(connectionString);
        }
        else
        {
            connectionString = TestPostgres.CreateEmptyDatabase();
            databases.Add(connectionString);
            await using var db = OpenPostgres(connectionString);
            await db.GetService<IMigrator>().MigrateAsync(migration);
        }

        var location = new BackupLocation(Path.Combine(root.FullName, $"backups-{databases.Count}"), "", connectionString, DatabaseProvider.Postgres);
        var factory = new PostgresFactory(connectionString);
        var settings = new BackupSettingsService(factory, new ConfigurationBuilder().Build());
        return (location, new BackupService(location, settings, time, NullLogger<BackupService>.Instance), factory);
    }

    private static async Task AddTagsAsync(IDbContextFactory<AppDbContext> factory, string prefix, int count)
    {
        await using var db = factory.CreateDbContext();
        db.Tags.AddRange(Enumerable.Range(0, count).Select(i => new Tag { Name = $"{prefix} {i}" }));
        await db.SaveChangesAsync();
    }

    private static PostgresAppDbContext OpenPostgres(string connectionString)
    {
        var options = new DbContextOptionsBuilder<PostgresAppDbContext>();
        JavbuddyDatabase.Configure(options, DatabaseProvider.Postgres, connectionString);
        return new PostgresAppDbContext(options.Options);
    }

    public void Dispose()
    {
        foreach (var database in databases)
        {
            TestPostgres.Drop(database);
        }
        SqliteConnection.ClearAllPools();
        root.Delete(recursive: true);
    }

    private sealed class PostgresFactory(string connectionString) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => OpenPostgres(connectionString);
    }
}
