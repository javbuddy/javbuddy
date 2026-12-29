using Javbuddy.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Contexts on a SQLite database file, set up as the app does it, for tests of what only a file has (its log, its
/// size, a copy or backup of it) and for a SQLite database whatever provider the suite runs on. Other tests use
/// <see cref="TestDbContextFactory"/>.</summary>
/// <param name="connectionString">The file. Unpooled (<c>Pooling=False</c>), nothing has to clear the process-wide pools
/// before it can be deleted.</param>
/// <param name="interceptors">Such as the app's <see cref="SqlitePragmaInterceptor"/>.</param>
public sealed class SqliteFileFactory(string connectionString, params IInterceptor[] interceptors) : IDbContextFactory<AppDbContext>, IDisposable
{
    private string? temporaryPath;

    /// <summary>A migrated database in a temp file, deleted on dispose.</summary>
    public static SqliteFileFactory Temporary()
    {
        var path = Path.Combine(Path.GetTempPath(), $"javbuddy-tests-{Guid.NewGuid():N}.db");
        var factory = new SqliteFileFactory($"Data Source={path};Pooling=False") { temporaryPath = path };
        using var db = factory.CreateDbContext();
        db.Database.Migrate();
        return factory;
    }

    public string ConnectionString => connectionString;

    public AppDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        JavbuddyDatabase.Configure(options, DatabaseProvider.Sqlite, connectionString);
        return new AppDbContext(options.AddInterceptors(interceptors).Options);
    }

    public void Dispose()
    {
        if (temporaryPath is not null) File.Delete(temporaryPath);
    }
}
