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

    /// <summary>A disk too full for the pre-upgrade backup is named up front, rather than failing partway through it.</summary>
    [Fact]
    public void ThrowIfNoRoomForSqliteBackup_NamesWhatIsNeededWhere()
    {
        using var env = new BackupTestEnvironment();
        var size = new[] { "", "-wal" }.Select(suffix => new FileInfo(env.Location.DatabasePath + suffix))
            .Where(file => file.Exists).Sum(file => file.Length);

        var error = Assert.Throws<IOException>(() =>
            BackupRestoreApplier.ThrowIfNoRoomForSqliteBackup(env.Location, _ => ("/backups-volume", size - 1)));
        Assert.Contains("/backups-volume", error.Message, StringComparison.Ordinal);

        BackupRestoreApplier.ThrowIfNoRoomForSqliteBackup(env.Location, _ => ("/backups-volume", size));
    }

    /// <summary>Every schema a released build can leave on Postgres must be readable by this build's snapshot, or
    /// upgrading from it would refuse to start. Added tables and columns are left out of the read (<see cref="OlderSchema"/>);
    /// a column whose type this build reads differently fails this test: see "Pre-upgrade backups" in
    /// docs/database-workflow.md.</summary>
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

    /// <summary>The copy behind a Postgres snapshot reads a database at an older migration as the schema it has, so the
    /// pre-upgrade backup works when this build adds tables and columns. Shown on SQLite (the same EF Core copy, which
    /// runs locally), from just before a migration that added four tables and a NOT NULL column to three.</summary>
    [Fact]
    public async Task CopyIntoSnapshot_DatabaseBeforeAMigrationAddingTablesAndColumns_IsCopiedAsItWas()
    {
        using var env = new BackupTestEnvironment(migrateTo: "20261122174230_AddMovieFileContentType");
        OlderSchema schema;
        await using (var probe = OlderSchema.Current.OpenSqlite(env.Location.ConnectionString))
        {
            schema = await OlderSchema.OfAsync(probe);
        }
        Assert.Contains(typeof(ApexInheritedTag), schema.MissingTables);
        Assert.Contains((typeof(MovieTag), nameof(MovieTag.PropagatesDown)), schema.MissingColumns);
        await using (var old = schema.OpenSqlite(env.Location.ConnectionString))
        {
            var tag = new Tag { Name = "Older schema" };
            var movie = new Movie { Code = "ABC-123", Title = "Before the upgrade" };
            old.MovieTags.Add(new MovieTag { Movie = movie, Tag = tag });
            await old.SaveChangesAsync();
        }
        var snapshot = Path.Combine(root.FullName, "snapshot.db");

        await BackupDatabase.CopyIntoSnapshotAsync(s => s.OpenSqlite(env.Location.ConnectionString), snapshot, CancellationToken.None);

        await using var copy = OlderSchema.Current.OpenSqlite($"Data Source={snapshot};Pooling=False");
        Assert.Empty(await copy.Database.GetPendingMigrationsAsync());
        var movieTag = await copy.MovieTags.Include(mt => mt.Movie).Include(mt => mt.Tag).SingleAsync();
        Assert.Equal(("ABC-123", "Older schema"), (movieTag.Movie.Code, movieTag.Tag.Name));
        // The column the older database didn't have yet holds the migration's default, as restoring an older backup gives.
        Assert.False(movieTag.PropagatesDown);
        Assert.Empty(await copy.ApexInheritedTags.ToListAsync());
    }

    /// <summary>Postgres 0.16.0 added <c>CachedImages.PreviewCodec</c> after the baseline: a database at the baseline is
    /// what an older build leaves when this build adds a column. Its pre-upgrade backup succeeds, holds its rows, and
    /// restores.</summary>
    [PostgresFact]
    public async Task Postgres_SchemaWithoutAColumnThisBuildAdded_IsBackedUp_AndTheBackupRestores()
    {
        var (location, service, factory) = await CreatePostgresAtAsync("20261220121559_Baseline");
        OlderSchema schema;
        await using (var probe = OlderSchema.Current.OpenPostgres(location.ConnectionString))
        {
            schema = await OlderSchema.OfAsync(probe);
        }
        Assert.Contains((typeof(CachedImage), nameof(CachedImage.PreviewCodec)), schema.MissingColumns);
        await using (var old = schema.OpenPostgres(location.ConnectionString))
        {
            old.Tags.AddRange(new Tag { Name = "Kept 1" }, new Tag { Name = "Kept 2" });
            old.CachedImages.Add(new CachedImage { Code = "ABC-123", Role = "cover", Variant = "full", StorageId = Guid.NewGuid() });
            await old.SaveChangesAsync();
        }

        Assert.True(await DatabaseStartup.PrepareAsync(factory, location, time, NullLogger.Instance));

        var backup = Assert.Single(await service.ListAsync());
        Assert.Equal(BackupKind.PreUpgrade, backup.Kind);
        Assert.Equal(2, backup.Manifest.Tags);
        var extracted = Path.Combine(root.FullName, "pre-upgrade.db");
        await BackupArchive.ExtractDatabaseAsync(Path.Combine(location.Folder, backup.FileName), extracted, long.MaxValue, CancellationToken.None);
        await using (var copy = OlderSchema.Current.OpenSqlite($"Data Source={extracted};Pooling=False"))
        {
            var image = await copy.CachedImages.SingleAsync();
            Assert.Equal("ABC-123", image.Code);
            Assert.Null(image.PreviewCodec);
        }

        // Lose the data, then get it back from the pre-upgrade backup.
        await using (var db = factory.CreateDbContext())
        {
            await db.Tags.ExecuteDeleteAsync();
            await db.CachedImages.ExecuteDeleteAsync();
        }
        Assert.True((await service.StageRestoreAsync(backup.FileName)).Success);
        Assert.True(await DatabaseStartup.PrepareAsync(factory, location, time, NullLogger.Instance));

        Assert.False(service.RestorePending);
        await using (var db = factory.CreateDbContext())
        {
            Assert.Equal(2, await db.Tags.CountAsync());
            Assert.Equal("ABC-123", (await db.CachedImages.SingleAsync()).Code);
        }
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
        return (location, TestServices.BackupService(location, settings, time, NullLogger<BackupService>.Instance), factory);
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
