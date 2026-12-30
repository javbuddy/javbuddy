using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Backups;
using Javbuddy.Tests.Data;
using Javbuddy.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.Services.Backups;

/// <summary>The startup sequence around migrations: a database an older build left gets a <c>pre-upgrade</c> backup
/// before it is migrated, a fresh or current one gets none, a staged restore isn't snapshotted twice, and a failed backup
/// stops the upgrade. <see cref="OlderSchemaUpgradeTests"/> starts from every older schema.</summary>
[Collection(SqlitePoolCollection.Name)]
[Trait(SerialTests.Trait, SerialTests.Value)]
public sealed class DatabaseStartupTests : IDisposable
{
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
        var factory = new SqliteFileFactory(location.ConnectionString, new SqlitePragmaInterceptor());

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

    /// <summary>Versions before 0.22.0 gave every uncensored release of a day the same key.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sqlite_KeysOfAnOlderVersion_AreCorrected_WithoutLosingARecord(bool olderSchema)
    {
        using var env = new BackupTestEnvironment(migrateTo: olderSchema ? SqliteMigrations[^2] : null);
        await AddDeletedWithOldKeysAsync(env.Factory);

        await AssertKeysAreCorrectedAsync(env.Factory, env.Location, env.Time);
    }

    [Fact]
    public async Task Sqlite_RestoredBackupWithOldKeys_GetsThemCorrected()
    {
        using var env = new BackupTestEnvironment();
        await AddDeletedWithOldKeysAsync(env.Factory);
        var backup = await env.Service.CreateAsync(BackupKind.Manual);
        await using (var db = env.Factory.CreateDbContext()) await db.DeletedMovies.ExecuteDeleteAsync();
        Assert.True((await env.Service.StageRestoreAsync(backup.FileName)).Success);

        await AssertKeysAreCorrectedAsync(env.Factory, env.Location, env.Time);
    }

