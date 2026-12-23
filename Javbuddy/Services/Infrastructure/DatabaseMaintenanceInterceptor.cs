using System.Data.Common;
using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Javbuddy.Services.Infrastructure;

/// <summary>Turns SQLite's "database is locked" into a <see cref="DatabaseMaintenanceException"/> when the vacuum
/// (<see cref="DatabaseMaintenanceGate"/>) ran while the statement waited for the lock. A lock error at any other time is
/// left as it is, and so is one of the vacuum itself. The statement has already waited out its command timeout (30 s) by
/// then, so a save during a short vacuum still goes through. Registered after the other save interceptors, which have to
/// hear of the failed save first. SQLite only: PostgreSQL's vacuum locks nobody out.</summary>
public sealed class DatabaseMaintenanceInterceptor(DatabaseMaintenanceGate gate)
    : SaveChangesInterceptor, IDbCommandInterceptor, IDbTransactionInterceptor
{
    private const int SqliteBusy = 5; // SQLITE_BUSY: another connection holds the lock

    public void CommandFailed(DbCommand command, CommandErrorEventData eventData)
    {
        if (!command.CommandText.StartsWith("VACUUM", StringComparison.Ordinal) && IsCausedByMaintenance(eventData.Exception, eventData.Duration))
            throw new DatabaseMaintenanceException(eventData.Exception);
    }

    public Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        CommandFailed(command, eventData);
        return Task.CompletedTask;
    }

    // EF Core reports no event for a transaction that fails to start, which already takes the write lock (BEGIN IMMEDIATE),
    // so it is started here.
    public InterceptionResult<DbTransaction> TransactionStarting(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result)
    {
        if (result.HasResult) return result;
        var started = Stopwatch.GetTimestamp();
        try
        {
            return InterceptionResult<DbTransaction>.SuppressWithResult(connection.BeginTransaction(eventData.IsolationLevel));
        }
        catch (SqliteException ex) when (IsCausedByMaintenance(ex, Stopwatch.GetElapsedTime(started)))
        {
            throw new DatabaseMaintenanceException(ex);
        }
    }

    // Microsoft.Data.Sqlite has no asynchronous I/O: its BeginTransactionAsync is the same call.
    public ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(TransactionStarting(connection, eventData, result));
    }

    // A save wraps its statement's failure in a DbUpdateException, which callers take for a conflict and pages show as
    // "An error occurred while saving the entity changes".
    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        if (eventData.Exception is DbUpdateException { InnerException: DatabaseMaintenanceException maintenance })
            throw new DatabaseMaintenanceException(maintenance.InnerException);
    }

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        SaveChangesFailed(eventData);
        return Task.CompletedTask;
    }

    private bool IsCausedByMaintenance(Exception exception, TimeSpan waited) =>
        exception is SqliteException { SqliteErrorCode: SqliteBusy } && gate.WasExclusiveWithin(waited);
}
