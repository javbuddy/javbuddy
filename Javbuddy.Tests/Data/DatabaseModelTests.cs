using Javbuddy.Data;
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
}
