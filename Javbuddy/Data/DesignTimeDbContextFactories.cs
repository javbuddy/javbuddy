using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Javbuddy.Data;

/// <summary>Lets <c>dotnet ef</c> build the SQLite model and migrations without starting the app:
/// <c>dotnet ef migrations add &lt;Name&gt; --context AppDbContext --output-dir Migrations/Sqlite</c>.</summary>
public sealed class SqliteDesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) => new(
        JavbuddyDatabase.Configure(new DbContextOptionsBuilder<AppDbContext>(), DatabaseProvider.Sqlite,
            JavbuddyDatabase.DefaultSqliteConnectionString).Options);
}

/// <summary>Lets <c>dotnet ef</c> build the Postgres model and migrations without a server:
/// <c>dotnet ef migrations add &lt;Name&gt; --context PostgresAppDbContext --output-dir Migrations/Postgres</c>.
/// Commands that need a database (<c>database update</c>) read <c>ConnectionStrings__Default</c>.</summary>
public sealed class PostgresDesignTimeDbContextFactory : IDesignTimeDbContextFactory<PostgresAppDbContext>
{
    public PostgresAppDbContext CreateDbContext(string[] args) => new(
        (DbContextOptions<PostgresAppDbContext>)JavbuddyDatabase.Configure(new DbContextOptionsBuilder<PostgresAppDbContext>(),
            DatabaseProvider.Postgres,
            Environment.GetEnvironmentVariable("ConnectionStrings__Default") is { Length: > 0 } connectionString
                ? connectionString
                : "Host=localhost;Database=javbuddy;Username=javbuddy").Options);
}
