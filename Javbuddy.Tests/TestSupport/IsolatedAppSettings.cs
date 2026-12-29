using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace Javbuddy.Tests.TestSupport;

/// <summary>The settings that keep a test-hosted app away from the developer's machine, shared by
/// <c>ApiAppFactory</c> and Javbuddy.E2ETests' <c>JavbuddyAppFactory</c> (which compiles this file too) so the two can't
/// drift. The test hosts run as Development, so without this the developer's appsettings.Development.json, user secrets
/// and environment would leak in, and every writable folder would default into the Javbuddy project folder (the content
/// root) or next to the database.</summary>
internal static class IsolatedAppSettings
{
    // Blank means "not configured" for each of these.
    private static readonly string[] BlankKeys =
    [
        "Javinizer:BaseUrl",
        "Javinizer:ExternalUrl",
        "Javinizer:ApiKey",
        "Javinizer:ApiToken",
        "Prowlarr:BaseUrl",
        "Prowlarr:ExternalUrl",
        "Prowlarr:ApiKey",
        "Jellyfin:Enabled",
        "Jellyfin:BaseUrl",
        "Jellyfin:ExternalUrl",
        "Jellyfin:ApiKey",
        "QBittorrent:BaseUrl",
        "QBittorrent:ExternalUrl",
        "QBittorrent:ApiKey",
        "QBittorrent:Category",
        "ChallengeSolver:BaseUrl",
        "ChallengeSolver:MaxTimeoutMs",
        "FlareSolverr:BaseUrl",
        "FlareSolverr:MaxTimeoutMs",
        "Api:Key",
        "Mcp:Key",
        "Mcp:Enabled",
        "Mcp:AllowDestructive",
        "PathMapping:AppPrefix",
        "PathMapping:JavinizerPrefix",
        "PathMapping:QBittorrentPrefix",
        "R18Dev:Enabled",
        "R18Dev:DumpSourceOverride",
        "DeoVr:Enabled",
        "AllowedHosts",
    ];

    private static readonly string[] ArrayKeys = ["LocalLibrary:RootPaths", "Javinizer:DestinationAliases"];

    /// <summary>Puts the database and every folder the app writes to under <paramref name="root"/> and blanks the
    /// integrations and keys. A later <c>UseSetting</c> wins, so a factory sets what it needs after calling this.</summary>
    public static void Apply(IWebHostBuilder builder, string root)
    {
        Directory.CreateDirectory(root);
        builder.UseSetting("Database:Provider", "Sqlite");
        builder.UseSetting("ConnectionStrings:Default", $"Data Source={Path.Combine(root, "javbuddy.db")}");
        builder.UseSetting("Data:Path", root);
        builder.UseSetting("ImageCache:Path", Path.Combine(root, "image-cache"));
        builder.UseSetting("ObjectStore:Path", Path.Combine(root, "objects"));
        builder.UseSetting("Backup:Path", Path.Combine(root, "backups"));
        builder.UseSetting("DataProtection:KeysPath", Path.Combine(root, "keys"));

        foreach (var key in BlankKeys)
        {
            builder.UseSetting(key, "");
        }

        // Array settings bind as child keys ("...:0", "...:0:Name"), which UseSetting on the parent can't remove.
        builder.ConfigureAppConfiguration((context, config) =>
        {
            var childOverrides = ArrayKeys
                .SelectMany(key => context.Configuration.GetSection(key).AsEnumerable())
                .Where(entry => entry.Value is not null)
                .ToDictionary(entry => entry.Key, _ => (string?)"");
            if (childOverrides.Count > 0)
            {
                config.AddInMemoryCollection(childOverrides);
            }
        });
    }
}
