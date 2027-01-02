using Javbuddy.Startup;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;

namespace Javbuddy.Tests.TestSupport;

/// <summary>The settings that keep a test-hosted app away from the developer's machine, shared by
/// <c>ApiAppFactory</c> and Javbuddy.E2ETests' <c>JavbuddyAppFactory</c> (which compiles this file too) so the two can't
/// drift. The test hosts run as Development, so without this the developer's appsettings.Development.json, user secrets
/// and environment would leak in, and every writable folder would default into the Javbuddy project folder (the content
/// root) or next to the database.</summary>
internal static class IsolatedAppSettings
{
    // What the app reads while it registers its services, before a test host can take a configuration source away.
    // Blank means "not configured" for each of these. A setting read later needs no entry here.
    private static readonly string[] KeysReadAtRegistration =
    [
        "Api:Key",
        "Mcp:Key",
        "Mcp:Enabled",
        "Mcp:AllowDestructive",
        "Mcp:AllowWatchHistory",
        ForwardedHeadersSetup.EnabledKey,
        ForwardedHeadersSetup.FrameworkEnabledKey,
        "ImageUpload:MaxSizeMb",
        "ImageUpload:MaxBatchFiles",
        "OTEL_EXPORTER_OTLP_ENDPOINT",
        "OTEL_EXPORTER_OTLP_TRACES_ENDPOINT",
    ];

    private static readonly string[] HostPrefixes = ["ASPNETCORE_", "DOTNET_"];

    // Where the machine has its tools, not how the developer set the app up.
    private static readonly string[] KeptKeys = ["Ffmpeg:Path", "Ffmpeg:ProbePath"];

    /// <summary>Puts the database and every folder the app writes to under <paramref name="root"/> and drops the
    /// developer's own settings. A later <c>UseSetting</c> wins, so a factory sets what it needs after calling this.</summary>
    public static void Apply(IWebHostBuilder builder, string root)
    {
        Directory.CreateDirectory(root);
        foreach (var key in SettingsInHostVariables(Environment.GetEnvironmentVariables().Keys.Cast<string>()))
        {
            builder.UseSetting(key, "");
        }
        builder.UseSetting("Database:Provider", "Sqlite");
        builder.UseSetting("ConnectionStrings:Default", $"Data Source={Path.Combine(root, "javbuddy.db")}");
        builder.UseSetting("Data:Path", root);
        builder.UseSetting("ImageCache:Path", Path.Combine(root, "image-cache"));
        builder.UseSetting("ObjectStore:Path", Path.Combine(root, "objects"));
        builder.UseSetting("Backup:Path", Path.Combine(root, "backups"));
        builder.UseSetting("DataProtection:KeysPath", Path.Combine(root, "keys"));

        foreach (var key in KeysReadAtRegistration)
        {
            builder.UseSetting(key, "");
        }

        builder.ConfigureAppConfiguration((context, config) =>
        {
            var kept = KeptKeys.Select(key => KeyValuePair.Create(key, context.Configuration[key])).Where(s => s.Value is not null).ToList();
            foreach (var source in config.Sources.Where(IsTheDevelopers).ToList())
            {
                config.Sources.Remove(source);
            }
            config.AddInMemoryCollection(kept);
        });
    }

    /// <summary>The app settings among the variables with a host prefix, such as <c>ASPNETCORE_WatchHistory__Enabled</c>. The test
    /// host passes those on as command line arguments, like its own settings, so they can only be blanked by name. The host's
    /// own variables (<c>ASPNETCORE_ENVIRONMENT</c>, <c>ASPNETCORE_URLS</c>, …) stay: they have no section.</summary>
    internal static IEnumerable<string> SettingsInHostVariables(IEnumerable<string> variables) =>
        from variable in variables
        from prefix in HostPrefixes
        where variable.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        let key = variable[prefix.Length..].Replace("__", ":", StringComparison.Ordinal)
        where key.Contains(':') || key.Equals("AllowedHosts", StringComparison.OrdinalIgnoreCase)
        where !KeptKeys.Contains(key, StringComparer.OrdinalIgnoreCase)
        select key;

    // The environment, and every settings file (user secrets too) but the one the app ships with.
    private static bool IsTheDevelopers(IConfigurationSource source) =>
        source is EnvironmentVariablesConfigurationSource or JsonConfigurationSource { Path: not "appsettings.json" };
}
