using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;

namespace Javbuddy.Data;

/// <summary>The database engine behind <see cref="AppDbContext"/>, chosen with <c>Database:Provider</c>.</summary>
public enum DatabaseProvider
{
    Sqlite,
    Postgres,
}

/// <summary>Reads the configured provider and connection string, and configures a context for either engine. Shared by the
/// app, the design-time factories, the tests and the benchmarks, so they all build the same model the same way.</summary>
public static class JavbuddyDatabase
{
    public const string DefaultSqliteConnectionString = "Data Source=Javbuddy.db";

    /// <summary>The configured provider; accepts <c>Sqlite</c>, <c>Postgres</c> or <c>PostgreSQL</c> in any case.</summary>
    public static DatabaseProvider GetProvider(IConfiguration configuration) =>
        ParseProvider(configuration.GetValue("Database:Provider", "Sqlite"));

    public static DatabaseProvider ParseProvider(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        null or "" or "SQLITE" => DatabaseProvider.Sqlite,
        "POSTGRES" or "POSTGRESQL" => DatabaseProvider.Postgres,
        _ => throw new InvalidOperationException($"Unsupported Database:Provider '{value}'. Use Sqlite or Postgres."),
    };

    /// <summary>The main connection string. SQLite falls back to <see cref="DefaultSqliteConnectionString"/>; Postgres has no
    /// sensible default, so a missing one fails at startup rather than at the first query.</summary>
    public static string GetConnectionString(IConfiguration configuration, DatabaseProvider provider) =>
        configuration.GetConnectionString("Default") is { Length: > 0 } connectionString
            ? connectionString
            : provider == DatabaseProvider.Sqlite
                ? DefaultSqliteConnectionString
                : throw new InvalidOperationException(
                    "Database:Provider is Postgres but ConnectionStrings:Default is not set (e.g. "
                    + "ConnectionStrings__Default=\"Host=db;Database=javbuddy;Username=javbuddy;Password=...\").");

    /// <summary>Points <paramref name="options"/> at the database. Split queries on both engines: the movie and actor detail
    /// queries include several collections, which a single query would multiply into a cartesian product.</summary>
    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder options, DatabaseProvider provider, string connectionString)
    {
        switch (provider)
        {
            case DatabaseProvider.Sqlite:
                options.UseSqlite(connectionString, ConfigureSqlite);
                // SQLite changes a column by rebuilding its table, which can't run in a transaction. EF Core warns about each
                // such migration, so a new install's log would start with alarming lines nobody can act on. An existing
                // database is protected by the backup made before an upgrade (DatabaseStartup); a new one has nothing to lose.
                options.ConfigureWarnings(w => w.Ignore(RelationalEventId.NonTransactionalMigrationOperationWarning));
                break;
            case DatabaseProvider.Postgres:
                options.UseNpgsql(connectionString, npgsql => npgsql
                    .SetPostgresVersion(PostgresAppDbContext.MinimumServerVersion, 0)
                    .UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)
                    .ExecutionStrategy(dependencies => new PostgresRetryStrategy(dependencies)));
                // NULL sorts where SQLite puts it, so every sort means the same on both providers.
                options.AddInterceptors(FailedCommitMarker.Instance);
                options.ReplaceService<IQuerySqlGeneratorFactory, SqliteNullOrderingQuerySqlGeneratorFactory>();
                break;
        }
        return options;
    }

    /// <summary>The SQLite provider options, shared with the test factory so tests run with what production does. A
    /// <c>Contains</c> over a list is sent as one JSON parameter (<c>json_each</c>), not one bound variable per element,
    /// which SQLite caps at 32,766: a library-sized id list (every movie carrying a tag) would otherwise throw. Npgsql
    /// already sends such a list as a single array. EF's compiled-query cache doesn't key on this mode (it does on the
    /// splitting behaviour), so a SQLite context built with split queries but without this mode would share whichever
    /// translation was compiled first: build every such context through this method.</summary>
    public static void ConfigureSqlite(SqliteDbContextOptionsBuilder sqlite) =>
        sqlite.UseQuerySplittingBehavior(QuerySplittingBehavior.SplitQuery)
            .UseParameterizedCollectionMode(ParameterTranslationMode.Parameter);

    /// <summary>Registers <c>IDbContextFactory&lt;AppDbContext&gt;</c> for the provider. <paramref name="configure"/> adds what
    /// every context needs beyond the connection (interceptors).</summary>
    public static IServiceCollection AddAppDbContextFactory(
        this IServiceCollection services,
        DatabaseProvider provider,
        string connectionString,
        Action<IServiceProvider, DbContextOptionsBuilder> configure)
    {
        if (provider == DatabaseProvider.Postgres)
        {
            services.AddDbContextFactory<PostgresAppDbContext>((sp, options) =>
                configure(sp, Configure(options, provider, connectionString)));
            services.AddSingleton<IDbContextFactory<AppDbContext>>(sp =>
                new DerivedDbContextFactory<PostgresAppDbContext>(sp.GetRequiredService<IDbContextFactory<PostgresAppDbContext>>()));
        }
        else
        {
            services.AddDbContextFactory<AppDbContext>((sp, options) =>
                configure(sp, Configure(options, provider, connectionString)));
        }
        return services;
    }
}

/// <summary>Hands out a provider-specific derived context (<see cref="PostgresAppDbContext"/>) wherever the app asks for
/// <c>IDbContextFactory&lt;AppDbContext&gt;</c>.</summary>
public sealed class DerivedDbContextFactory<TContext>(IDbContextFactory<TContext> inner) : IDbContextFactory<AppDbContext>
    where TContext : AppDbContext
{
    public AppDbContext CreateDbContext() => inner.CreateDbContext();

    public async Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
        await inner.CreateDbContextAsync(cancellationToken);
}
