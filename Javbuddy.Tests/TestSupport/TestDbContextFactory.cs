using Javbuddy.Data;
using Javbuddy.Services.Scenes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Javbuddy.Tests.TestSupport;

/// <summary>
/// An <see cref="IDbContextFactory{TContext}"/> backed by an in-memory SQLite database, so
/// tests exercise the same provider (constraints, indexes, conversions) as production instead
/// of EF Core's InMemory provider, which silently ignores relational behavior.
/// Its schema is copied from a template that <c>EnsureCreated()</c> builds once per run.
/// The underlying connection must stay open for the lifetime of the in-memory database, so
/// dispose the factory itself once the test is done with it.
/// By default every context shares that one connection, which isn't thread-safe: a test whose
/// contexts run concurrently uses <see cref="WithConnectionPerContext"/> instead.
/// With <c>JAVBUDDY_TEST_POSTGRES</c> set (see <see cref="TestPostgres"/>) it is backed by a throwaway PostgreSQL
/// database instead, where every context has its own pooled connection either way. bUnit component tests use
/// <see cref="ForComponents"/>, which stays on SQLite: they assert right after an event handler returns, relying on
/// Microsoft.Data.Sqlite completing async calls synchronously, while Npgsql's really are asynchronous. The services they
/// render through are tested on both providers.
/// </summary>
public sealed class TestDbContextFactory : IDbContextFactory<AppDbContext>, IDisposable
{
    private readonly SqliteConnection? _connection;
    private readonly string? _postgresConnectionString;
    private readonly Func<AppDbContext> _create;

    /// <summary>The provider these contexts run on.</summary>
    public DatabaseProvider Provider { get; }

    /// <summary>What the contexts' ClipActorStaleInterceptor signals, as the app's worker would see it.</summary>
    public ClipActorRefreshSignal ClipActorSignal { get; } = new();

    public TestDbContextFactory(params IInterceptor[] interceptors)
        : this(connectionPerContext: false, TestPostgres.Provider, interceptors)
    {
    }

    private TestDbContextFactory(bool connectionPerContext, DatabaseProvider provider, IInterceptor[] interceptors)
    {
        Provider = provider;
        // As in the app, every save keeps the stored effective actors' stale flag in step.
        IInterceptor[] allInterceptors = [new ClipActorStaleInterceptor(ClipActorSignal), .. interceptors];

        if (provider == DatabaseProvider.Postgres)
        {
            _postgresConnectionString = TestPostgres.CreateMigratedDatabase();
            var postgres = new DbContextOptionsBuilder<PostgresAppDbContext>();
            JavbuddyDatabase.Configure(postgres, DatabaseProvider.Postgres, _postgresConnectionString);
            var postgresOptions = postgres.AddInterceptors(allInterceptors).Options;
            _create = () => new PostgresAppDbContext(postgresOptions);
            return;
        }

        // A named shared-cache database lets each context open its own connection to it, as
        // production's file database does; the factory's connection keeps it alive. Pooling is off
        // so no pooled connection keeps it alive after the factory is disposed.
        var connectionString = connectionPerContext
            ? $"DataSource=file:{Guid.NewGuid():N}?mode=memory&cache=shared;Pooling=False"
            : "DataSource=:memory:";
        _connection = new SqliteConnection(connectionString);
        _connection.Open();

        var builder = new DbContextOptionsBuilder<AppDbContext>();
        Action<SqliteDbContextOptionsBuilder> sqliteOptions = JavbuddyDatabase.ConfigureSqlite;
        var options = (connectionPerContext
                ? builder.UseSqlite(connectionString, sqliteOptions)
                : builder.UseSqlite(_connection, sqliteOptions))
            .AddInterceptors(allInterceptors)
            .Options;
        _create = connectionPerContext ? () => new AppDbContext(options) : () => CreateOnSharedConnection(options);

        // One connection, so one copy at a time.
        lock (SqliteTemplate.Value)
        {
            SqliteTemplate.Value.BackupDatabase(_connection);
        }
    }

    // Building the schema takes about 50 ms of CPU and copying it about 3, which adds up over thousands of tests.
    private static readonly Lazy<SqliteConnection> SqliteTemplate = new(CreateSqliteTemplate, LazyThreadSafetyMode.ExecutionAndPublication);

    private static SqliteConnection CreateSqliteTemplate()
    {
        // Kept open until the process ends: closing it would drop the in-memory database.
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(connection, JavbuddyDatabase.ConfigureSqlite).Options;
        using var context = new AppDbContext(options);
        context.Database.EnsureCreated();
        return connection;
    }

    // EF's SQLite provider registers its user functions on the connection as soon as a context resolves its services.
    // On the shared connection that fails while another context has a statement running, which only happens when the
    // code under test uses contexts concurrently: done here, at creation, so it fails with a message saying what to do.
    private static AppDbContext CreateOnSharedConnection(DbContextOptions<AppDbContext> options)
    {
        var context = new AppDbContext(options);
        try
        {
            _ = context.Database.GetDbConnection();
            return context;
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 5) // SQLITE_BUSY: "unable to delete/modify user-function due to active statements"
        {
            context.Dispose();
            throw new InvalidOperationException(
                "A context was created on TestDbContextFactory's shared connection while another context had a statement running: "
                + "the code under test uses contexts concurrently, so use TestDbContextFactory.WithConnectionPerContext() "
                + "(ForComponentsWithConnectionPerContext() in a bUnit test).", ex);
        }
    }

    /// <summary>A factory whose contexts each open their own connection, for tests that use
    /// several contexts at once.</summary>
    public static TestDbContextFactory WithConnectionPerContext(params IInterceptor[] interceptors) =>
        new(connectionPerContext: true, TestPostgres.Provider, interceptors);

    /// <summary>A factory for a bUnit component test: always SQLite (see the class summary).</summary>
    public static TestDbContextFactory ForComponents(params IInterceptor[] interceptors) =>
        new(connectionPerContext: false, DatabaseProvider.Sqlite, interceptors);

    /// <summary><see cref="ForComponents"/> with a connection per context.</summary>
    public static TestDbContextFactory ForComponentsWithConnectionPerContext(params IInterceptor[] interceptors) =>
        new(connectionPerContext: true, DatabaseProvider.Sqlite, interceptors);

    public AppDbContext CreateDbContext() => _create();

    public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(CreateDbContext());

    public void Dispose()
    {
        _connection?.Dispose();
        if (_postgresConnectionString is not null)
        {
            TestPostgres.Drop(_postgresConnectionString);
        }
    }
}
