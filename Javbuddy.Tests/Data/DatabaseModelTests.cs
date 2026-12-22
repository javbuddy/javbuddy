using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.Data;

/// <summary>Each provider has its own migrations, so a model change needs a migration for both; these fail until it has.</summary>
public class DatabaseModelTests
{
    [Fact]
    public void SqliteMigrations_CoverTheModel()
    {
        using var db = new SqliteDesignTimeDbContextFactory().CreateDbContext([]);

        Assert.False(db.Database.HasPendingModelChanges(),
            "The SQLite model changed without a migration: dotnet ef migrations add <Name> --context AppDbContext --output-dir Migrations/Sqlite");
    }

    [Fact]
    public void PostgresMigrations_CoverTheModel()
    {
        using var db = new PostgresDesignTimeDbContextFactory().CreateDbContext([]);

        Assert.False(db.Database.HasPendingModelChanges(),
            "The Postgres model changed without a migration: dotnet ef migrations add <Name> --context PostgresAppDbContext --output-dir Migrations/Postgres");
    }

    [Fact]
    public void EachProvider_OnlySeesItsOwnMigrations()
    {
        using var sqlite = new SqliteDesignTimeDbContextFactory().CreateDbContext([]);
        using var postgres = new PostgresDesignTimeDbContextFactory().CreateDbContext([]);

        var sqliteMigrations = sqlite.Database.GetMigrations().ToList();
        var postgresMigrations = postgres.Database.GetMigrations().ToList();

        Assert.NotEmpty(sqliteMigrations);
        Assert.NotEmpty(postgresMigrations);
        Assert.Empty(sqliteMigrations.Intersect(postgresMigrations));
        Assert.Contains(sqliteMigrations, m => m.EndsWith("_Baseline", StringComparison.Ordinal));
        Assert.Contains(postgresMigrations, m => m.EndsWith("_Baseline", StringComparison.Ordinal));
    }

    /// <summary>Scene, highlight and apex rows are looked up by Role + Index (+ Variant) with no Code, so they need an index that
    /// leads with those columns; the unique (Code, Role, Index, Variant) one can't be sought without a Code. Eviction deletes rows
    /// by StorageId alone.</summary>
    [Theory]
    [InlineData(nameof(CachedImage.Role), nameof(CachedImage.Index), nameof(CachedImage.Variant))]
    [InlineData(nameof(CachedImage.StorageId))]
    public void CachedImages_HasAnIndexForTheCodeLessLookups(params string[] columns)
    {
        using var db = new SqliteDesignTimeDbContextFactory().CreateDbContext([]);

        Assert.Contains(db.Model.FindEntityType(typeof(CachedImage))!.GetIndexes(), i => i.Properties.Select(p => p.Name).SequenceEqual(columns));
    }

    /// <summary>Change detection compares these with the file system's timestamps to the tick, which a Postgres timestamp
    /// (microseconds) can't hold; a new one must be marked FileTimestamp in AppDbContext.</summary>
    [Fact]
    public void Postgres_StoresEveryFileTimestampAsExactTicks()
    {
        using var db = new PostgresDesignTimeDbContextFactory().CreateDbContext([]);

        var fileTimestamps = db.Model.GetEntityTypes()
            .SelectMany(e => e.GetProperties())
            .Where(p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(DateTime) && p.Name.Contains("LastWrite", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(6, fileTimestamps.Count);
        Assert.All(fileTimestamps, p => Assert.Equal("bigint", p.GetColumnType()));
    }

    [Fact]
    public void Postgres_StoresEveryStringUnbounded()
    {
        using var db = new PostgresDesignTimeDbContextFactory().CreateDbContext([]);

        var strings = db.Model.GetEntityTypes()
            .SelectMany(e => e.GetProperties())
            .Where(p => (p.GetTypeMapping().Converter?.ProviderClrType ?? p.ClrType) == typeof(string))
            .ToList();

        // Includes lists stored as JSON, such as a discovered movie's cast.
        Assert.Contains(strings, p => p.Name == "ActressNames");
        Assert.All(strings, p => Assert.Contains(p.GetColumnType(), new[] { "text", PostgresAppDbContext.CaseInsensitiveTextType }));
    }

    [PostgresFact]
    public async Task Postgres_StoresTextLongerThanItsMaxLength()
    {
        var postgres = TestPostgres.CreateMigratedDatabase();
        try
        {
            var url = "http://prowlarr/download?link=" + new string('l', 3000);
            await using (var db = PostgresContext(postgres))
            {
                var movie = new Movie { Code = "LONG-1", Title = new string('A', 310), NfoConflictDetails = new string('d', 5000) };
                db.Movies.Add(movie);
                db.DiscoveredMovieCandidates.Add(new DiscoveredMovieCandidate
                {
                    Code = "LONG-1",
                    Title = "t",
                    Studio = "s",
                    SourceName = "src",
                    ActressNames = [.. Enumerable.Range(0, 100).Select(i => $"伊藤舞雪{i}")],
                });
                await db.SaveChangesAsync();
                db.TorrentDownloads.Add(new TorrentDownload { MovieId = movie.Id, MovieCode = "LONG-1", SourceUrl = url });
                await db.SaveChangesAsync();
            }

            await using var read = PostgresContext(postgres);
            var stored = await read.Movies.SingleAsync();
            Assert.Equal(310, stored.Title!.Length);
            Assert.Equal(5000, stored.NfoConflictDetails!.Length);
            Assert.Equal(url, (await read.TorrentDownloads.SingleAsync()).SourceUrl);
            Assert.Equal(100, (await read.DiscoveredMovieCandidates.SingleAsync()).ActressNames.Count);
        }
        finally
        {
            TestPostgres.Drop(postgres);
        }
    }

    [Theory]
    [InlineData(null, DatabaseProvider.Sqlite)]
    [InlineData("Sqlite", DatabaseProvider.Sqlite)]
    [InlineData("postgres", DatabaseProvider.Postgres)]
    [InlineData("PostgreSQL", DatabaseProvider.Postgres)]
    public void ParseProvider_AcceptsTheDocumentedNames(string? value, DatabaseProvider expected) =>
        Assert.Equal(expected, JavbuddyDatabase.ParseProvider(value));

    [Fact]
    public void ParseProvider_RejectsAnUnknownProvider() =>
        Assert.Throws<InvalidOperationException>(() => JavbuddyDatabase.ParseProvider("MySql"));

    private static PostgresAppDbContext PostgresContext(string connectionString)
    {
        var options = new DbContextOptionsBuilder<PostgresAppDbContext>();
        JavbuddyDatabase.Configure(options, DatabaseProvider.Postgres, connectionString);
        return new PostgresAppDbContext(options.Options);
    }
}
