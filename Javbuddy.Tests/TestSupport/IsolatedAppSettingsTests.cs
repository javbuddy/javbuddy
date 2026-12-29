using Javbuddy.Services.Javinizer;
using Javbuddy.Services.LocalLibrary;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;

namespace Javbuddy.Tests.TestSupport;

public sealed class IsolatedAppSettingsTests
{
    private sealed class DeveloperMachineFactory(string projectFolder) : ApiAppFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Added before the isolation applies, as the app's own builder does.
            builder.ConfigureAppConfiguration((_, config) =>
                config.AddJsonFile(new PhysicalFileProvider(projectFolder), "appsettings.Development.json", optional: false, reloadOnChange: false));
            base.ConfigureWebHost(builder);
        }
    }

    [Fact]
    public void AppSettingsInHostVariables_AreFound_AndTheHostsOwnStay() =>
        Assert.Equal(
            ["LocalLibrary:RootPaths:0", "WatchHistory:Enabled", "ALLOWEDHOSTS"],
            IsolatedAppSettings.SettingsInHostVariables(
            [
                "ASPNETCORE_LocalLibrary__RootPaths__0", "DOTNET_WatchHistory__Enabled", "ASPNETCORE_ALLOWEDHOSTS",
                "ASPNETCORE_ENVIRONMENT", "ASPNETCORE_URLS", "DOTNET_ROOT", "ASPNETCORE_Ffmpeg__Path", "Backup__Enabled",
            ]));

    [Fact]
    public void SettingsOfTheDevelopersMachine_DoNotReachTheApp_ExceptWhereFfmpegIs()
    {
        using var project = new TempDirectory();
        File.WriteAllText(Path.Combine(project.Path, "appsettings.Development.json"), """
            {
              "LocalLibrary": { "RootPaths": [ "/developer/library" ] },
              "Javinizer": { "BaseUrl": "http://developer:8080", "DestinationAliases": [ { "Name": "Developer", "Path": "/developer/sorted" } ] },
              "WatchHistory": { "Enabled": "false" },
              "ImageCache": { "Mode": "Developer" },
              "Backup": { "Enabled": "false" },
              "Ffmpeg": { "Path": "/developer/ffmpeg" }
            }
            """);
        using var app = new DeveloperMachineFactory(project.Path);
        var configuration = app.Services.GetRequiredService<IConfiguration>();

        Assert.Empty(LocalLibraryEnvConfig.GetRootPaths(configuration));
        Assert.Empty(JavinizerEnvConfig.GetDestinationAliases(configuration));
        Assert.All(["Javinizer:BaseUrl", "WatchHistory:Enabled", "ImageCache:Mode", "Backup:Enabled"], key => Assert.Equal("", configuration[key] ?? "")); // Absent or blank: not configured.
        Assert.Equal("/developer/ffmpeg", configuration["Ffmpeg:Path"]);
        // What the app ships with, and what the test host sets.
        Assert.Equal("Information", configuration["Logging:LogLevel:Default"]);
        Assert.Equal(ApiAppFactory.Key, configuration["Api:Key"]);
        var sources = Assert.IsAssignableFrom<IConfigurationBuilder>(configuration).Sources;
        Assert.DoesNotContain(sources, source => source is EnvironmentVariablesConfigurationSource);
        Assert.Equal("appsettings.json", Assert.Single(sources.OfType<JsonConfigurationSource>()).Path);
    }
}
