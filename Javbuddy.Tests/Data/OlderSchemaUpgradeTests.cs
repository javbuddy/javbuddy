using System.Reflection;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Backups;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace Javbuddy.Tests.Data;

/// <summary>A database an older version left, with a row in every table, starts with this build and keeps every row and
/// value.</summary>
public sealed class OlderSchemaUpgradeTests : IDisposable
{
    /// <summary>The oldest Postgres schema a released build left (0.16.0, the first with Postgres support).</summary>
    private const string OldestReleasedPostgresMigration = "20261220172539_CachedImagePreviewCodec";

    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("javbuddy-older-schema-");
    private readonly BackupLocation location;
    private readonly SqliteFileFactory factory;

    public OlderSchemaUpgradeTests()
    {
        var path = Path.Combine(root.FullName, "Javbuddy.db");
        // Unpooled, so that nothing has to clear the process-wide pools and the class can run next to others.
        location = new BackupLocation(Path.Combine(root.FullName, "backups"), path, $"Data Source={path};Pooling=False");
        factory = new SqliteFileFactory(location.ConnectionString, new SqlitePragmaInterceptor());
    }

    [SqliteTheory]
    [MemberData(nameof(OlderSqliteSchemas))]
    public async Task Sqlite_OlderDatabase_KeepsEveryRow(string migration)
    {
        IReadOnlyDictionary<string, List<Dictionary<string, string?>>> before;
        await using (var db = factory.CreateDbContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(migration);
            await OlderDatabase.SeedEveryTableAsync(db);
            before = await OlderDatabase.ReadEveryTableAsync(db);
        }
        string[] tables = ["Movies", "MovieFiles", "Actors", "MovieActors", "Tags", "MovieTags", "Scenes", "TorrentDownloads"];
        Assert.All(tables, table => Assert.NotEmpty(before[table]));

        Assert.True(await DatabaseStartup.PrepareAsync(factory, location, new FakeTimeProvider(), NullLogger.Instance));

        await using var upgraded = factory.CreateDbContext();
        Assert.Empty(await upgraded.Database.GetPendingMigrationsAsync());
        OlderDatabase.AssertKept(before, await OlderDatabase.ReadEveryTableAsync(upgraded));
        Assert.Empty(await upgraded.Database.SqlQueryRaw<string>("SELECT \"table\" AS Value FROM pragma_foreign_key_check").ToListAsync());
        // Reads every row through the current model.
        await DatabaseCopier.ThrowIfIncompatibleAsync(upgraded, upgraded.Model);
    }

    /// <summary>Every schema since 0.16.0 that a Postgres database can be left at, the ones between two releases included (the
    /// <c>:edge</c> image has those), must be readable by this build's snapshot, or upgrading from it would refuse to start.
    /// Added tables and columns are left out of the read (<see cref="OlderSchema"/>); a column whose type this build reads
    /// differently fails this test: see "Pre-upgrade backups" in docs/database-workflow.md.</summary>
    [PostgresTheory]
    [MemberData(nameof(OlderPostgresSchemas))]
    public async Task Postgres_OlderDatabase_IsBackedUpAsItWas_AndKeepsEveryRow(string migration)
    {
        var connectionString = TestPostgres.CreateEmptyDatabase();
        try
        {
            await using var db = TestPostgres.Open(connectionString);
            await db.GetService<IMigrator>().MigrateAsync(migration);
            await OlderDatabase.SeedEveryTableAsync(db);
            var before = await OlderDatabase.ReadEveryTableAsync(db);
            var postgres = new BackupLocation(location.Folder, "", connectionString, DatabaseProvider.Postgres);

            Assert.True(await DatabaseStartup.PrepareAsync(new PostgresFactory(connectionString), postgres, new FakeTimeProvider(), NullLogger.Instance));

            var snapshot = Path.Combine(root.FullName, "snapshot.db");
            var archive = Assert.Single(Directory.GetFiles(postgres.Folder, "javbuddy-pre-upgrade-*.zip"));
            await BackupArchive.ExtractDatabaseAsync(archive, snapshot, long.MaxValue, CancellationToken.None);
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            OlderDatabase.AssertKept(before, await OlderDatabase.ReadEveryTableAsync(db));

            // Replaces every row with the backup's, which has to hold the same.
            await BackupDatabase.RestoreIntoPostgresAsync(snapshot, connectionString, CancellationToken.None);
            OlderDatabase.AssertKept(before, await OlderDatabase.ReadEveryTableAsync(db));
        }
        finally
        {
            TestPostgres.Drop(connectionString);
        }
    }

    /// <summary>Every schema but the current one. The first is 0.1.0's.</summary>
    public static TheoryData<string> OlderSqliteSchemas()
    {
        using var db = new SqliteFileFactory("Data Source=:memory:").CreateDbContext();
        return [.. db.Database.GetMigrations().SkipLast(1)];
    }

    public static TheoryData<string> OlderPostgresSchemas()
    {
        using var db = OpenPostgresOffline();
        return [.. db.Database.GetMigrations().SkipWhile(m => m != OldestReleasedPostgresMigration).SkipLast(1)];
    }

