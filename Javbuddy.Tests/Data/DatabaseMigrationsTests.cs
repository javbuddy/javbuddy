using Javbuddy.Data;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;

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
            Assert.True(await DatabaseMigrations.MigrateAtStartupAsync(db.Database, NullLogger.Instance));
        }

        Assert.Equal(all, await AppliedAsync());
    }

    [Fact]
    public async Task MigrateAtStartupAsync_DatabaseMigratedByANewerBuild_RefusesWithoutMigrating()
    {
        var pending = await RecordHistoryAsync(leaveLastPending: true, FutureMigration);

        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal([FutureMigration], await DatabaseMigrations.FindUnknownAppliedAsync(db.Database));
            Assert.False(await DatabaseMigrations.MigrateAtStartupAsync(db.Database, NullLogger.Instance));
        }

        var applied = await AppliedAsync();
        Assert.DoesNotContain(pending, applied);
        Assert.Contains(FutureMigration, applied);
    }

    [Fact]
    public void NewerDatabaseMessage_NamesTheUnknownMigrationsAndUsesTheBackupCheckWording()
    {
        var message = DatabaseMigrations.NewerDatabaseMessage([FutureMigration]);

        Assert.Contains("made by a newer version of Javbuddy than this one", message);
        Assert.Contains(FutureMigration, message);
    }
}
