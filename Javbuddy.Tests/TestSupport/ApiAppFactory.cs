using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Hosts the real app in memory (WebApplicationFactory's TestServer) with the public API's key set to
/// <see cref="Key"/>, for endpoint and auth tests. The same isolation as Javbuddy.E2ETests' JavbuddyAppFactory: a
/// throwaway SQLite file (or Postgres database, see <see cref="TestPostgres"/>), and every integration setting blanked so a developer's appsettings.Development.json can't
/// leak in. Every folder the app writes to (image cache, object store, backups, DataProtection keys) is under one temp
/// directory too, since the content root is the Javbuddy project folder and Database Backup runs at startup.</summary>
public class ApiAppFactory : WebApplicationFactory<Program>
{
    public const string Key = "test-api-key";

    private readonly string root = Path.Combine(Path.GetTempPath(), $"javbuddy-api-tests-{Guid.NewGuid():N}");

    /// <summary>With <c>JAVBUDDY_TEST_POSTGRES</c> set, the app runs on a throwaway Postgres database instead.</summary>
    private readonly string? postgresConnectionString = TestPostgres.Enabled ? TestPostgres.CreateEmptyDatabase() : null;

    /// <summary>The key the app is configured with; blank turns the API off.</summary>
    protected virtual string ConfiguredKey => Key;

    private static readonly IReadOnlyDictionary<string, string> BlankIntegrationSettings = new Dictionary<string, string>
    {
        ["Javinizer:BaseUrl"] = "",
        ["Javinizer:ExternalUrl"] = "",
        ["Javinizer:ApiKey"] = "",
        ["Javinizer:ApiToken"] = "",
        ["Prowlarr:BaseUrl"] = "",
        ["Prowlarr:ExternalUrl"] = "",
        ["Prowlarr:ApiKey"] = "",
        ["Jellyfin:BaseUrl"] = "",
        ["Jellyfin:ExternalUrl"] = "",
        ["Jellyfin:ApiKey"] = "",
        ["QBittorrent:BaseUrl"] = "",
        ["QBittorrent:ExternalUrl"] = "",
        ["QBittorrent:ApiKey"] = "",
        ["QBittorrent:Category"] = "",
        ["LocalLibrary:RootPaths"] = "",
        ["R18Dev:DumpSourceOverride"] = "",
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(root);
        if (postgresConnectionString is not null)
        {
            // An empty database, so the app's own startup migration runs on Postgres too.
            builder.UseSetting("Database:Provider", "Postgres");
            builder.UseSetting("ConnectionStrings:Default", postgresConnectionString);
            builder.UseSetting("Data:Path", root);
        }
        else
        {
            builder.UseSetting("ConnectionStrings:Default", $"Data Source={Path.Combine(root, "api-tests.db")}");
        }
        builder.UseSetting("ImageCache:Path", Path.Combine(root, "image-cache"));
        builder.UseSetting("ObjectStore:Path", Path.Combine(root, "objects"));
        builder.UseSetting("Backup:Path", Path.Combine(root, "backups"));
        builder.UseSetting("DataProtection:KeysPath", Path.Combine(root, "keys"));
        builder.UseSetting("Api:Key", ConfiguredKey);

        // Array settings bind as child keys ("...:0"), which UseSetting on the parent can't remove.
        builder.ConfigureAppConfiguration((context, config) =>
        {
            var childOverrides = context.Configuration.GetSection("LocalLibrary:RootPaths").GetChildren()
                .ToDictionary(child => child.Path, _ => (string?)"");
            if (childOverrides.Count > 0)
            {
                config.AddInMemoryCollection(childOverrides);
            }
        });

        foreach (var (key, value) in BlankIntegrationSettings)
        {
            builder.UseSetting(key, value);
        }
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
