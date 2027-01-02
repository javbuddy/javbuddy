using System.Data.Common;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Nfo;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using NSubstitute;

namespace Javbuddy.Tests.Data;

/// <summary>What the strategy every Postgres context runs with retries, and what it must leave alone. The errors are
/// injected, except for the ended sessions; ClipActorRefreshDeadlockTests covers a real deadlock.</summary>
public sealed class PostgresRetryStrategyTests : IDisposable
{
    private readonly FailingWrites failing = new();
    private readonly SaveCounter saves = new();
    private readonly TestDbContextFactory factory;

    public PostgresRetryStrategyTests() => factory = new TestDbContextFactory(failing, saves);

    public void Dispose() => factory.Dispose();

    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Save_IsRunAgain_WithoutRunningTheSaveInterceptorsAgain(bool async)
    {
        await using var db = await factory.CreateDbContextAsync();
        // In a transaction of EF's own, which must not count as an explicit one.
        db.Database.AutoTransactionBehavior = AutoTransactionBehavior.Always;
        var movie = new Movie { Code = "RETRY-001", Scenes = { new Scene { StartSeconds = 1 } } };
        db.Movies.Add(movie);
        failing.Fail(times: 2);

        if (async) await db.SaveChangesAsync();
        else db.SaveChanges();

        Assert.Equal(0, failing.Remaining);
        Assert.Equal(1, saves.Count);
        await using var check = await factory.CreateDbContextAsync();
        Assert.Equal(movie.Id, (await check.Scenes.SingleAsync()).MovieId);
        Assert.Equal(1, await check.Movies.CountAsync());
    }

    [PostgresFact]
    public async Task BulkUpdateAndDelete_AreRunAgain()
    {
        await using var db = await factory.CreateDbContextAsync();
        db.Movies.Add(new Movie { Code = "RETRY-001" });
        await db.SaveChangesAsync();

        failing.Fail(times: 1);
        Assert.Equal(1, await db.Movies.ExecuteUpdateAsync(s => s.SetProperty(m => m.Title, "updated")));
        failing.Fail(times: 1);
        Assert.Equal(1, await db.Movies.Where(m => m.Title == "updated").ExecuteDeleteAsync());
        Assert.Equal(0, failing.Remaining);
    }

    [PostgresFact]
    public async Task InsideAnExplicitTransaction_NothingIsRunAgain()
    {
        await using var db = await factory.CreateDbContextAsync();
        await using var transaction = await db.Database.BeginTransactionAsync();
        db.Movies.Add(new Movie { Code = "RETRY-001" });

        failing.Fail(times: 2);
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(1, failing.Remaining);
        await Assert.ThrowsAsync<PostgresException>(() => db.Movies.ExecuteUpdateAsync(s => s.SetProperty(m => m.Title, "updated")));
        Assert.Equal(0, failing.Remaining);
    }

    /// <summary>It counts what the tag is on and deletes it in an explicit transaction, which has to run again whole.</summary>
    [PostgresFact]
    public async Task IgnoringATag_IsRunAgainWhole()
    {
        var tag = await factory.AddAsync(new Tag { Name = "Beach 2024" });
        var movie = await factory.AddAsync(new Movie { Code = "RETRY-001", MovieTags = { new MovieTag { TagId = tag.Id } } });
        failing.Fail(times: 2);

        var result = await TestServices.TagService(factory, Substitute.For<INfoSyncService>()).IgnoreAsync(tag.Id);

        Assert.Equal(0, failing.Remaining);
        Assert.Equal([movie.Id], Assert.Single(result.TakenOff!.Tags).OwnMovieIds);
        await using var check = await factory.CreateDbContextAsync();
        Assert.Equal(0, await check.Tags.CountAsync());
        Assert.Equal("Beach 2024", (await check.IgnoredTags.SingleAsync()).Value);
    }

    [PostgresFact]
    public async Task OtherErrors_AreNotRetried_AndADeadlockOnlySoOften()
    {
        await using var db = await factory.CreateDbContextAsync();
        db.Movies.Add(new Movie { Code = "RETRY-001" });

        failing.Fail(times: 2, PostgresErrorCodes.UniqueViolation);
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(1, failing.Remaining);

        // The first try and five more. (Npgsql reports a deadlocked save as a DbUpdateConcurrencyException.)
        failing.Fail(times: 7);
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(1, failing.Remaining);
    }

    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AfterAServerRestart_TheFirstQueryAndTheFirstSaveWork(bool async)
    {
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(0, await db.Movies.CountAsync());

        await EndSessionsAsync(db);
        Assert.Equal(0, async ? await db.Movies.CountAsync() : db.Movies.Count());

        await EndSessionsAsync(db);
        Assert.Empty(async ? await db.Movies.ToListAsync() : db.Movies.ToList());

        await EndSessionsAsync(db);
        // Two statements, so EF Core saves them in a transaction of its own.
        db.Movies.Add(new Movie { Code = "RETRY-001", Scenes = { new Scene { StartSeconds = 1 } } });
        if (async) await db.SaveChangesAsync();
        else db.SaveChanges();

        await using var check = await factory.CreateDbContextAsync();
        Assert.Equal(1, await check.Movies.CountAsync());
        Assert.Equal(1, await check.Scenes.CountAsync());
    }

