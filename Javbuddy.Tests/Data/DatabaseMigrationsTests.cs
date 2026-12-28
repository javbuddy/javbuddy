using Javbuddy.Data;
using Javbuddy.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Javbuddy.Tests.Data;

public sealed class DatabaseMigrationsTests : IDisposable
{
    private const string FutureMigration = "29991231235959_FromANewerBuild";

    private readonly TestDbContextFactory factory = new();

    public void Dispose() => factory.Dispose();

    /// <summary>Records this build's migrations as applied, plus <paramref name="extra"/>, leaving the last one pending
    /// when <paramref name="leaveLastPending"/>. Returns the pending one, if any. On SQLite the test database is created
    /// from the model, so only its history is written; applying the pending migration there would fail, which a test that
    /// expects nothing to be applied also catches.</summary>
    private async Task<string?> RecordHistoryAsync(bool leaveLastPending, params string[] extra)
    {
        await using var db = await factory.CreateDbContextAsync();
        var history = db.GetService<IHistoryRepository>();
        await history.CreateIfNotExistsAsync();
        var all = db.Database.GetMigrations().ToList();
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToHashSet();
        var pending = leaveLastPending ? all[^1] : null;
        foreach (var id in all.Where(m => m != pending && !applied.Contains(m)).Concat(extra))
        {
            await db.Database.ExecuteSqlRawAsync(history.GetInsertScript(new HistoryRow(id, "11.0.0")));
        }
        if (pending is not null && applied.Contains(pending))
        {
            await db.Database.ExecuteSqlRawAsync(history.GetDeleteScript(pending));
        }
        return pending;
    }

