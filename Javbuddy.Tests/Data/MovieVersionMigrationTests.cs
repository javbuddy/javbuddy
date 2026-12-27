using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Javbuddy.Tests.Data;

/// <summary>The AddMovieVersion migration keeps the movies already there, and they can be edited afterwards.</summary>
[Collection(SqlitePoolCollection.Name)]
[Trait(SerialTests.Trait, SerialTests.Value)]
public sealed class MovieVersionMigrationTests
{
    [Fact]
    public async Task Sqlite_Upgrade_KeepsTheMovies_AndTheyCanBeEdited()
    {
        var folder = Directory.CreateTempSubdirectory("javbuddy-movie-version-");
        try
        {
            // Not pooled, so the file can be deleted.
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={Path.Combine(folder.FullName, "test.db")};Pooling=False").Options;
            await UpgradeAsync(() => new AppDbContext(options));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [PostgresFact]
    public async Task Postgres_Upgrade_KeepsTheMovies_AndTheyCanBeEdited()
    {
        var connectionString = TestPostgres.CreateEmptyDatabase();
        try
        {
            var builder = new DbContextOptionsBuilder<PostgresAppDbContext>();
            JavbuddyDatabase.Configure(builder, DatabaseProvider.Postgres, connectionString);
            await UpgradeAsync(() => new PostgresAppDbContext(builder.Options));
        }
        finally
        {
            TestPostgres.Drop(connectionString);
        }
    }

    private static async Task UpgradeAsync(Func<AppDbContext> open)
    {
        await using (var db = open())
        {
            var migrations = db.Database.GetMigrations().ToList();
            var added = migrations.FindIndex(m => m.EndsWith("_AddMovieVersion", StringComparison.Ordinal));
            await db.Database.MigrateAsync();
            db.Movies.Add(new Movie { Code = "VER-001", MetaTitle = "Old", MetaStudio = "Studio" });
            await db.SaveChangesAsync();
            // Back to the schema before the column, with the movie in it, then up again as an upgrade does.
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(migrations[added - 1]);
            await migrator.MigrateAsync();
        }

        await using (var db = open())
        {
            var movie = await db.Movies.SingleAsync();
            Assert.Equal((0, "Old", "Studio"), (movie.Version, movie.MetaTitle, movie.MetaStudio));
            movie.MetaTitle = "New";
            await db.SaveChangesAsync();
        }

        await using (var db = open())
        {
            var movie = await db.Movies.AsNoTracking().SingleAsync();
            Assert.Equal((1, "New"), (movie.Version, movie.MetaTitle));
        }
    }
}
