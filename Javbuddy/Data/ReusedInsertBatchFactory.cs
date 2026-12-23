using System.Data.Common;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Update;

namespace Javbuddy.Data;

/// <summary>
/// Makes a context's inserts run as one command per table, reused for every row, instead of a new one per row. EF Core
/// still tracks and orders the rows, writes the SQL and converts the values; only its provider's habit of building,
/// parsing and discarding the same command for each row on SQLite goes, which was most of the time a copy of a whole
/// database took. For <see cref="DatabaseCopier"/>'s SQLite target (see <see cref="OlderSchema.OpenSqlite"/>), not for the
/// app's own contexts: these inserts don't reach EF Core's command log or command interceptors.
/// Anything but a plain insert (an update, a delete, a row with a value the database generates) runs as EF Core's own
/// command. EF Core creates one factory per context, so commands are never shared between contexts.
/// </summary>
public sealed class ReusedInsertBatchFactory(ModificationCommandBatchFactoryDependencies dependencies) : IModificationCommandBatchFactory
{
    private readonly Dictionary<string, TableInsert> _inserts = new(StringComparer.Ordinal);
    private IDbContextTransaction? _transaction;

    public ModificationCommandBatch Create() => new Batch(this);

    /// <summary>The insert command for the row's table, holding the row's values.</summary>
    private DbCommand CommandFor(IReadOnlyModificationCommand row, IRelationalConnection connection)
    {
        // EF Core keeps the connection open for as long as a transaction, and closing it ends the prepared statements.
        if (_transaction != connection.CurrentTransaction)
        {
            foreach (var old in _inserts.Values)
            {
                old.Command.Dispose();
            }
            _inserts.Clear();
            _transaction = connection.CurrentTransaction;
        }

        var columns = row.ColumnModifications;
        if (!_inserts.TryGetValue(row.TableName, out var insert) || !insert.Fits(columns))
        {
            insert?.Command.Dispose();
            _inserts[row.TableName] = insert = Prepare(row, connection);
        }

        var command = insert.Command;
        command.Parameters.Clear();
        for (var i = 0; i < columns.Count; i++)
        {
            command.Parameters.Add(columns[i].TypeMapping!.CreateParameter(
                command, insert.ParameterNames[i], columns[i].Value, columns[i].IsNullable));
        }
        return command;
    }

    private TableInsert Prepare(IReadOnlyModificationCommand row, IRelationalConnection connection)
    {
        var sql = new StringBuilder();
        dependencies.UpdateSqlGenerator.AppendInsertOperation(sql, row, commandPosition: 0, out _);
        var command = connection.DbConnection.CreateCommand();
        command.CommandText = sql.ToString();
        command.Transaction = connection.CurrentTransaction?.GetDbTransaction();
        if (connection.CommandTimeout is { } timeout)
        {
            command.CommandTimeout = timeout;
        }
        return new TableInsert(
            command,
            [.. row.ColumnModifications.Select(c => c.Column)],
            [.. row.ColumnModifications.Select(c => dependencies.SqlGenerationHelper.GenerateParameterName(c.ParameterName!))]);
    }

    private sealed record TableInsert(DbCommand Command, IColumnBase?[] Columns, string[] ParameterNames)
    {
        /// <summary>Whether a row writes exactly this command's columns.</summary>
        public bool Fits(IReadOnlyList<IColumnModification> columns)
        {
            if (columns.Count != Columns.Length)
            {
                return false;
            }
            for (var i = 0; i < Columns.Length; i++)
            {
                if (!ReferenceEquals(columns[i].Column, Columns[i]))
                {
                    return false;
                }
            }
            return true;
        }
    }

    private sealed class Batch(ReusedInsertBatchFactory factory) : ModificationCommandBatch
    {
        private readonly List<IReadOnlyModificationCommand> _rows = [];
        private bool _areMoreBatchesExpected;

        public override IReadOnlyList<IReadOnlyModificationCommand> ModificationCommands => _rows;

        public override bool RequiresTransaction => true;

        public override bool AreMoreBatchesExpected => _areMoreBatchesExpected;

        public override bool TryAddCommand(IReadOnlyModificationCommand modificationCommand)
        {
            _rows.Add(modificationCommand);
            return true;
        }

        public override void Complete(bool moreBatchesExpected) => _areMoreBatchesExpected = moreBatchesExpected;

        public override void Execute(IRelationalConnection connection)
        {
            foreach (var row in _rows)
            {
                if (!IsPlainInsert(row))
                {
                    EfCoreBatch(row).Execute(connection);
                    continue;
                }
                try
                {
                    factory.CommandFor(row, connection).ExecuteNonQuery();
                }
                catch (DbException ex)
                {
                    throw Failure(row, ex);
                }
            }
        }

        public override async Task ExecuteAsync(IRelationalConnection connection, CancellationToken cancellationToken = default)
        {
            foreach (var row in _rows)
            {
                if (!IsPlainInsert(row))
                {
                    await EfCoreBatch(row).ExecuteAsync(connection, cancellationToken);
                    continue;
                }
                try
                {
                    await factory.CommandFor(row, connection).ExecuteNonQueryAsync(cancellationToken);
                }
                catch (DbException ex)
                {
                    throw Failure(row, ex);
                }
            }
        }

        private static bool IsPlainInsert(IReadOnlyModificationCommand row) =>
            row is { EntityState: EntityState.Added, StoreStoredProcedure: null }
            && row.ColumnModifications.All(c => c is { IsWrite: true, IsRead: false });

        private SingularModificationCommandBatch EfCoreBatch(IReadOnlyModificationCommand row)
        {
            var batch = new SingularModificationCommandBatch(factory.Dependencies);
            batch.TryAddCommand(row);
            batch.Complete(moreBatchesExpected: false);
            return batch;
        }

        private static DbUpdateException Failure(IReadOnlyModificationCommand row, DbException ex) =>
            new($"Could not insert a row into {row.TableName}. See the inner exception for details.", ex, row.Entries);
    }

    private ModificationCommandBatchFactoryDependencies Dependencies => dependencies;
}