    private async Task<List<string>> AppliedAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return [.. await db.Database.GetAppliedMigrationsAsync()];
    }

    [Fact]
    public async Task MigrateAtStartupAsync_DatabaseFromThisBuild_Starts()
    {
        await RecordHistoryAsync(leaveLastPending: false);

        List<string> all;
        await using (var db = await factory.CreateDbContextAsync())
        {
            all = [.. db.Database.GetMigrations()];
            Assert.Empty(await DatabaseMigrations.FindUnknownAppliedAsync(db.Database));
            Assert.True(await DatabaseMigrations.MigrateAtStartupAsync(db.Database, NullLogger.Instance, TimeProvider.System, NoBackupExpected));
        }

        Assert.Equal(all, await AppliedAsync());
    }

    /// <summary>The backup runs before anything is migrated; when it fails, the app refuses to start and the database
    /// keeps the schema the previous build left.</summary>
    [Fact]
    public async Task MigrateAtStartupAsync_PendingMigrationsAndTheBackupFails_RefusesWithoutMigrating()
    {
        var pending = await RecordHistoryAsync(leaveLastPending: true);
        var backedUp = 0;

        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.False(await DatabaseMigrations.MigrateAtStartupAsync(db.Database, NullLogger.Instance, TimeProvider.System, async _ =>
            {
                backedUp++;
                Assert.DoesNotContain(pending, await AppliedAsync());
                throw new IOException("No space left on device");
            }));
        }

        Assert.Equal(1, backedUp);
        Assert.DoesNotContain(pending, await AppliedAsync());
    }

    [Fact]
    public async Task MigrateAtStartupAsync_DatabaseMigratedByANewerBuild_DoesNotBackUp()
    {
        await RecordHistoryAsync(leaveLastPending: true, FutureMigration);

        await using var db = await factory.CreateDbContextAsync();
        Assert.False(await DatabaseMigrations.MigrateAtStartupAsync(db.Database, NullLogger.Instance, TimeProvider.System, NoBackupExpected));
    }

    private static Task NoBackupExpected(CancellationToken ct) =>
        throw new Xunit.Sdk.XunitException("No backup was expected: there is nothing to upgrade.");

    [Fact]
    public async Task MigrateAtStartupAsync_DatabaseMigratedByANewerBuild_RefusesWithoutMigrating()
    {
        var pending = await RecordHistoryAsync(leaveLastPending: true, FutureMigration);

        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal([FutureMigration], await DatabaseMigrations.FindUnknownAppliedAsync(db.Database));
            Assert.False(await DatabaseMigrations.MigrateAtStartupAsync(db.Database, NullLogger.Instance, TimeProvider.System));
        }

        var applied = await AppliedAsync();
        Assert.DoesNotContain(pending, applied);
        Assert.Contains(FutureMigration, applied);
    }

    /// <summary>A brand-new install: the database has no migration history table yet (on SQLite, an empty file), so
    /// there is nothing to refuse and the startup migration builds the whole schema.</summary>
    [Fact]
    public async Task MigrateAtStartupAsync_EmptyDatabase_CreatesTheSchema()
    {
        string? postgres = TestPostgres.Enabled ? TestPostgres.CreateEmptyDatabase() : null;
        // Kept open, since an in-memory database lives only as long as its connection.
        await using var sqlite = new SqliteConnection("DataSource=:memory:");
        await sqlite.OpenAsync();
        try
        {
            await using var db = OpenEmpty(postgres, sqlite);
            Assert.Empty(await DatabaseMigrations.FindUnknownAppliedAsync(db.Database));
            // A fresh install has nothing to back up.
            Assert.True(await DatabaseMigrations.MigrateAtStartupAsync(db.Database, NullLogger.Instance, TimeProvider.System, NoBackupExpected));
            Assert.Equal(db.Database.GetMigrations(), await db.Database.GetAppliedMigrationsAsync());
        }
        finally
        {
            if (postgres is not null) TestPostgres.Drop(postgres);
        }
    }

    /// <summary>On Postgres the database itself may not exist yet; <c>Migrate</c> creates it, so the check must not
    /// fail first.</summary>
    [PostgresFact]
    public async Task MigrateAtStartupAsync_PostgresDatabaseThatDoesNotExistYet_CreatesIt()
    {
        var connectionString = new NpgsqlConnectionStringBuilder(TestPostgres.ServerConnectionString)
        {
            Database = $"jbtest_missing_{Guid.NewGuid():N}",
        }.ConnectionString;
        try
        {
            await using var db = OpenEmpty(connectionString, sqlite: null);
            Assert.Empty(await DatabaseMigrations.FindUnknownAppliedAsync(db.Database));
            Assert.True(await DatabaseMigrations.MigrateAtStartupAsync(db.Database, NullLogger.Instance, TimeProvider.System, NoBackupExpected));
            Assert.Equal(db.Database.GetMigrations(), await db.Database.GetAppliedMigrationsAsync());
        }
        finally
        {
            TestPostgres.Drop(connectionString);
        }
    }

    /// <summary>INF-9: the reason is said, naming the setting but never its value, instead of an unhandled exception.</summary>
    [Theory]
    [InlineData("Host=127.0.0.1;Port=1;Username=javbuddy;Password=hunter2;Database=javbuddy;Timeout=5")]
    [InlineData("Host=postgres.invalid;Username=javbuddy;Password=hunter2;Database=javbuddy;Timeout=5")]
    public async Task MigrateAtStartupAsync_PostgresServerUnreachable_RefusesNamingTheSetting(string connectionString)
    {
        await using var db = OpenEmpty(connectionString, sqlite: null);

        await AssertRefusedAsCannotOpenAsync(db);
    }

    [Theory]
    [InlineData("missing-folder/javbuddy.db")]
    [InlineData("a-folder")]
    [InlineData("not-a-database.db")]
    public async Task MigrateAtStartupAsync_SqliteFileThatCannotBeOpened_RefusesNamingTheSetting(string file)
    {
        using var directory = new TempDirectory();
        directory.AddMovieFolder("a-folder");
        await File.WriteAllTextAsync(Path.Combine(directory.Path, "not-a-database.db"), new string('x', 4096));
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={Path.Combine(directory.Path, file)};Pooling=False", JavbuddyDatabase.ConfigureSqlite).Options);

        await AssertRefusedAsCannotOpenAsync(db);
    }

    [Fact]
    public async Task MigrateAtStartupAsync_UpToDateSqliteFileIsReadOnly_RefusesNamingTheSetting()
    {
        if (!RestrictedFolder.Applies) return;
        using var directory = new TempDirectory();
        var file = Path.Combine(directory.Path, "javbuddy.db");
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={file};Pooling=False", JavbuddyDatabase.ConfigureSqlite).Options);
        await db.Database.MigrateAsync();

        using var readOnly = new RestrictedFolder(file, UnixFileMode.UserRead);
        await AssertRefusedAsCannotOpenAsync(db);
    }

    private static async Task AssertRefusedAsCannotOpenAsync(AppDbContext db)
    {
        var logger = new ListLogger<DatabaseMigrationsTests>();

        Assert.False(await DatabaseMigrations.MigrateAtStartupAsync(db.Database, logger, TimeProvider.System, NoBackupExpected));

        var refusal = Assert.Single(logger.Entries, e => e.Level == LogLevel.Critical);
        Assert.StartsWith("Refusing to start.", refusal.Message);
        Assert.Contains("ConnectionStrings__Default", refusal.Message);
        Assert.DoesNotContain("hunter2", refusal.Message + refusal.Exception);
    }

    private static AppDbContext OpenEmpty(string? postgres, SqliteConnection? sqlite)
    {
        if (postgres is not null)
        {
            var options = new DbContextOptionsBuilder<PostgresAppDbContext>();
            JavbuddyDatabase.Configure(options, DatabaseProvider.Postgres, postgres);
            return new PostgresAppDbContext(options.Options);
        }

        return new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(sqlite!, JavbuddyDatabase.ConfigureSqlite).Options);
    }

    [Fact]
    public void NewerDatabaseMessage_NamesTheUnknownMigrationsAndUsesTheBackupCheckWording()
    {
        var message = DatabaseMigrations.NewerDatabaseMessage([FutureMigration]);

        Assert.Contains("made by a newer version of Javbuddy than this one", message);
        Assert.Contains(FutureMigration, message);
    }
}
