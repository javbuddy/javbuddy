using System.Data.Common;
using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace Javbuddy.Tests.Data;

/// <summary>What the strategy every Postgres context runs with retries, and what it must leave alone. The errors are
/// injected; ClipActorRefreshDeadlockTests covers a real deadlock.</summary>
public sealed class PostgresDeadlockRetryStrategyTests : IDisposable
{
    private readonly FailingWrites failing = new();
    private readonly SaveCounter saves = new();
    private readonly TestDbContextFactory factory;

    public PostgresDeadlockRetryStrategyTests() => factory = new TestDbContextFactory(failing, saves);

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
