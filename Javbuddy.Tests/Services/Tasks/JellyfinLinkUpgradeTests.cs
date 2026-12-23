using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Backups;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.MediaServer;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.Services.Backups;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Tasks;

/// <summary>Versions up to 0.16.1 could link a movie to a Jellyfin item with a similar code. After the real upgrade (or a
/// restore of an older backup) the first link sync clears those links once and looks the movies up again.</summary>
[Collection(SqlitePoolCollection.Name)]
public sealed class JellyfinLinkUpgradeTests : IDisposable
{
    private static readonly string[] LinkFields =
        [nameof(Movie.JellyfinItemId), nameof(Movie.JellyfinServerId), nameof(Movie.JellyfinLinkVerified), nameof(Movie.JellyfinCheckedAt), nameof(Movie.JellyfinRetryAt)];

    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("javbuddy-link-upgrade-");
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 23, 4, 0, 0, TimeSpan.Zero));
    private readonly List<string> databases = [];

    [Fact]
    public async Task Sqlite_Upgrade_ClearsTheOldLinksOnce()
    {
        using var env = new BackupTestEnvironment(migrateTo: MigrationBefore(new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:").Options)));
        await SeedOldLinksAsync(schema => schema.OpenSqlite(env.Location.ConnectionString));

        await UpgradeAndSyncAsync(env.Factory, env.Location, env.Time);
    }

    [PostgresFact]
    public async Task Postgres_Upgrade_ClearsTheOldLinksOnce()
    {
        var (factory, location, _) = CreatePostgres(MigrationBefore(OpenPostgres(TestPostgres.ServerConnectionString!)));
        await SeedOldLinksAsync(schema => schema.OpenPostgres(location.ConnectionString));

        await UpgradeAndSyncAsync(factory, location, time);
    }

    [Fact]
    public async Task Sqlite_RestoredBackup_OldLinksAreClearedAgain_NewOnesStay()
    {
        using var older = await OldBackupAsync();
        using var env = new BackupTestEnvironment();
        await RestoreAndSyncAsync(env.Factory, env.Location, env.Service, older);
    }

    [PostgresFact]
    public async Task Postgres_RestoredBackup_OldLinksAreClearedAgain_NewOnesStay()
    {
        using var older = await OldBackupAsync();
        var (factory, location, service) = CreatePostgres(migration: null);
        await RestoreAndSyncAsync(factory, location, service, older);
    }

    private async Task UpgradeAndSyncAsync(IDbContextFactory<AppDbContext> factory, BackupLocation location, TimeProvider clock)
    {
        Assert.True(await DatabaseStartup.PrepareAsync(factory, location, clock, NullLogger.Instance));
        var before = await SnapshotAsync(factory);
        Assert.Equal(OldLinks, await LinksAsync(factory)); // kept until Jellyfin answers

        var summary = await SyncAsync(factory);

        Assert.StartsWith("cleared 4 movie links made by an older version; ", summary);
        Assert.Equal(NewLinks, await LinksAsync(factory));
        Assert.Equal(before, await SnapshotAsync(factory));

        // Neither another start nor another sync clears the links made since.
        Assert.True(await DatabaseStartup.PrepareAsync(factory, location, clock, NullLogger.Instance));
        Assert.StartsWith("checked ", await SyncAsync(factory));
        Assert.Equal(NewLinks, await LinksAsync(factory));
    }

    private async Task RestoreAndSyncAsync(
        IDbContextFactory<AppDbContext> factory, BackupLocation location, BackupService service, BackupTestEnvironment older)
    {
        var backup = Assert.Single(await older.Service.ListAsync());
        await using (var archive = File.OpenRead(Path.Combine(older.Location.Folder, backup.FileName)))
        {
            Assert.True((await service.ImportAsync(archive)).Success);
        }
        var imported = Assert.Single(await service.ListAsync()).FileName;

        // Twice: the clear of the first time doesn't keep a second restore's links from being cleared.
        for (var i = 0; i < 2; i++)
        {
            await RestoreAsync(imported);
            Assert.Equal(OldLinks, await LinksAsync(factory));
            Assert.StartsWith("cleared 4 ", await SyncAsync(factory));
            Assert.Equal(NewLinks, await LinksAsync(factory));
        }

        var current = await service.CreateAsync(BackupKind.Manual);
        await RestoreAsync(current.FileName);
        Assert.StartsWith("checked ", await SyncAsync(factory));
        Assert.Equal(NewLinks, await LinksAsync(factory));

        async Task RestoreAsync(string fileName)
        {
            Assert.True((await service.StageRestoreAsync(fileName)).Success);
            Assert.True(await DatabaseStartup.PrepareAsync(factory, location, time, NullLogger.Instance));
            Assert.False(service.RestorePending);
        }
    }

    private static readonly string[] OldLinks = ["ABP-123=item-1234", "ABP-200=item-200", "ABP-300=item-300", "ABP-400=item-400"];

    /// <summary>ABP-123 opened ABP-1234 and gets its own item, ABP-200 gets the same one again, Jellyfin's search doesn't
    /// find ABP-300, and ABP-400 is only wanted.</summary>
    private static readonly string[] NewLinks = ["ABP-123=item-123", "ABP-200=item-200", "ABP-300=", "ABP-400="];

    private static async Task<string?> SyncAsync(IDbContextFactory<AppDbContext> factory)
    {
        var client = Substitute.For<IJellyfinClient>();
        client.GetLookupSettingsAsync(Arg.Any<CancellationToken>()).Returns(new JellyfinSettings());
        client.TestConnectionAsync(Arg.Any<CancellationToken>()).Returns(new MediaServerTestResult(true, "ok", ServerId: "srv"));
        client.LookupPersonAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new JellyfinPersonLookupResult(true, null));
        client.LookupMovieAsync(Arg.Any<string>(), Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new MediaServerLookupResult(true, [], null));
        client.LookupMovieAsync("ABP-123", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new MediaServerLookupResult(true, [Item("1234"), Item("123")], null));
        client.LookupMovieAsync("ABP-200", Arg.Any<JellyfinSettings>(), Arg.Any<CancellationToken>())
            .Returns(new MediaServerLookupResult(true, [Item("200")], null));
        return await TestServices.JellyfinLinkSyncTask(client, factory, new ConfigurationBuilder().Build())
            .RunAsync(CancellationToken.None, new Progress<TaskProgress>());

        static MediaServerItemDto Item(string number) => new() { Id = $"item-{number}", ServerId = "srv", Name = $"ABP-{number} Title" };
    }

    private static async Task<string[]> LinksAsync(IDbContextFactory<AppDbContext> factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        return [.. (await db.Movies.AsNoTracking().OrderBy(m => m.Id).ToListAsync()).Select(m => $"{m.Code}={m.JellyfinItemId}")];
    }

    /// <summary>Every value of the movies, actors and clips, apart from the movies' link fields.</summary>
    private static async Task<List<string>> SnapshotAsync(IDbContextFactory<AppDbContext> factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.Movies.LoadAsync();
        await db.Actors.LoadAsync();
        await db.MovieActors.LoadAsync();
        await db.Scenes.LoadAsync();
        return [.. db.ChangeTracker.Entries()
            .SelectMany(e => e.Properties
                .Where(p => e.Entity is not Movie || !LinkFields.Contains(p.Metadata.Name))
                .Select(p => $"{e.Metadata.ShortName()} {string.Join("/", e.Properties.Where(k => k.Metadata.IsPrimaryKey()).Select(k => k.CurrentValue))} {p.Metadata.Name}={p.CurrentValue}"))
            .Order(StringComparer.Ordinal)];
    }

    private async Task<BackupTestEnvironment> OldBackupAsync()
    {
        var env = new BackupTestEnvironment(migrateTo: MigrationBefore(new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite("Data Source=:memory:").Options)));
        await SeedOldLinksAsync(schema => schema.OpenSqlite(env.Location.ConnectionString));
        await env.Service.CreateAsync(BackupKind.Manual);
        return env;
    }

    /// <summary>What an older version left, written through the schema it had.</summary>
    private static async Task SeedOldLinksAsync(Func<OlderSchema, AppDbContext> open)
    {
        OlderSchema schema;
        await using (var probe = open(OlderSchema.Current))
        {
            schema = await OlderSchema.OfAsync(probe);
        }
        Assert.Contains((typeof(Movie), nameof(Movie.JellyfinLinkVerified)), schema.MissingColumns);

        var checkedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        await using var db = open(schema);
        Movie Linked(string number, string item, MovieStatus status = MovieStatus.Got) => new()
        {
            Code = $"ABP-{number}",
            Status = status,
            MetaTitle = $"Title {number}",
            IsFavorite = true,
            JellyfinItemId = item,
            JellyfinServerId = "srv",
            JellyfinCheckedAt = checkedAt,
        };
        foreach (var movie in new[] { Linked("123", "item-1234"), Linked("200", "item-200"), Linked("300", "item-300"), Linked("400", "item-400", MovieStatus.Missing) })
        {
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
        }
        var first = await db.Movies.OrderBy(m => m.Id).FirstAsync();
        db.MovieActors.Add(new MovieActor { Movie = first, Actor = new Actor { FirstName = "Yua", JellyfinPersonId = "person", JellyfinServerId = "srv" } });
        db.Scenes.Add(new Scene { Movie = first, Title = "Scene", StartSeconds = 10 });
        await db.SaveChangesAsync();
    }

    private static string MigrationBefore(AppDbContext db)
    {
        using (db)
        {
            var migrations = db.Database.GetMigrations().ToList();
            return migrations[migrations.FindIndex(m => m.EndsWith("_AddMovieJellyfinLinkVerified", StringComparison.Ordinal)) - 1];
        }
    }

    private (IDbContextFactory<AppDbContext> Factory, BackupLocation Location, BackupService Service) CreatePostgres(string? migration)
    {
        var connectionString = migration is null ? TestPostgres.CreateMigratedDatabase() : TestPostgres.CreateEmptyDatabase();
        databases.Add(connectionString);
        if (migration is not null)
        {
            using var db = OpenPostgres(connectionString);
            db.GetService<IMigrator>().Migrate(migration);
        }
        var location = new BackupLocation(Path.Combine(root.FullName, "backups"), "", connectionString, DatabaseProvider.Postgres);
        var factory = new PostgresFactory(connectionString);
        var settings = new BackupSettingsService(factory, new ConfigurationBuilder().Build());
        return (factory, location, TestServices.BackupService(location, settings, time, NullLogger<BackupService>.Instance));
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
        root.Delete(recursive: true);
    }

    private sealed class PostgresFactory(string connectionString) : IDbContextFactory<AppDbContext>
    {
        public AppDbContext CreateDbContext() => OpenPostgres(connectionString);
    }
}
