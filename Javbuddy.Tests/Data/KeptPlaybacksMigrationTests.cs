using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Javbuddy.Tests.Data;

/// <summary>The KeepPlaybacksOfDeletedMovies migration gives the playbacks recorded before it their movie's code, title and
/// length, and going back drops only those whose movie is gone.</summary>
public sealed class KeptPlaybacksMigrationTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("javbuddy-kept-playbacks-");

    [Fact]
    public Task Sqlite_Upgrade_FillsInTheMovie() =>
        UpgradeAsync(() => new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={Path.Combine(root.FullName, "app.db")};Pooling=False").Options));

    [PostgresFact]
    public async Task Postgres_Upgrade_FillsInTheMovie()
    {
        var connectionString = TestPostgres.CreateEmptyDatabase();
        try
        {
            await UpgradeAsync(new PostgresFactory(connectionString).CreateDbContext);
        }
        finally
        {
            TestPostgres.Drop(connectionString);
        }
    }

    private static async Task UpgradeAsync(Func<AppDbContext> open)
    {
        await using var db = open();
        var migrations = db.Database.GetMigrations().ToList();
        var index = migrations.FindIndex(m => m.EndsWith("_KeepPlaybacksOfDeletedMovies", StringComparison.Ordinal));
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync(migrations[index - 1]);
        await using (var older = await OpenAtItsSchemaAsync(open))
        {
            var titled = new Movie { Code = "OLD-001", MetaTitle = "A title", Title = "Another", MediaDurationSeconds = 7200 };
            titled.Playbacks.Add(new MoviePlayback { SecondsPlayed = 400 });
            var bare = new Movie { Code = "OLD-002", Title = "Only this" };
            bare.Playbacks.Add(new MoviePlayback { SecondsPlayed = 5 });
            older.Movies.AddRange(titled, bare);
            await older.SaveChangesAsync();
        }

        await migrator.MigrateAsync(migrations[index]);
        await using (var upgraded = await OpenAtItsSchemaAsync(open))
        {
            var kept = await upgraded.MoviePlaybacks.AsNoTracking().OrderBy(p => p.MovieCode).ToListAsync();
            Assert.Equal(
                [("OLD-001", "A title", 7200, 400), ("OLD-002", "Only this", null, 5)],
                kept.Select(p => (p.MovieCode, p.MovieTitle, p.MovieSeconds, p.SecondsPlayed)));
            await upgraded.Movies.Where(m => m.Code == "OLD-002").ExecuteDeleteAsync();
            Assert.Equal(1, await upgraded.MoviePlaybacks.CountAsync(p => p.MovieId == null));
        }

        await migrator.MigrateAsync(migrations[index - 1]);
        await using var reverted = await OpenAtItsSchemaAsync(open);
        Assert.Equal(400, await reverted.MoviePlaybacks.Select(p => p.SecondsPlayed).SingleAsync());
    }

    private static async Task<AppDbContext> OpenAtItsSchemaAsync(Func<AppDbContext> open)
    {
        await using var probe = open();
        var schema = await OlderSchema.OfAsync(probe);
        var connectionString = probe.Database.GetConnectionString()!;
        return probe.Database.IsSqlite() ? schema.OpenSqlite(connectionString) : schema.OpenPostgres(connectionString);
    }

    public void Dispose() => root.Delete(recursive: true);
}
