namespace Javbuddy.Tests.TestSupport;

/// <summary>A test that needs a PostgreSQL server: skipped unless <c>JAVBUDDY_TEST_POSTGRES</c> is set (see
/// <see cref="TestPostgres"/>).</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (!TestPostgres.Enabled)
        {
            Skip = $"Needs a PostgreSQL server: set {TestPostgres.EnvironmentVariable}.";
        }
    }
}
