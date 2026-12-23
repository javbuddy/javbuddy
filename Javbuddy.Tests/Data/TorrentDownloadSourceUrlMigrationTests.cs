using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Backups;
using Javbuddy.Tests.Services.Backups;
using Javbuddy.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.Data;

/// <summary>The DropTorrentDownloadSourceUrl migration removes the saved release links, which can hold the Prowlarr API
/// key, and nothing else: every download stays, on both providers, and an older backup that still has the links
/// restores without them.</summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class TorrentDownloadSourceUrlMigrationTests : IDisposable
{
    private const string Link = "http://prowlarr.test/1/download?apikey=prowlarr-secret&link=abc";

    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("javbuddy-source-url-");
    private readonly List<string> postgresDatabases = [];

    [Fact]
    public async Task Sqlite_Upgrade_DropsOnlyTheLinks_AndKeepsEveryDownload()
    {
        using var env = new BackupTestEnvironment(migrateTo: Before(SqliteContext("Data Source=:memory:")));

        await UpgradeAsync(env.Factory);
    }

    [PostgresFact]
    public async Task Postgres_Upgrade_DropsOnlyTheLinks_AndKeepsEveryDownload()
    {
        var connectionString = await CreateOlderPostgresAsync();

        await UpgradeAsync(new PostgresFactory(connectionString));
    }

    [Fact]
    public async Task Sqlite_RestoringABackupThatStillHasTheLinks_KeepsItsDownloads()
    {
        using var env = new BackupTestEnvironment(migrateTo: Before(SqliteContext("Data Source=:memory:")));
        await SeedAsync(env.Factory);
        var backup = await env.Service.CreateAsync(BackupKind.Manual);
        await using (var db = env.Factory.CreateDbContext())
        {
            await db.Database.MigrateAsync();
            await db.TorrentDownloads.ExecuteDeleteAsync();
        }
        Assert.True((await env.Service.StageRestoreAsync(backup.FileName)).Success);

        Assert.True(await DatabaseStartup.PrepareAsync(env.Factory, env.Location, env.Time, NullLogger.Instance));

        await AssertDownloadsAsync(env.Factory);
        Assert.DoesNotContain("SourceUrl", await ColumnsAsync(env.Factory));
    }

    [PostgresFact]
    public async Task Postgres_RestoringASqliteBackupThatStillHasTheLinks_KeepsItsDownloads()
    {
        using var older = new BackupTestEnvironment(migrateTo: Before(SqliteContext("Data Source=:memory:")));
        await SeedAsync(older.Factory);
        var backup = await older.Service.CreateAsync(BackupKind.Manual);
        var connectionString = TestPostgres.CreateMigratedDatabase();
        postgresDatabases.Add(connectionString);
        var (location, service, factory, time) = PostgresBackups(connectionString);
        await using (var archive = File.OpenRead(Path.Combine(older.Location.Folder, backup.FileName)))
        {
            Assert.True((await service.ImportAsync(archive)).Success);
        }
        Assert.True((await service.StageRestoreAsync((await service.ListAsync()).Single().FileName)).Success);

        Assert.True(await DatabaseStartup.PrepareAsync(factory, location, time, NullLogger.Instance));

        await AssertDownloadsAsync(factory);
    }

    /// <summary>What the CHANGELOG tells users about the backup the upgrade makes: on SQLite it is a copy of the file, links
    /// included; on Postgres it is written at the new schema, without them.</summary>
    [Fact]
    public async Task Sqlite_PreUpgradeBackup_StillHasTheLinks()
    {
        using var env = new BackupTestEnvironment(migrateTo: Before(SqliteContext("Data Source=:memory:")));
        await SeedAsync(env.Factory);

        Assert.True(await DatabaseStartup.PrepareAsync(env.Factory, env.Location, env.Time, NullLogger.Instance));

        Assert.True(await BackupHoldsTheLinkAsync(env.Location, env.Service));
        await AssertDownloadsAsync(env.Factory);
    }

    [PostgresFact]
    public async Task Postgres_PreUpgradeBackup_HasTheDownloadsWithoutTheLinks()
    {
        var (location, service, factory, time) = PostgresBackups(await CreateOlderPostgresAsync());
        await SeedAsync(factory);

        Assert.True(await DatabaseStartup.PrepareAsync(factory, location, time, NullLogger.Instance));

        Assert.False(await BackupHoldsTheLinkAsync(location, service));
        await using var copy = SqliteContext($"Data Source={Path.Combine(root.FullName, "extracted.db")};Pooling=False");
        Assert.Equal(["Release 1", "Release 2"], await copy.TorrentDownloads.OrderBy(d => d.Id).Select(d => d.ReleaseTitle).ToListAsync());
    }

    private static async Task UpgradeAsync(IDbContextFactory<AppDbContext> factory)
    {
        await SeedAsync(factory);
        var columnsBefore = await ColumnsAsync(factory);
        var schemaBefore = await OtherSchemaAsync(factory);
        Assert.Contains("SourceUrl", columnsBefore);

        await using (var db = factory.CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(MigrationId(db));
        }

        Assert.Equal(columnsBefore.Where(c => c != "SourceUrl"), await ColumnsAsync(factory));
        Assert.Equal(schemaBefore, await OtherSchemaAsync(factory));
        await AssertDownloadsAsync(factory);

        // Down brings the column back, empty, and Up drops it again.
        await using (var db = factory.CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(Before(factory.CreateDbContext()));
        }
        Assert.Equal(columnsBefore, await ColumnsAsync(factory));
        Assert.Equal(schemaBefore, await OtherSchemaAsync(factory));
        await AssertDownloadsAsync(factory);
        await using (var db = factory.CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(MigrationId(db));
        }
        await AssertDownloadsAsync(factory);

        await using var after = await OpenAtItsSchemaAsync(factory);
        after.TorrentDownloads.Add(new TorrentDownload { MovieId = (await after.Movies.SingleAsync()).Id, MovieCode = "URL-001" });
        await after.SaveChangesAsync();
        Assert.Equal(3, await after.TorrentDownloads.CountAsync());
    }

    /// <summary>A context without the columns that migrations after the database's last one add.</summary>
    private static async Task<AppDbContext> OpenAtItsSchemaAsync(IDbContextFactory<AppDbContext> factory)
    {
        await using var probe = factory.CreateDbContext();
        var schema = await OlderSchema.OfAsync(probe);
        var connectionString = probe.Database.GetConnectionString()!;
        return probe.Database.IsSqlite() ? schema.OpenSqlite(connectionString) : schema.OpenPostgres(connectionString);
    }

    /// <summary>Two downloads with a saved link, in a database that still has the column.</summary>
    private static async Task SeedAsync(IDbContextFactory<AppDbContext> factory)
    {
        await using var db = await OpenAtItsSchemaAsync(factory);
        var movie = new Movie { Code = "URL-001" };
        db.Movies.Add(movie);
        await db.SaveChangesAsync();
        db.TorrentDownloads.AddRange(Enumerable.Range(1, 2).Select(i => new TorrentDownload
        {
            MovieId = movie.Id,
            MovieCode = "URL-001",
            ReleaseTitle = $"Release {i}",
            Indexer = "Indexer",
            Size = 1234,
            Hash = $"hash{i}",
            ContentPath = "/downloads/x",
            Status = TorrentDownloadStatus.Seeding,
            Progress = 1,
            GrabbedAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
            SortedAt = new DateTime(2026, 1, 3, 3, 4, 5, DateTimeKind.Utc),
            ErrorMessage = "error",
        }));
        await db.SaveChangesAsync();
        // The model no longer has the column.
        Assert.Equal(2, await db.Database.ExecuteSqlAsync($"""UPDATE "TorrentDownloads" SET "SourceUrl" = {Link}"""));
    }

    private static async Task AssertDownloadsAsync(IDbContextFactory<AppDbContext> factory)
    {
        await using var db = await OpenAtItsSchemaAsync(factory);
        var rows = await db.TorrentDownloads.AsNoTracking().Include(d => d.Movie).OrderBy(d => d.Id).ToListAsync();
        Assert.Equal([1, 2], rows.Select(d => d.Id));
        Assert.Equal(["Release 1", "Release 2"], rows.Select(d => d.ReleaseTitle));
        Assert.Equal(["hash1", "hash2"], rows.Select(d => d.Hash));
        Assert.All(rows, d => Assert.Equal(
            ("URL-001", "URL-001", "Indexer", 1234L, "/downloads/x", TorrentDownloadStatus.Seeding, 1d, "error"),
            (d.Movie!.Code, d.MovieCode, d.Indexer, d.Size, d.ContentPath, d.Status, d.Progress, d.ErrorMessage)));
        Assert.All(rows, d => Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), d.GrabbedAt));
        Assert.All(rows, d => Assert.Equal(new DateTime(2026, 1, 3, 3, 4, 5, DateTimeKind.Utc), d.SortedAt));
    }

    /// <summary>TorrentDownloads' columns with their type and nullability, by name. Not their defaults: SQLite drops a
    /// column by rebuilding the table from the model, which has none, so the leftover default of AddedOutsideJavbuddy's
    /// own migration goes. EF Core always writes that column.</summary>
    private static async Task<List<string>> ColumnsAsync(IDbContextFactory<AppDbContext> factory)
    {
        await using var db = factory.CreateDbContext();
        var rows = await QueryAsync(db, db.Database.IsSqlite()
            ? """SELECT name || '|' || type || '|' || "notnull" FROM pragma_table_info('TorrentDownloads') ORDER BY name"""
            : """SELECT column_name || '|' || udt_name || '|' || is_nullable FROM information_schema.columns WHERE table_name = 'TorrentDownloads' ORDER BY column_name COLLATE "C" """);
        return [.. rows.Select(r => r.StartsWith("SourceUrl|", StringComparison.Ordinal) ? "SourceUrl" : r)];
    }

    /// <summary>Every other table's columns, and every index and foreign key in the database.</summary>
    private static async Task<List<string>> OtherSchemaAsync(IDbContextFactory<AppDbContext> factory)
    {
        await using var db = factory.CreateDbContext();
        return await QueryAsync(db, db.Database.IsSqlite()
            ? """
              SELECT type || '|' || name || '|' || coalesce(sql, '') FROM sqlite_master WHERE name <> 'TorrentDownloads'
              UNION ALL SELECT 'fk|' || "from" || '|' || "table" || '|' || "to" || '|' || on_delete FROM pragma_foreign_key_list('TorrentDownloads')
              ORDER BY 1
              """
            : """
              SELECT table_name || '|' || column_name || '|' || udt_name || '|' || is_nullable FROM information_schema.columns WHERE table_schema = 'public' AND table_name <> 'TorrentDownloads'
              UNION ALL SELECT indexdef FROM pg_indexes WHERE schemaname = 'public'
              UNION ALL SELECT conrelid::regclass || '|' || conname || '|' || pg_get_constraintdef(oid) FROM pg_constraint WHERE connamespace = 'public'::regnamespace
              ORDER BY 1
              """);
    }

    private static async Task<List<string>> QueryAsync(AppDbContext db, string sql)
    {
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
        return rows;
    }

    private async Task<bool> BackupHoldsTheLinkAsync(BackupLocation location, BackupService service)
    {
        var backup = Assert.Single(await service.ListAsync());
        Assert.Equal(BackupKind.PreUpgrade, backup.Kind);
        var extracted = Path.Combine(root.FullName, "extracted.db");
        await BackupArchive.ExtractDatabaseAsync(Path.Combine(location.Folder, backup.FileName), extracted, long.MaxValue, CancellationToken.None);
        return (await File.ReadAllBytesAsync(extracted)).AsSpan().IndexOf("prowlarr-secret"u8) >= 0;
    }

    private static string MigrationId(AppDbContext db) =>
        db.Database.GetMigrations().Single(m => m.EndsWith("_DropTorrentDownloadSourceUrl", StringComparison.Ordinal));

    /// <summary>The last migration that still has the column.</summary>
    private static string Before(AppDbContext context)
    {
        using (context)
        {
            var migrations = context.Database.GetMigrations().ToList();
            return migrations[migrations.IndexOf(MigrationId(context)) - 1];
        }
    }

    private async Task<string> CreateOlderPostgresAsync()
    {
        var connectionString = TestPostgres.CreateEmptyDatabase();
        postgresDatabases.Add(connectionString);
        var factory = new PostgresFactory(connectionString);
        await using var db = factory.CreateDbContext();
        await db.GetService<IMigrator>().MigrateAsync(Before(factory.CreateDbContext()));
        return connectionString;
    }

    private (BackupLocation, BackupService, PostgresFactory, FakeTimeProvider) PostgresBackups(string connectionString)
    {
        var location = new BackupLocation(Path.Combine(root.FullName, "backups"), "", connectionString, DatabaseProvider.Postgres);
        var factory = new PostgresFactory(connectionString);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 1, 4, 0, 0, TimeSpan.Zero));
        var settings = new BackupSettingsService(factory, new ConfigurationBuilder().Build());
        return (location, TestServices.BackupService(location, settings, time, NullLogger<BackupService>.Instance), factory, time);
    }

    private static AppDbContext SqliteContext(string connectionString) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connectionString).Options);

    public void Dispose()
    {
        foreach (var database in postgresDatabases) TestPostgres.Drop(database);
        SqliteConnection.ClearAllPools();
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