    [PostgresFact]
    public async Task AfterAServerRestart_ASnapshotReadWorks_ButAnotherTransactionIsNotRunAgain()
    {
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(0, await db.Movies.CountAsync());

        await EndSessionsAsync(db);
        Assert.Empty(await db.ReadSnapshotAsync(() => db.Movies.ToListAsync()));

        await EndSessionsAsync(db);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var error = await Assert.ThrowsAsync<PostgresException>(() => db.Movies.CountAsync());
        Assert.Equal(PostgresErrorCodes.AdminShutdown, error.SqlState);
    }

    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASaveWhoseCommitReportsAnEndedSession_IsNotRunAgain(bool async)
    {
        using var endedAfterCommit = new TestDbContextFactory(new EndedAfterCommit());
        await using var db = await endedAfterCommit.CreateDbContextAsync();
        db.Database.AutoTransactionBehavior = AutoTransactionBehavior.Always;
        db.Movies.Add(new Movie { Code = "RETRY-001" });

        // Run again, it would fail on the movie's unique code instead.
        var error = async
            ? await Record.ExceptionAsync(() => db.SaveChangesAsync())
            : Record.Exception(() => db.SaveChanges());

        Assert.Equal(PostgresErrorCodes.AdminShutdown, (error as PostgresException ?? error?.InnerException as PostgresException)?.SqlState);
        await using var check = await endedAfterCommit.CreateDbContextAsync();
        Assert.Equal(1, await check.Movies.CountAsync());
    }

    [PostgresFact]
    public async Task AfterAServerRestart_TheMigrationStateAndTheSizeCanBeRead()
    {
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(0, await db.Movies.CountAsync());

        await EndSessionsAsync(db);
        Assert.NotEmpty(await db.Database.GetAppliedMigrationsAsync());

        await EndSessionsAsync(db);
        Assert.True(await PostgresMaintenance.GetSizeBytesAsync(db.Database, CancellationToken.None) > 0);
    }

    /// <summary>Ends this database's sessions as a server restart does, leaving dead connections in the pool.</summary>
    private static async Task EndSessionsAsync(AppDbContext db)
    {
        await using var connection = new NpgsqlConnection(
            new NpgsqlConnectionStringBuilder(TestPostgres.ServerConnectionString) { Pooling = false }.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FILTER (WHERE pg_terminate_backend(pid, 5000)) FROM pg_stat_activity WHERE datname = $1", connection)
        {
            Parameters = { new() { Value = db.Database.GetDbConnection().Database } },
        };
        Assert.NotEqual(0L, await command.ExecuteScalarAsync());
    }

    /// <summary>Fails the next writes with a Postgres error.</summary>
    private sealed class FailingWrites : DbCommandInterceptor
    {
        private string sqlState = "";
        public int Remaining { get; private set; }

        public void Fail(int times, string sqlState = PostgresErrorCodes.DeadlockDetected)
        {
            Remaining = times;
            this.sqlState = sqlState;
        }

        private void ThrowIfDue(CommandEventData eventData)
        {
            if (Remaining == 0 || eventData.CommandSource is not (CommandSource.SaveChanges or CommandSource.ExecuteUpdate or CommandSource.ExecuteDelete)) return;
            Remaining--;
            throw new PostgresException("injected", "ERROR", "ERROR", sqlState);
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            ThrowIfDue(eventData);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            ThrowIfDue(eventData);
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            ThrowIfDue(eventData);
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>Reports an ended session once the commit has gone through.</summary>
    private sealed class EndedAfterCommit : DbTransactionInterceptor
    {
        private static PostgresException Error() => new("injected", "FATAL", "FATAL", PostgresErrorCodes.AdminShutdown);

        public override void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => throw Error();

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) =>
            throw Error();
    }

    private sealed class SaveCounter : SaveChangesInterceptor
    {
        public int Count { get; private set; }

        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Count++;
            return result;
        }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }
}
