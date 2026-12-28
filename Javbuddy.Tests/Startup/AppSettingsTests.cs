using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Startup;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

/// <summary>The shipped <c>appsettings.json</c> must not set optional integration keys: any value there reads as
/// "set by environment" and locks the Settings field (docs/configuration.md).</summary>
public class AppSettingsTests
{
    private static readonly string[] AllowedKeys =
    [
        "Logging:LogLevel:Default",
        "Logging:LogLevel:Microsoft.AspNetCore",
        "Logging:LogLevel:Microsoft.EntityFrameworkCore",
        "Logging:LogLevel:System.Net.Http.HttpClient",
        "ReloadStaticAssetsAtRuntime",
        "Database:Provider",
        "ConnectionStrings:Default",
    ];

    private static IConfiguration LoadShipped() => new ConfigurationBuilder()
        .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "Shipped.appsettings.json"), optional: false)
        .Build();

    [Fact]
    public void ShippedAppSettings_OnlySetsDeploymentLevelKeys()
    {
        var keys = LoadShipped().AsEnumerable().Where(kv => kv.Value is not null).Select(kv => kv.Key);

        Assert.Empty(keys.Except(AllowedKeys, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>A shipped <c>*</c> would read as the user's own choice and turn the host name check off.</summary>
    [Fact]
    public void ShippedAppSettings_LeavesAllowedHostsToTheUser() => Assert.False(new HostNameRules(LoadShipped()).IsConfigured);

    [Fact]
    public void ShippedAppSettings_LeavesNoIntegrationLockedByEnvironment()
    {
        var config = LoadShipped();

        Assert.Null(JellyfinEnvConfig.GetEnabled(config));
        Assert.False(JellyfinEnvConfig.IsSet(config));
        Assert.False(JavinizerEnvConfig.IsSet(config));
        Assert.False(ProwlarrEnvConfig.IsSet(config));
        Assert.False(QBittorrentEnvConfig.IsSet(config));
    }

    [Fact]
    public async Task Jellyfin_WithShippedAppSettings_TakesEnabledStateFromDatabase()
    {
        var config = LoadShipped();
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Javbuddy.Models.JellyfinSettings { BaseUrl = "http://localhost", ApiKey = "k", Enabled = false });

        var client = new JellyfinClient(Substitute.For<IHttpClientFactory>(), factory, config);

        Assert.False(await client.IsEnabledAsync());
    }
}
