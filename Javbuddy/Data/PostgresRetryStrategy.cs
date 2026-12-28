using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Javbuddy.Data;

/// <summary>Runs a save, ExecuteUpdate or ExecuteDelete again when Postgres aborted it to break a deadlock (40P01). Its
/// transaction was rolled back whole and the other side goes on, so a rerun does what the first try would have. The same
/// goes for a statement, a query included, whose session the server ended (57P01): after a normal restart or upgrade every
/// pooled connection is dead, which shows when a statement is sent on one. Npgsql then empties the pool, so the rerun gets a
/// new connection. Two cases aren't retried, since a write may have been committed: a connection lost without that message,
/// and a commit that ends in it (see <see cref="FailedCommitMarker"/>). Inside an
/// explicit transaction nothing is retried: the transaction is aborted, or (a save, which EF Core rolls back to a savepoint)
/// still holds the locks of its earlier statements. Such code takes its locks in a fixed order instead (movies by id). Everything else fails as without a strategy.
/// Not derived from ExecutionStrategy: one that reports RetriesOnFailure makes EF Core buffer every query and refuse
/// explicit transactions.</summary>
public sealed class PostgresRetryStrategy(ExecutionStrategyDependencies dependencies) : IExecutionStrategy
{
    private const int MaxRetries = 5;
    private const int MaxDelayMilliseconds = 100;

    public bool RetriesOnFailure => false;

    public TResult Execute<TState, TResult>(
        TState state,
        Func<DbContext, TState, TResult> operation,
        Func<DbContext, TState, ExecutionResult<TResult>>? verifySucceeded)
    {
        var context = dependencies.CurrentContext.Context;
        for (var retries = 0; ; retries++)
        {
            try
            {
                return operation(context, state);
            }
            catch (Exception ex) when (ShouldRetry(context, ex, retries))
            {
                Thread.Sleep(Delay());
            }
        }
    }

    public async Task<TResult> ExecuteAsync<TState, TResult>(
        TState state,
        Func<DbContext, TState, CancellationToken, Task<TResult>> operation,
        Func<DbContext, TState, CancellationToken, Task<ExecutionResult<TResult>>>? verifySucceeded,
        CancellationToken cancellationToken = default)
    {
        var context = dependencies.CurrentContext.Context;
        for (var retries = 0; ; retries++)
        {
            try
            {
                return await operation(context, state, cancellationToken);
            }
            catch (Exception ex) when (ShouldRetry(context, ex, retries))
            {
                await Task.Delay(Delay(), cancellationToken);
            }
        }
    }

    private static bool ShouldRetry(DbContext context, Exception ex, int retries) =>
        retries < MaxRetries && context.Database.CurrentTransaction is null && IsRolledBackWhole(ex);

    // A save wraps the error in a DbUpdateException.
    private static bool IsRolledBackWhole(Exception ex) =>
        (ex as PostgresException ?? ex.InnerException as PostgresException) is { } error
        && (error.SqlState == PostgresErrorCodes.DeadlockDetected
            || (error.SqlState == PostgresErrorCodes.AdminShutdown && !FailedCommitMarker.IsMarked(error)));

    // Apart by a random moment, so two writers that keep meeting don't stay in step.
    private static int Delay() => Random.Shared.Next(MaxDelayMilliseconds);
}

/// <summary>Marks the error of a failed commit for <see cref="PostgresRetryStrategy"/>. A server that shuts down can end the
/// session after it committed but before it said so (when it logs the commit's duration, for one), so running the save
/// again could store it twice.</summary>
public sealed class FailedCommitMarker : DbTransactionInterceptor
{
    private const string Key = "Javbuddy.FailedCommit";

    public static FailedCommitMarker Instance { get; } = new();

    private FailedCommitMarker()
    {
    }

    public static bool IsMarked(Exception ex) => ex.Data.Contains(Key);

    public override void TransactionFailed(DbTransaction transaction, TransactionErrorEventData eventData) => Mark(eventData);

    public override Task TransactionFailedAsync(DbTransaction transaction, TransactionErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Mark(eventData);
        return Task.CompletedTask;
    }

    private static void Mark(TransactionErrorEventData eventData)
    {
        if (eventData.Action == "Commit") eventData.Exception.Data[Key] = true;
    }
}