    [PostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Postgres_KeysOfAnOlderVersion_AreCorrected_WithoutLosingARecord(bool olderSchema)
    {
        var previous = MigrationsOf(TestPostgres.Open(TestPostgres.ServerConnectionString!))[^2];
        var (location, _, factory) = await CreatePostgresAtAsync(olderSchema ? previous : null);
        await AddDeletedWithOldKeysAsync(factory);

        await AssertKeysAreCorrectedAsync(factory, location, time);
    }

    /// <summary>A restore into Postgres is applied after the migrations, so the keys must be corrected after both.</summary>
    [PostgresFact]
    public async Task Postgres_RestoredBackupWithOldKeys_GetsThemCorrected()
    {
        var (location, service, factory) = await CreatePostgresAtAsync(migration: null);
        await AddDeletedWithOldKeysAsync(factory);
        var backup = await service.CreateAsync(BackupKind.Manual);
        await using (var db = factory.CreateDbContext()) await db.DeletedMovies.ExecuteDeleteAsync();
        Assert.True((await service.StageRestoreAsync(backup.FileName)).Success);

        await AssertKeysAreCorrectedAsync(factory, location, time);
    }

    private static async Task AddDeletedWithOldKeysAsync(IDbContextFactory<AppDbContext> factory)
    {
        await using var db = factory.CreateDbContext();
        db.DeletedMovies.AddRange(
            new DeletedMovie { Code = "1pondo-010120_001", NormalizedCode = "1PONDO010120_001", CanonicalKey = "PONDO-10120", Title = "First" },
            new DeletedMovie { Code = "1pondo-010120_002", NormalizedCode = "1PONDO010120_002", CanonicalKey = "PONDO-10120", Title = "Second" },
            new DeletedMovie { Code = "ABC-00123", NormalizedCode = "ABC00123", CanonicalKey = "ABC-123", Title = "Third" });
        await db.SaveChangesAsync();
    }

    /// <summary>Starts twice: the second start finds nothing to do.</summary>
    private static async Task AssertKeysAreCorrectedAsync(IDbContextFactory<AppDbContext> factory, BackupLocation location, TimeProvider time)
    {
        for (var start = 0; start < 2; start++)
        {
            Assert.True(await DatabaseStartup.PrepareAsync(factory, location, time, NullLogger.Instance));

            await using var db = factory.CreateDbContext();
            Assert.Equal(
                [
                    ("1pondo-010120_001", "1PONDO010120_001", "1PONDO-010120-001", "First"),
                    ("1pondo-010120_002", "1PONDO010120_002", "1PONDO-010120-002", "Second"),
                    ("ABC-00123", "ABC00123", "ABC-123", "Third"),
                ],
                (await db.DeletedMovies.OrderBy(m => m.Id).ToListAsync()).Select(m => (m.Code, m.NormalizedCode, m.CanonicalKey, m.Title)));
        }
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
        var migrations = MigrationsOf(TestPostgres.Open(TestPostgres.ServerConnectionString!));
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
            await OlderDatabase.DefaultRemovedColumnsAsync(old);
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

    /// <summary>SQLite rebuilds a table from the model, which declares no defaults, so <c>MoviePlaybacks.MovieCode</c> lost the
    /// one its migration gave it when a later migration rebuilt the table. The copy fills such a column in itself.</summary>
    [Fact]
    public async Task CopyIntoSnapshot_MissingColumnWhoseDefaultARebuildDropped_IsFilledIn()
    {
        using var env = new BackupTestEnvironment(migrateTo: "20261227104904_AddMoviePlayback");
        await AddPlaybackAsync(s => s.OpenSqlite(env.Location.ConnectionString));
        var snapshot = Path.Combine(root.FullName, "snapshot.db");

        await BackupDatabase.CopyIntoSnapshotAsync(s => s.OpenSqlite(env.Location.ConnectionString), snapshot, CancellationToken.None);

        await AssertPlaybackAsync(snapshot);
    }

    /// <summary>A missing column gets the default its migration gave the rows it found, read as the property's type, rather
    /// than an empty value; one that can be NULL stays out of the insert.</summary>
    [Fact]
    public async Task ForWritingInto_GivesMissingColumnsTheirMigrationsDefault()
    {
        using var env = new BackupTestEnvironment(migrateTo: "20261029085107_NameCollationsAndIndexCleanup");
        await using var db = env.Factory.CreateDbContext();

        var (schema, values) = (await OlderSchema.OfAsync(db)).ForWritingInto(db);

        Assert.Equal(true, values[(typeof(MinnanoAvSettings), nameof(MinnanoAvSettings.UseChallengeSolver))]);
        Assert.Equal(ActorPhotoMediaKind.Still, values[(typeof(ActorPhoto), nameof(ActorPhoto.MediaKind))]);
        Assert.Equal(MovieContentType.Censored, values[(typeof(MovieFile), nameof(MovieFile.ContentType))]);
        Assert.Contains((typeof(TorrentDownload), nameof(TorrentDownload.Ratio)), schema.MissingColumns);
        Assert.Empty(schema.MissingColumns.Intersect(values.Keys));
    }

    /// <summary>Without that, the pre-upgrade backup fails and the app refuses to start.</summary>
    [PostgresFact]
    public async Task Postgres_MissingColumnWhoseDefaultARebuildDropped_IsBackedUp_ThenMigrated()
    {
        var (location, service, factory) = await CreatePostgresAtAsync("20261227104909_AddMoviePlayback");
        await AddPlaybackAsync(s => s.OpenPostgres(location.ConnectionString));

        Assert.True(await DatabaseStartup.PrepareAsync(factory, location, time, NullLogger.Instance));

        await AssertPlaybackAsync(await ExtractAsync(location, Assert.Single(await service.ListAsync())));
    }

    private static async Task AddPlaybackAsync(Func<OlderSchema, AppDbContext> open)
    {
        await using var old = await OpenAtItsSchemaAsync(open);
        await OlderDatabase.DefaultRemovedColumnsAsync(old);
        old.MoviePlaybacks.Add(new MoviePlayback { Movie = new Movie { Code = "ABC-123" }, SecondsPlayed = 400 });
        await old.SaveChangesAsync();
    }

    private static async Task AssertPlaybackAsync(string snapshot)
    {
        await using var copy = OlderSchema.Current.OpenSqlite($"Data Source={snapshot};Pooling=False");
        var playback = await copy.MoviePlaybacks.Include(p => p.Movie).SingleAsync();
        // The migration's default: the copy does no data fix-ups.
        Assert.Equal(("ABC-123", 400, ""), (playback.Movie!.Code, playback.SecondsPlayed, playback.MovieCode));
        Assert.Equal(PlaybackKind.Movie, playback.Kind);
    }

    /// <summary>A context with only the tables and columns the database has at its last applied migration.</summary>
    private static async Task<AppDbContext> OpenAtItsSchemaAsync(Func<OlderSchema, AppDbContext> open)
    {
        await using var probe = open(OlderSchema.Current);
        return open(await OlderSchema.OfAsync(probe));
    }

    private async Task<string> ExtractAsync(BackupLocation location, BackupEntry backup)
    {
        var path = Path.Combine(root.FullName, $"{Guid.NewGuid():N}.db");
        await BackupArchive.ExtractDatabaseAsync(Path.Combine(location.Folder, backup.FileName), path, long.MaxValue, CancellationToken.None);
        return path;
    }

    /// <summary>The last migration that rebuilds a table: SQLite commits it partway, so one killed there can't run again.</summary>
    private const string RebuildingMigration = "20261222191433_DropTorrentDownloadSourceUrl";

    /// <summary>What a kill between that migration's two halves leaves: the copy it was filling is committed.</summary>
    private const string HalfOfRebuildingMigration = "CREATE TABLE \"ef_temp_TorrentDownloads\" (\"Id\" INTEGER NOT NULL PRIMARY KEY);";

    /// <summary>Docker restarts an app whose upgrade fails, over and over. The database is the same every time, so the first
    /// backup is enough, also when the upgrade was killed and left its lock.</summary>
    [Fact]
    public async Task Sqlite_UpgradeThatKeepsFailing_IsBackedUpOnce()
    {
        using var env = new BackupTestEnvironment(migrateTo: Before(RebuildingMigration));
        await env.AddTagsAsync(3);
        await ExecuteAsync(env, HalfOfRebuildingMigration);

        Assert.False(await StartAsync(env));
        var backup = Assert.Single(await env.Service.ListAsync());
        Assert.False(await StartAsync(env));
        await LeaveMigrationLockAsync(env);
        Assert.False(await StartAsync(env));

        Assert.Equal(backup, Assert.Single(await env.Service.ListAsync()));
        Assert.Empty(Directory.EnumerateDirectories(env.Location.Folder));
    }

    /// <summary>A killed upgrade that is simply run again: no second backup, and the upgrade finishes.</summary>
    [Fact]
    public async Task Sqlite_UpgradeKilledBeforeItChangedAnything_ReusesItsBackupAndFinishes()
    {
        using var env = new BackupTestEnvironment(migrateTo: SqliteMigrations[^2]);
        await env.AddTagsAsync(3);
        await BackupRestoreApplier.KeepPreUpgradeBackupAsync(env.Location, env.Time, NullLogger.Instance);
        await LeaveMigrationLockAsync(env);

        Assert.True(await StartAsync(env));

        Assert.Single(await env.Service.ListAsync());
        await using var db = env.Factory.CreateDbContext();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
    }

    /// <summary>The backup from before the first attempt is the one that helps, so a partly upgraded database gets its own
    /// and never passes for it.</summary>
    [Fact]
    public async Task Sqlite_UpgradeKilledPartway_KeepsTheBackupFromBeforeIt_AndThatRestores()
    {
        using var env = new BackupTestEnvironment(migrateTo: Before(RebuildingMigration));
        await env.AddTagsAsync(3);
        var before = await BackupRestoreApplier.KeepPreUpgradeBackupAsync(env.Location, env.Time, NullLogger.Instance);
        await ExecuteAsync(env, HalfOfRebuildingMigration);
        await LeaveMigrationLockAsync(env);

        Assert.False(await StartAsync(env));
        Assert.False(await StartAsync(env));

        Assert.Equal(2, (await env.Service.ListAsync()).Count);
        Assert.True(File.Exists(before.Path));

        Assert.True((await env.Service.StageRestoreAsync(Path.GetFileName(before.Path))).Success);
        Assert.True(await StartAsync(env));
        Assert.Equal(3, await env.TagCountAsync());
    }

    /// <summary>No pre-upgrade backup is made of a restored database before its first migration, so the log names the backups
    /// that exist, also at the next starts, which Docker does by itself.</summary>
    [Fact]
    public async Task Sqlite_UpgradeOfARestoredBackupFails_NamesTheBackupsThatHelp_UntilItWorks()
    {
        using var env = new BackupTestEnvironment(migrateTo: Before(RebuildingMigration));
        await env.AddTagsAsync(3);
        await ExecuteAsync(env, HalfOfRebuildingMigration);
        var backup = await env.Service.CreateAsync(BackupKind.Manual);
        await env.AddTagsAsync(1);
        Assert.True((await env.Service.StageRestoreAsync(backup.FileName)).Success);

        for (var start = 0; start < 2; start++)
        {
            var logger = new ListLogger<DatabaseStartupTests>();
            Assert.False(await DatabaseStartup.PrepareAsync(env.Factory, env.Location, env.Time, logger).WaitAsync(TimeSpan.FromMinutes(1)));

            var preRestore = Assert.Single(await env.Service.ListAsync(), e => e.Kind == BackupKind.PreRestore);
            Assert.Equal(4, preRestore.Manifest.Tags);
            var reason = Assert.Single(logger.Entries, e => e.Level == LogLevel.Critical).Message;
            Assert.Contains(backup.FileName, reason, StringComparison.Ordinal);
            Assert.Contains(Path.Combine(env.Location.Folder, preRestore.FileName), reason, StringComparison.Ordinal);
            // The first start makes none of a database it just restored; the second does, and says so.
            var preUpgrade = (await env.Service.ListAsync()).SingleOrDefault(e => e.Kind == BackupKind.PreUpgrade);
            Assert.Equal(start == 1, preUpgrade is not null);
            if (preUpgrade is null) Assert.DoesNotContain("pre-upgrade", reason, StringComparison.Ordinal);
            else Assert.Contains(Path.Combine(env.Location.Folder, preUpgrade.FileName), reason, StringComparison.Ordinal);
            Assert.False(env.Service.RestorePending);
        }

        await ExecuteAsync(env, "DROP TABLE \"ef_temp_TorrentDownloads\";");
        Assert.True(await StartAsync(env));
        Assert.Equal(3, await env.TagCountAsync());
        Assert.False(File.Exists(Path.Combine(env.Location.Folder, ".last-restore.json")));
    }

    private static string NoteOf(BackupTestEnvironment env) => Path.Combine(env.Location.Folder, ".last-restore.json");

    /// <summary>The restored backup's upgrade fails, the user goes back to the older version and uses it for months, and then an
    /// upgrade fails: the backups from around the restore lack those months.</summary>
    [Theory]
    [InlineData("used since")] // the same build again
    [InlineData("other build")]
    [InlineData("replaced by hand")]
    [InlineData("unreadable note")]
    public async Task Sqlite_LaterUpgradeFails_DoesNotNameTheBackupsOfAnOldRestore(string since)
    {
        using var env = new BackupTestEnvironment(migrateTo: Before(RebuildingMigration));
        await env.AddTagsAsync(3);
        await ExecuteAsync(env, HalfOfRebuildingMigration);
        var backup = await env.Service.CreateAsync(BackupKind.Manual);
        Assert.True((await env.Service.StageRestoreAsync(backup.FileName)).Success);
        Assert.False(await StartAsync(env));
        var note = await File.ReadAllTextAsync(NoteOf(env));

        switch (since)
        {
            case "used since":
                await ExecuteAsync(env, "UPDATE Tags SET Name = 'Gat 1' WHERE Name = 'Tag 1';");
                break;
            case "other build":
                var changed = System.Text.Json.Nodes.JsonNode.Parse(note)!;
                Assert.NotNull(changed["Build"]);
                changed["Build"] = "0.1.0";
                await File.WriteAllTextAsync(NoteOf(env), changed.ToJsonString());
                break;
            case "replaced by hand":
                SqliteConnection.ClearAllPools();
                await BackupArchive.ExtractDatabaseAsync(
                    Path.Combine(env.Location.Folder, backup.FileName), env.Location.DatabasePath + ".new", long.MaxValue, CancellationToken.None);
                File.Move(env.Location.DatabasePath + ".new", env.Location.DatabasePath, overwrite: true);
                break;
            case "unreadable note":
                await File.WriteAllTextAsync(NoteOf(env), "{");
                break;
        }

        var logger = new ListLogger<DatabaseStartupTests>();
        Assert.False(await DatabaseStartup.PrepareAsync(env.Factory, env.Location, env.Time, logger));

        var reason = Assert.Single(logger.Entries, e => e.Level == LogLevel.Critical).Message;
        Assert.Contains(DatabaseMigrations.MigrationFailedMessage, reason, StringComparison.Ordinal);
        Assert.DoesNotContain(backup.FileName, reason, StringComparison.Ordinal);
        Assert.Single(await env.Service.ListAsync(), e => e.Kind == BackupKind.PreUpgrade);
        Assert.False(File.Exists(NoteOf(env)));
    }

    /// <summary>A start killed while it migrates the restored database leaves no stamp of it, and the next one still names the
    /// backups that help.</summary>
    [Fact]
    public async Task Sqlite_StartKilledWhileUpgradingARestoredBackup_TheNextNamesTheBackupsThatHelp()
    {
        using var env = new BackupTestEnvironment(migrateTo: Before(RebuildingMigration));
        await env.AddTagsAsync(3);
        var backup = await env.Service.CreateAsync(BackupKind.Manual);
        Assert.True((await env.Service.StageRestoreAsync(backup.FileName)).Success);
        Assert.True(await BackupRestoreApplier.ApplyPendingAsync(env.Location, env.Time, NullLogger.Instance));
        await ExecuteAsync(env, HalfOfRebuildingMigration);
        await LeaveMigrationLockAsync(env);

        var logger = new ListLogger<DatabaseStartupTests>();
        Assert.False(await DatabaseStartup.PrepareAsync(env.Factory, env.Location, env.Time, logger).WaitAsync(TimeSpan.FromMinutes(1)));

        var reason = Assert.Single(logger.Entries, e => e.Level == LogLevel.Critical).Message;
        Assert.Contains(backup.FileName, reason, StringComparison.Ordinal);
        var preUpgrade = Assert.Single(await env.Service.ListAsync(), e => e.Kind == BackupKind.PreUpgrade);
        Assert.Contains(preUpgrade.FileName, reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sqlite_RestoredDatabaseCannotBeOpened_DoesNotSayThatNothingChanged()
    {
        using var env = new BackupTestEnvironment();
        var backup = await env.Service.CreateAsync(BackupKind.Manual);
        Assert.True((await env.Service.StageRestoreAsync(backup.FileName)).Success);
        var unopenable = new SqliteFileFactory($"Data Source={Path.Combine(root.FullName, "missing", "x.db")}", new SqlitePragmaInterceptor());
        var logger = new ListLogger<DatabaseStartupTests>();

        Assert.False(await DatabaseStartup.PrepareAsync(unopenable, env.Location, env.Time, logger));

        var reason = Assert.Single(logger.Entries, e => e.Level == LogLevel.Critical).Message;
        Assert.DoesNotContain("nothing was changed", reason, StringComparison.Ordinal);
        Assert.Contains(backup.FileName, reason, StringComparison.Ordinal);
        Assert.Contains(Assert.Single(await env.Service.ListAsync(), e => e.Kind == BackupKind.PreRestore).FileName, reason, StringComparison.Ordinal);
        Assert.Contains("ConnectionStrings__Default", reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sqlite_UpgradeWithoutARestoreFails_StillNamesThePreUpgradeBackup()
    {
        using var env = new BackupTestEnvironment(migrateTo: Before(RebuildingMigration));
        await ExecuteAsync(env, HalfOfRebuildingMigration);
        var logger = new ListLogger<DatabaseStartupTests>();

        Assert.False(await DatabaseStartup.PrepareAsync(env.Factory, env.Location, env.Time, logger));

        Assert.Contains(DatabaseMigrations.MigrationFailedMessage, Assert.Single(logger.Entries, e => e.Level == LogLevel.Critical).Message, StringComparison.Ordinal);
    }

    /// <summary>Going back to the old version, using it and upgrading again: the first backup lacks what changed since.</summary>
    [Fact]
    public async Task Sqlite_DatabaseChangedSinceTheBackup_IsBackedUpAgain()
    {
        using var env = new BackupTestEnvironment(migrateTo: SqliteMigrations[^2]);
        await env.AddTagsAsync(3);
        var first = await BackupRestoreApplier.KeepPreUpgradeBackupAsync(env.Location, env.Time, NullLogger.Instance);
        // The same number of rows, and the same size.
        await ExecuteAsync(env, "UPDATE Tags SET Name = 'Gat 1' WHERE Name = 'Tag 1';");

        var second = await BackupRestoreApplier.KeepPreUpgradeBackupAsync(env.Location, env.Time, NullLogger.Instance);

        Assert.False(second.Reused);
        Assert.NotEqual(first.Path, second.Path);
        Assert.Equal(2, (await env.Service.ListAsync()).Count);
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("damaged")]
    [InlineData("other kind")]
    public async Task Sqlite_UnusableEarlierBackup_IsNotReused(string problem)
    {
        using var env = new BackupTestEnvironment(migrateTo: SqliteMigrations[^2]);
        await env.AddTagsAsync(3);
        var (first, _) = await BackupRestoreApplier.KeepPreUpgradeBackupAsync(env.Location, env.Time, NullLogger.Instance);
        var bytes = await File.ReadAllBytesAsync(first);
        switch (problem)
        {
            case "truncated":
                await File.WriteAllBytesAsync(first, bytes[..(bytes.Length / 2)]);
                break;
            case "damaged":
                // Inside the compressed database, which comes first in the archive.
                bytes.AsSpan(bytes.Length / 2, 16).Fill(0xFF);
                await File.WriteAllBytesAsync(first, bytes);
                break;
            case "other kind":
                // Retention deletes automatic backups, so one can't stand in for the upgrade's.
                File.Move(first, first.Replace("pre-upgrade", "auto", StringComparison.Ordinal));
                break;
        }

        var second = await BackupRestoreApplier.KeepPreUpgradeBackupAsync(env.Location, env.Time, NullLogger.Instance);

        Assert.False(second.Reused);
        Assert.Equal(3, BackupArchive.ReadManifest(second.Path)!.Tags);
    }

    /// <summary>What a process killed while it wrote the backup leaves. Every start may be, so they'd fill the disk.</summary>
    [Fact]
    public async Task Sqlite_ScratchFolderOfAKilledStart_IsRemovedBeforeTheBackup()
    {
        using var env = new BackupTestEnvironment(migrateTo: SqliteMigrations[^2]);
        await env.AddTagsAsync(3);
        var leftover = Directory.CreateDirectory(Path.Combine(env.Location.Folder, ".tmp-deadbeef")).FullName;
        await File.WriteAllTextAsync(Path.Combine(leftover, "Javbuddy.db"), "partial");
        var pending = Directory.CreateDirectory(env.Location.PendingFolder).FullName;

        await BackupRestoreApplier.KeepPreUpgradeBackupAsync(env.Location, env.Time, NullLogger.Instance);

        Assert.False(Directory.Exists(leftover));
        Assert.True(Directory.Exists(pending));
        Assert.Single(await env.Service.ListAsync());
    }

    /// <summary>Where SQLite can't write the snapshot (a backup folder on a network share), the plain copy is reused too.</summary>
    [Fact]
    public async Task Sqlite_PlainCopyInsteadOfASnapshot_IsMadeAgainOnlyWhenTheDatabaseChanged()
    {
        using var env = new BackupTestEnvironment(migrateTo: SqliteMigrations[^2]);
        await env.AddTagsAsync(3);
        var location = env.Location with { ConnectionString = $"Data Source={Path.Combine(root.FullName, "missing", "x.db")}" };

        var first = await BackupRestoreApplier.KeepPreUpgradeBackupAsync(location, env.Time, NullLogger.Instance);
        await LeaveMigrationLockAsync(env);
        await ExecuteAsync(env, "DELETE FROM __EFMigrationsLock;");
        env.Time.Advance(TimeSpan.FromMinutes(1));
        var unchanged = await BackupRestoreApplier.KeepPreUpgradeBackupAsync(location, env.Time, NullLogger.Instance);
        await ExecuteAsync(env, "UPDATE Tags SET Name = 'Gat 1' WHERE Name = 'Tag 1';");
        var changed = await BackupRestoreApplier.KeepPreUpgradeBackupAsync(location, env.Time, NullLogger.Instance);

        Assert.False(first.Reused);
        Assert.Equal(first with { Reused = true }, unchanged);
        Assert.False(changed.Reused);
        Assert.Equal(2, Directory.GetDirectories(env.Location.Folder, "pre-upgrade-files-*").Length);
    }

    [PostgresFact]
    public async Task Postgres_UnchangedDatabase_ReusesItsBackup_AndAChangedOneDoesNot()
    {
        var migrations = MigrationsOf(TestPostgres.Open(TestPostgres.ServerConnectionString!));
        var (location, service, factory) = await CreatePostgresAtAsync(migrations[^2]);
        await AddTagsAsync(factory, "Before upgrade", 300);

        var first = await BackupRestoreApplier.KeepPreUpgradeBackupAsync(location, time, NullLogger.Instance);
        var unchanged = await BackupRestoreApplier.KeepPreUpgradeBackupAsync(location, time, NullLogger.Instance);
        await AddTagsAsync(factory, "Added", 1);
        var changed = await BackupRestoreApplier.KeepPreUpgradeBackupAsync(location, time, NullLogger.Instance);

        Assert.Equal(first with { Reused = true }, unchanged);
        Assert.False(changed.Reused);
        Assert.Equal(2, (await service.ListAsync()).Count);
    }

    /// <summary>A backup an earlier version made after an interrupted upgrade holds that upgrade's lock.</summary>
    [PostgresFact]
    public async Task Postgres_RestoreOfABackupHoldingAMigrationLock_DoesNotWaitForIt()
    {
        var (location, service, factory) = await CreatePostgresAtAsync(migration: null);
        using (var sqlite = new BackupTestEnvironment(migrateTo: SqliteMigrations[^2]))
        {
            await sqlite.AddTagsAsync(4);
            await LeaveMigrationLockAsync(sqlite);
            var backup = await sqlite.Service.CreateAsync(BackupKind.Manual);
            await using var archive = File.OpenRead(Path.Combine(sqlite.Location.Folder, backup.FileName));
            Assert.True((await service.ImportAsync(archive)).Success);
        }
        Assert.True((await service.StageRestoreAsync((await service.ListAsync()).Single().FileName)).Success);

        Assert.True(await DatabaseStartup.PrepareAsync(factory, location, time, NullLogger.Instance).WaitAsync(TimeSpan.FromMinutes(1)));

        Assert.False(service.RestorePending);
        await using var db = factory.CreateDbContext();
        Assert.Equal(4, await db.Tags.CountAsync());
    }

    private static string Before(string migration) => SqliteMigrations.TakeWhile(m => m != migration).Last();

    /// <summary>With a limit, so that a start waiting for a lock fails the test instead of hanging it.</summary>
    private static Task<bool> StartAsync(BackupTestEnvironment env) =>
        DatabaseStartup.PrepareAsync(env.Factory, env.Location, env.Time, NullLogger.Instance).WaitAsync(TimeSpan.FromMinutes(1));

    /// <summary>What EF Core writes before it migrates, and a kill leaves.</summary>
    private static Task LeaveMigrationLockAsync(BackupTestEnvironment env) =>
        ExecuteAsync(env, "INSERT INTO __EFMigrationsLock (Id, Timestamp) VALUES (1, '2026-11-01 03:59:00+00:00');");

    private static async Task ExecuteAsync(BackupTestEnvironment env, string sql)
    {
        await using var connection = new SqliteConnection(env.Location.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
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
            await using var db = TestPostgres.Open(connectionString);
            await db.GetService<IMigrator>().MigrateAsync(migration);
        }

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
        SqliteConnection.ClearAllPools();
        root.Delete(recursive: true);
    }
}
