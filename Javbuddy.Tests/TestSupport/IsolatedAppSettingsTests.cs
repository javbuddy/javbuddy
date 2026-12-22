using Javbuddy.Services.Javinizer;
using Javbuddy.Services.LocalLibrary;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.TestSupport;

public sealed class IsolatedAppSettingsTests
{
    private sealed class DeveloperMachineFactory : ApiAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // As appsettings.Development.json would add them, before the isolation applies.
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["LocalLibrary:RootPaths:0"] = "/developer/library",
                ["Javinizer:DestinationAliases:0:Name"] = "Developer",
                ["Javinizer:DestinationAliases:0:Path"] = "/developer/sorted",
            }));
            base.ConfigureWebHost(builder);
        }
    }

    [Fact]
    public void ListSettingsOfTheDevelopersMachine_DoNotReachTheApp()
    {
        using var app = new DeveloperMachineFactory();
        var configuration = app.Services.GetRequiredService<IConfiguration>();

        Assert.Equal("", configuration["LocalLibrary:RootPaths:0"]); // The developer's entry was there and is blanked.
        Assert.Empty(LocalLibraryEnvConfig.GetRootPaths(configuration));
        Assert.Empty(JavinizerEnvConfig.GetDestinationAliases(configuration));
    }
}
