using Javbuddy.Startup;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using ModelContextProtocol.Client;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Hosts the real app in memory (WebApplicationFactory's TestServer) with the public API's key set to
/// <see cref="Key"/>, for endpoint and auth tests. Isolated as
/// Javbuddy.E2ETests' JavbuddyAppFactory is (<see cref="IsolatedAppSettings"/>): a throwaway SQLite file (or Postgres
/// database, see <see cref="TestPostgres"/>), one temp directory for everything the app writes, and no integration
/// settings from the developer's machine.</summary>
public class ApiAppFactory : WebApplicationFactory<Program>
{
    public const string Key = "test-api-key";

    private readonly string root = Path.Combine(Path.GetTempPath(), $"javbuddy-api-tests-{Guid.NewGuid():N}");

    /// <summary>With <c>JAVBUDDY_TEST_POSTGRES</c> set, the app runs on a throwaway Postgres database instead.</summary>
    private readonly string? postgresConnectionString = TestPostgres.Enabled ? TestPostgres.CreateEmptyDatabase() : null;

    /// <summary>The key the app is configured with; blank turns the API off.</summary>
    protected virtual string ConfiguredKey => Key;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        IsolatedAppSettings.Apply(builder, root);
        if (postgresConnectionString is not null)
        {
            // An empty database, so the app's own startup migration runs on Postgres too.
            builder.UseSetting("Database:Provider", "Postgres");
            builder.UseSetting("ConnectionStrings:Default", postgresConnectionString);
        }
        builder.UseSetting("Api:Key", ConfiguredKey);
    }

    /// <summary>Connects an MCP client with <paramref name="key"/>, for every test that calls a tool. By default the client gives
    /// its first request ("server/discover") 5 seconds, which a cold host on a busy machine overshoots; the client then reads
    /// the server's answer to the request it gave up on ("499") as a failed connect. So only one long limit applies here,
    /// short enough that a real hang fails its test before CI's --blame-hang-timeout (5 minutes) ends the whole run.</summary>
    public async Task<McpClient> ConnectMcpAsync(string key = Key)
    {
        var limit = TimeSpan.FromMinutes(2);
        var http = CreateClient();
        http.Timeout = limit;
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, McpEndpoints.Route),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["X-Api-Key"] = key },
            },
            http,
            loggerFactory: null,
            ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, new McpClientOptions { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan, InitializationTimeout = limit });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        // Pooled SQLite connections keep the file open after the app stops.
        SqliteConnection.ClearAllPools();
        if (postgresConnectionString is not null)
        {
            TestPostgres.Drop(postgresConnectionString);
        }
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary><see cref="ApiAppFactory"/> with no API key configured, so the API is off.</summary>
public sealed class NoApiKeyAppFactory : ApiAppFactory
{
    protected override string ConfiguredKey => "";
}

/// <summary><see cref="ApiAppFactory"/> in the Production environment, where the pipeline differs from Development's
/// (the exception handlers, and minimal APIs don't throw on a bad request unless told to).</summary>
public sealed class ProductionApiAppFactory : ApiAppFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseEnvironment("Production");
    }
}
