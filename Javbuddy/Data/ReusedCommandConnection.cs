using Microsoft.Data.Sqlite;

namespace Javbuddy.Data;

/// <summary>
/// A SQLite connection that hands out the same command again once its last user has disposed it. Everyone still fills in
/// and runs the command themselves; what is saved is parsing the SQL again, since Microsoft.Data.Sqlite keeps a command's
/// parsed statement until its text changes. EF Core's SQLite provider runs one command per inserted row, with the same
/// text for every row of a table, so this suits a context that inserts many rows, such as <see cref="DatabaseCopier"/>'s
/// target (see <see cref="OlderSchema.OpenSqlite"/>).
/// Closing the connection really disposes the command: a statement left behind would keep the database file open.
/// </summary>
public sealed class ReusedCommandConnection(string connectionString) : SqliteConnection(connectionString)
{
    private ReusedCommand? _command;

    /// <summary>The kept command when it's free, reset to what a new one has except for its SQL text, which the caller must
    /// set (clearing it would drop the parsed statement); an ordinary new one while it's in use.</summary>
    public override SqliteCommand CreateCommand()
    {
        if (_command is { InUse: true })
        {
            return base.CreateCommand();
        }

        _command ??= new ReusedCommand { Connection = this };
        _command.InUse = true;
        _command.Parameters.Clear();
        _command.Transaction = Transaction;
        _command.CommandTimeout = DefaultTimeout;
        return _command;
    }

    public override void Close()
    {
        _command?.Release();
        _command = null;
        base.Close();
    }

    private sealed class ReusedCommand : SqliteCommand
    {
        private bool _released;

        public bool InUse { get; set; }

        public void Release()
        {
            _released = true;
            Dispose();
        }

        protected override void Dispose(bool disposing)
        {
            if (_released || !disposing)
            {
                base.Dispose(disposing);
                return;
            }
            DataReader?.Dispose();
            InUse = false;
        }
    }
}
