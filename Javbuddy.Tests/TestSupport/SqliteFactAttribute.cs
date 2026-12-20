namespace Javbuddy.Tests.TestSupport;

/// <summary>A test of a state only SQLite allows (such as names that differ only in non-ASCII case, which SQLite's
/// ASCII-only NOCASE keeps apart and Postgres's citext doesn't): skipped when the suite runs on Postgres (see
/// <see cref="TestPostgres"/>).</summary>
public sealed class SqliteFactAttribute : FactAttribute
{
    public SqliteFactAttribute()
    {
        if (TestPostgres.Enabled)
        {
            Skip = "Covers a state only SQLite allows.";
        }
    }
}
