using Javbuddy.Data;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Contexts on one <see cref="TestPostgres"/> database the test created itself, and drops itself: for a test that
/// needs the connection string or an older schema. Any other test uses <see cref="TestDbContextFactory"/>.</summary>
public sealed class PostgresFactory(string connectionString) : IDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext() => TestPostgres.Open(connectionString);
}