    [Theory]
    [MemberData(nameof(ContentTypes))]
    public async Task AddMovieFileContentType_GivesExistingFilesTheirMoviesContentType(MovieContentType type)
    {
        await using (var old = factory.CreateDbContext())
        {
            await old.GetService<IMigrator>().MigrateAsync("20261116070502_AddActorJellyfinServerId");
            await OlderDatabase.SeedEveryTableAsync(old);
            await old.Movies.ExecuteUpdateAsync(s => s.SetProperty(m => m.ContentType, type));
        }

        await using var upgraded = factory.CreateDbContext();
        await upgraded.Database.MigrateAsync();

        Assert.Equal(type, Assert.Single(await upgraded.MovieFiles.AsNoTracking().ToListAsync()).ContentType);
    }

    public static TheoryData<MovieContentType> ContentTypes() => [.. Enum.GetValues<MovieContentType>()];

    /// <summary>The pre-upgrade backup on Postgres writes a new column's default itself (see <see cref="OlderSchema.ForWritingInto"/>),
    /// so without one it would fail at a user's upgrade.</summary>
    [Theory]
    [InlineData(DatabaseProvider.Sqlite)]
    [InlineData(DatabaseProvider.Postgres)]
    public void EveryColumnMadeNotNull_HasADefaultValueInItsMigration(DatabaseProvider provider)
    {
        using var db = provider == DatabaseProvider.Sqlite ? factory.CreateDbContext() : OpenPostgresOffline();
        var migrations = db.GetService<IMigrationsAssembly>();

        var without = migrations.Migrations.SelectMany(m => migrations.CreateMigration(m.Value, db.Database.ProviderName!).UpOperations
            .OfType<ColumnOperation>()
            .Where(c => c is AddColumnOperation or AlterColumnOperation { OldColumn.IsNullable: true })
            .Where(c => c is { IsNullable: false, ComputedColumnSql: null, DefaultValue: null })
            .Select(c => $"{m.Key}: {c.Table}.{c.Name}")).ToList();

        Assert.True(without.Count == 0, "Give these a defaultValue (not a defaultValueSql):\n" + string.Join("\n", without));
    }

    [Fact]
    public async Task ForWritingInto_NotNullColumnWithoutAMigrationDefault_ThrowsNamingIt()
    {
        await using var db = factory.CreateDbContext();
        await db.GetService<IMigrator>().MigrateAsync("20261227160253_KeepCastOfDeletedMovies");
        var schema = await OlderSchema.OfAsync(db);
        await using var withoutDefaults = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(location.ConnectionString).ReplaceService<IMigrationsAssembly, NoMigrations>().Options);

        var ex = Assert.Throws<NotSupportedException>(() => schema.ForWritingInto(withoutDefaults));

        Assert.Matches(@"(NfoGenerations\.MadeAutomatically|TorrentDownloads\.(DeleteWhenSeeded|SortByHand)|ProwlarrSettings\.\w+)", ex.Message);
    }

    /// <summary>EF Core would give the new columns 0 and "", which none of these settings can be.</summary>
    [Theory]
    [InlineData(DatabaseProvider.Sqlite)]
    [InlineData(DatabaseProvider.Postgres)]
    public void TheSearchSettingsOfAnExistingInstall_AreTheDefaults(DatabaseProvider provider)
    {
        using var db = provider == DatabaseProvider.Sqlite ? factory.CreateDbContext() : OpenPostgresOffline();
        var migrations = db.GetService<IMigrationsAssembly>();
        var columns = migrations.Migrations.Where(m => m.Key.EndsWith("_AddWantedReleaseSearchSettings", StringComparison.Ordinal))
            .SelectMany(m => migrations.CreateMigration(m.Value, db.Database.ProviderName!).UpOperations.Cast<AddColumnOperation>())
            .ToDictionary(c => c.Name, c => c.DefaultValue);

        var defaults = new ProwlarrSettings();
        Assert.Equal(5, columns.Count);
        Assert.All(columns, c => Assert.Equal(
            c.Key switch
            {
                nameof(ProwlarrSettings.SearchIndexers) => "[]",
                nameof(ProwlarrSettings.SearchAgain) => defaults.SearchAgain.ToString(),
                _ => typeof(ProwlarrSettings).GetProperty(c.Key)!.GetValue(defaults),
            }, c.Value));
    }

    /// <summary>Stands in for migrations that give their columns no default.</summary>
    private sealed class NoMigrations : IMigrationsAssembly
    {
        public IReadOnlyDictionary<string, TypeInfo> Migrations => new Dictionary<string, TypeInfo>();
        public ModelSnapshot? ModelSnapshot => null;
        public Assembly Assembly => typeof(AppDbContext).Assembly;
        public string? FindMigrationId(string nameOrId) => null;
        public void AddMigrations(Assembly assembly) => throw new NotSupportedException();
        public Migration CreateMigration(TypeInfo migrationClass, string activeProvider) => throw new NotSupportedException();
    }

    private static PostgresAppDbContext OpenPostgresOffline() => TestPostgres.Open(TestPostgres.ServerConnectionString ?? "Host=localhost");

    public void Dispose() => root.Delete(recursive: true);
}
