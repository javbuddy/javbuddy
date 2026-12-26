using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Settings;

/// <summary>One tile's worth of status for Settings &gt; Connections' status grid. Configured is
/// derived from settings presence (env var or DB row with required fields set) — this is not a
/// live connectivity check, which stays a deliberate "Test connection" click inside each
/// integration's own form.</summary>
public sealed record ConnectionStatus(string Key, bool Configured, bool EnvConfigured, string Summary);

public interface IConnectionStatusService
{
    Task<List<ConnectionStatus>> GetStatusesAsync(CancellationToken ct = default);

    /// <summary>Local Library's tile status for Settings &gt; Metadata — kept out of
    /// <see cref="GetStatusesAsync"/> since Connections lists only external services.</summary>
    Task<ConnectionStatus> GetLocalLibraryStatusAsync(CancellationToken ct = default);
}

/// <summary>Backs the Settings &gt; Connections status grid: one read-only status per
/// integration tile, reusing each integration's XxxEnvConfig field set and required-fields check
/// rather than re-deriving "is this configured" logic.</summary>
public sealed class ConnectionStatusService(IDbContextFactory<AppDbContext> dbFactory, IConfiguration configuration, IPathMappingService pathMappingService) : IConnectionStatusService
{
    public async Task<List<ConnectionStatus>> GetStatusesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var javinizer = await db.JavinizerSettings.ReadSingleRowAsync(ct);
        var prowlarr = await db.ProwlarrSettings.ReadSingleRowAsync(ct);
        var jellyfin = await db.JellyfinSettings.ReadSingleRowAsync(ct);
        var qbittorrent = await db.QBittorrentSettings.ReadSingleRowAsync(ct);
        var flareSolverr = await db.FlareSolverrSettings.ReadSingleRowAsync(ct);
        var pathMappings = await pathMappingService.GetAllAsync(ct);

        return
        [
            BuildJavinizerStatus(javinizer),
            BuildProwlarrStatus(prowlarr),
            BuildJellyfinStatus(jellyfin),
            BuildQBittorrentStatus(qbittorrent),
            BuildFlareSolverrStatus(flareSolverr),
            BuildPathMappingsStatus(pathMappings)
        ];
    }

    // Each integration's settings in effect, per field (environment variable over saved row), as its client sees them.
    // EnvConfigured is set when any field comes from the environment.
    private ConnectionStatus BuildJavinizerStatus(JavinizerSettings? db) =>
        BuildStatus("javinizer", JavinizerEnvConfig.Fields.Merge(configuration, db), JavinizerEnvConfig.IsSet(configuration), JavinizerEnvConfig.HasRequiredFields);

    private ConnectionStatus BuildProwlarrStatus(ProwlarrSettings? db) =>
        BuildStatus("prowlarr", ProwlarrEnvConfig.Fields.Merge(configuration, db), ProwlarrEnvConfig.IsSet(configuration), ProwlarrEnvConfig.HasRequiredFields);

    private ConnectionStatus BuildJellyfinStatus(JellyfinSettings? db)
    {
        var settings = JellyfinEnvConfig.Fields.Merge(configuration, db);
        var envConfigured = JellyfinEnvConfig.IsSet(configuration);
        return settings.Enabled
            ? BuildStatus("jellyfin", settings, envConfigured, JellyfinEnvConfig.HasRequiredFields)
            : new ConnectionStatus("jellyfin", false, envConfigured, "Disabled");
    }

    private static ConnectionStatus BuildStatus<TSettings>(string key, TSettings settings, bool envConfigured, Func<TSettings, bool> hasRequiredFields)
        where TSettings : IHasConnectionUrls
    {
        var configured = hasRequiredFields(settings);
        return new ConnectionStatus(key, configured, envConfigured, configured ? settings.BaseUrl ?? "Configured" : "Not configured");
    }

    public async Task<ConnectionStatus> GetLocalLibraryStatusAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var localLibrary = await db.LocalLibrarySettings.ReadSingleRowAsync(ct);
        return BuildLocalLibraryStatus(localLibrary);
    }

    private ConnectionStatus BuildLocalLibraryStatus(LocalLibrarySettings? db)
    {
        var envConfigured = LocalLibraryEnvConfig.IsSet(configuration);
        var rootPathCount = envConfigured
            ? LocalLibraryEnvConfig.GetRootPaths(configuration).Count
            : (db?.RootPaths ?? "").Split([',', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Length;
        var configured = rootPathCount > 0;
        return new ConnectionStatus("locallibrary", configured, envConfigured, configured ? $"{rootPathCount} root path{(rootPathCount == 1 ? "" : "s")} configured" : "Not configured");
    }

    private ConnectionStatus BuildQBittorrentStatus(QBittorrentSettings? db) =>
        BuildStatus("qbittorrent", QBittorrentEnvConfig.Fields.Merge(configuration, db), QBittorrentEnvConfig.IsSet(configuration), QBittorrentEnvConfig.HasRequiredFields);

    private ConnectionStatus BuildFlareSolverrStatus(FlareSolverrSettings? db) =>
        BuildStatus("flaresolverr", ChallengeSolverEnvConfig.Fields.Merge(configuration, db), ChallengeSolverEnvConfig.IsSet(configuration), ChallengeSolverEnvConfig.HasRequiredFields);

    private static ConnectionStatus BuildPathMappingsStatus(List<PathMapping> pathMappings)
    {
        var count = pathMappings.Count;
        return new ConnectionStatus("pathmappings", count > 0, false, count > 0 ? $"{count} rule{(count == 1 ? "" : "s")}" : "No mappings");
    }
}
