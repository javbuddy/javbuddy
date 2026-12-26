using Javbuddy.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Javbuddy.Tests.TestSupport;

/// <summary>
/// Runs the DB-backed tests against PostgreSQL instead of SQLite when <c>JAVBUDDY_TEST_POSTGRES</c> holds a connection
/// string to a server the tests may create and drop databases on (e.g.
/// <c>Host=localhost;Port=5432;Username=postgres;Password=postgres</c>). Unset, everything stays on SQLite.
/// A template database is migrated once per run (exercising the Postgres migrations), and each test database is a copy
/// of it, which is far faster than migrating every one.
/// </summary>
public static class TestPostgres
{
    public const string EnvironmentVariable = "JAVBUDDY_TEST_POSTGRES";

    public static string? ServerConnectionString { get; } =
        Environment.GetEnvironmentVariable(EnvironmentVariable) is { Length: > 0 } value ? value : null;

    public static bool Enabled => ServerConnectionString is not null;

    /// <summary>The provider the DB-backed tests run on.</summary>
    public static DatabaseProvider Provider => Enabled ? DatabaseProvider.Postgres : DatabaseProvider.Sqlite;

    private static readonly Lazy<string> TemplateName = new(CreateTemplate, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly SemaphoreSlim CloneGate = new(1, 1);

    // A test that never disposes its factory leaves its database behind, and so does a run that is stopped. Every
    // database this run creates is named after RunKey, and the run holds a session advisory lock on RunKey for as long as
    // it lives; the first database a run creates is preceded by dropping those of every run whose lock is free (it has
    // ended). Runs going on at the same time, even on other machines, keep their locks and so their databases.
    private static readonly long RunKey = Random.Shared.NextInt64(1, long.MaxValue);
    private static readonly Lazy<NpgsqlConnection> RunLock = new(AcquireRunLock, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>A new database with the current schema, copied from the template; drop it with <see cref="Drop"/>.</summary>
    public static string CreateMigratedDatabase() => Create(TemplateName.Value);

    /// <summary>A new, empty database (for the app's own startup migration to fill); drop it with <see cref="Drop"/>.</summary>
    public static string CreateEmptyDatabase() => Create(template: null);

    /// <summary>A context on this database, configured as the app configures its own.</summary>
    public static PostgresAppDbContext Open(string connectionString)
    {
        var options = new DbContextOptionsBuilder<PostgresAppDbContext>();
        JavbuddyDatabase.Configure(options, DatabaseProvider.Postgres, connectionString);
        return new PostgresAppDbContext(options.Options);
    }

    public static void Drop(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        using (var connection = new NpgsqlConnection(connectionString))
        {
            NpgsqlConnection.ClearPool(connection);
        }
        Execute($"DROP DATABASE IF EXISTS \"{builder.Database}\" WITH (FORCE)");
    }

    private static string Create(string? template)
    {
        _ = RunLock.Value;
        var name = $"jbtest_{RunKey}_{Guid.NewGuid():N}";
        // Copying a template fails if anything else is connected to it, which includes a concurrent copy.
        CloneGate.Wait();
        try
        {
            Execute(template is null
                ? $"CREATE DATABASE \"{name}\""
                : $"CREATE DATABASE \"{name}\" TEMPLATE \"{template}\" STRATEGY FILE_COPY");
        }
        finally
        {
            CloneGate.Release();
        }
        return ConnectionStringFor(name);
    }

    private static string CreateTemplate()
    {
        _ = RunLock.Value;
        var name = $"jbtest_{RunKey}_template";
        Execute($"CREATE DATABASE \"{name}\"");
        var connectionString = ConnectionStringFor(name);
        using (var context = Open(connectionString))
        {
            context.Database.Migrate();
        }
        using (var connection = new NpgsqlConnection(connectionString))
        {
            NpgsqlConnection.ClearPool(connection);
        }
        return name;
    }

    private static NpgsqlConnection AcquireRunLock()
    {
        // Kept open, unpooled, until the process ends, which releases the lock.
        var connection = OpenMaintenanceConnection();
        Scalar(connection, $"SELECT pg_advisory_lock({RunKey})");

        var databases = new List<string>();
        using (var command = new NpgsqlCommand("SELECT datname FROM pg_database WHERE datname LIKE 'jbtest\\_%'", connection))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read()) databases.Add(reader.GetString(0));
        }
        foreach (var run in databases.GroupBy(KeyOf).Where(g => g.Key is { } key && key != RunKey))
        {
            if (!(bool)Scalar(connection, $"SELECT pg_try_advisory_lock({run.Key})")!) continue;
            foreach (var database in run)
            {
                Scalar(connection, $"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)");
            }
            Scalar(connection, $"SELECT pg_advisory_unlock({run.Key})");
        }
        return connection;

        static long? KeyOf(string database) =>
            database.Split('_') is [_, var key, ..] && long.TryParse(key, out var value) ? value : null;
    }

    private static object? Scalar(NpgsqlConnection connection, string sql)
    {
        using var command = new NpgsqlCommand(sql, connection);
        return command.ExecuteScalar();
    }

    private static string ConnectionStringFor(string database) =>
        new NpgsqlConnectionStringBuilder(ServerConnectionString) { Database = database }.ConnectionString;

    private static void Execute(string sql)
    {
        using var connection = OpenMaintenanceConnection();
        Scalar(connection, sql);
    }

    // The maintenance database, so creating or dropping a test database never connects to one being copied.
    private static NpgsqlConnection OpenMaintenanceConnection()
    {
        var connection = new NpgsqlConnection(
            new NpgsqlConnectionStringBuilder(ServerConnectionString) { Database = "postgres", Pooling = false }.ConnectionString);
        connection.Open();
        return connection;
    }
}
