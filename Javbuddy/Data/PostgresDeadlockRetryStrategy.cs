using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Javbuddy.Data;

/// <summary>Runs a save, ExecuteUpdate or ExecuteDelete again when Postgres aborted it to break a deadlock (40P01). Its
/// transaction was rolled back whole and the other side goes on, so a rerun does what the first try would have. Inside an
/// explicit transaction nothing is retried: the transaction is aborted, or (a save, which EF Core rolls back to a savepoint)
/// still holds the locks of its earlier statements. Such code takes its locks in a fixed order instead (movies by id). Everything else fails as without a strategy.
/// Not derived from ExecutionStrategy: one that reports RetriesOnFailure makes EF Core buffer every query and refuse
/// explicit transactions.</summary>
public sealed class PostgresDeadlockRetryStrategy(ExecutionStrategyDependencies dependencies) : IExecutionStrategy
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
        retries < MaxRetries && context.Database.CurrentTransaction is null && IsDeadlock(ex);

    // A save wraps the error in a DbUpdateException.
    private static bool IsDeadlock(Exception ex) =>
        (ex as PostgresException ?? ex.InnerException as PostgresException)?.SqlState == PostgresErrorCodes.DeadlockDetected;

    // Apart by a random moment, so two writers that keep meeting don't stay in step.
    private static int Delay() => Random.Shared.Next(MaxDelayMilliseconds);
}
