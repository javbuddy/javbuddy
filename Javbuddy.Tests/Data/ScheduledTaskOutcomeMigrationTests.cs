using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Javbuddy.Tests.Data;

/// <summary>The AddScheduledTaskOutcomeAndBaselines migration gives every finished run the outcome its success flag and
/// error message stand for, and leaves an unfinished run without one.</summary>
public sealed class ScheduledTaskOutcomeMigrationTests
{
    private const string PreviousSqliteMigration = "20261221102614_IndexCachedImageRoleIndex";
    private const string PreviousPostgresMigration = "20261221102641_IndexCachedImageRoleIndex";

    private static string InsertRuns(string trueValue, string falseValue) => $"""
        INSERT INTO "ScheduledTaskRuns" ("TaskName", "QueuedAt", "StartedAt", "EndedAt", "Success", "ErrorMessage") VALUES
            ('ok', '2026-12-01 00:00:00', '2026-12-01 00:00:00', '2026-12-01 00:05:00', {trueValue}, NULL),
            ('restart', '2026-12-02 00:00:00', '2026-12-02 00:00:00', '2026-12-02 00:05:00', {falseValue}, 'Interrupted by application restart/shutdown'),
            ('cancel', '2026-12-03 00:00:00', '2026-12-03 00:00:00', '2026-12-03 00:05:00', {falseValue}, 'Task was cancelled.'),
            ('boom', '2026-12-04 00:00:00', '2026-12-04 00:00:00', '2026-12-04 00:05:00', {falseValue}, 'boom'),
            ('running', '2026-12-05 00:00:00', '2026-12-05 00:00:00', NULL, {falseValue}, NULL)
        """;

    private static async Task AssertBackfilledAsync(AppDbContext db)
    {
        var outcomes = await db.ScheduledTaskRuns.ToDictionaryAsync(r => r.TaskName, r => r.Outcome);
        Assert.Equal(ScheduledTaskOutcome.Succeeded, outcomes["ok"]);
        Assert.Equal(ScheduledTaskOutcome.Interrupted, outcomes["restart"]);
        Assert.Equal(ScheduledTaskOutcome.Cancelled, outcomes["cancel"]);
        Assert.Equal(ScheduledTaskOutcome.Failed, outcomes["boom"]);
        Assert.Null(outcomes["running"]);
        Assert.Empty(await db.ScheduledTaskBaselines.ToListAsync());
    }

    [Fact]
    public async Task Sqlite_Upgrade_BackfillsTheOutcomeOfEveryFinishedRun()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection, JavbuddyDatabase.ConfigureSqlite).Options;

        await using (var db = new AppDbContext(options))
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(PreviousSqliteMigration);
            await db.Database.ExecuteSqlRawAsync(InsertRuns("1", "0"));
            await migrator.MigrateAsync();
        }

        await using (var db = new AppDbContext(options))
        {
            await AssertBackfilledAsync(db);
        }
    }

    [PostgresFact]
    public async Task Postgres_Upgrade_BackfillsTheOutcomeOfEveryFinishedRun()
    {
        var connectionString = TestPostgres.CreateEmptyDatabase();
        try
        {
            var builder = new DbContextOptionsBuilder<PostgresAppDbContext>();
            JavbuddyDatabase.Configure(builder, DatabaseProvider.Postgres, connectionString);

            await using (var db = new PostgresAppDbContext(builder.Options))
            {
                var migrator = db.GetService<IMigrator>();
                await migrator.MigrateAsync(PreviousPostgresMigration);
                await db.Database.ExecuteSqlRawAsync(InsertRuns("TRUE", "FALSE"));
                await migrator.MigrateAsync();
            }

            await using (var db = new PostgresAppDbContext(builder.Options))
            {
                await AssertBackfilledAsync(db);
            }
        }
        finally
        {
            TestPostgres.Drop(connectionString);
        }
    }
}
