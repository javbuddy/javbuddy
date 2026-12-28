using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.E2ETests.Fixtures;

/// <summary>
/// Hosts the real Javbuddy app for a Playwright-driven browser to navigate to. A browser is a
/// separate OS process, so it can't reach WebApplicationFactory's default in-memory TestServer
/// transport — <see cref="WebApplicationFactory{TEntryPoint}.UseKestrel(int)"/> below makes it
/// bind a real Kestrel socket on a free loopback port instead.
/// Backed by an isolated, throwaway SQLite file (never a developer's real database) that
/// Program.cs's startup <c>db.Database.Migrate()</c> creates on first use, in a temp folder of its own
/// (<see cref="IsolatedAppSettings"/>).
/// </summary>
public sealed class JavbuddyAppFactory : WebApplicationFactory<Program>
{
    // The database and everything the app writes (image cache, objects, backups, keys), deleted on dispose.
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"javbuddy-e2e-{Guid.NewGuid():N}");

    public JavbuddyAppFactory() => UseKestrel(0);

    public string ServerAddress => ClientOptions.BaseAddress.ToString();

    /// <summary>Config keys (e.g. "Javinizer:BaseUrl") to point the app's integration clients at
    /// the fake test-double servers instead of leaving them unconfigured — set this (via object
    /// initializer, before <see cref="WebApplicationFactory{TEntryPoint}.StartServer"/> runs) to
    /// the same env-var-shaped keys each client reads via IConfiguration (see
    /// Services/&lt;Integration&gt;/*Client.cs's *EnvConfig classes).</summary>
    public IReadOnlyDictionary<string, string> IntegrationSettings { get; init; } = new Dictionary<string, string>();

    // WebApplicationFactory defaults to (and static-web-asset serving of blazor.web.js etc. only
    // works under) the "Development" environment, which loads a developer's own gitignored
    // appsettings.Development.json; IsolatedAppSettings neutralizes it without changing environment.
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // The app keeps only a few disconnected circuits, for 30 seconds. The pages earlier tests closed can take all of
        // those places, and a test that loses its connection then gets a new circuit instead of its own back.
        builder.ConfigureServices(services =>
            services.PostConfigure<CircuitOptions>(options => options.DisconnectedCircuitMaxRetained = 100));

        IsolatedAppSettings.Apply(builder, _root);
        foreach (var (key, value) in IntegrationSettings)
        {
            builder.UseSetting(key, value);
        }

        // Again on top of the blanks IsolatedAppSettings puts over array settings.
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(IntegrationSettings.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value))));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        // Microsoft.Data.Sqlite pools the native connection behind each "Data Source=..." string
        // rather than closing it when a DbContext is disposed, so the app shutdown above doesn't
        // release the file handle on its own — deleting it straight after would otherwise fail
        // with "The process cannot access the file" on Windows.
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
