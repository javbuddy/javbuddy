using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.QBittorrent;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Torrents;

/// <summary>The single env/appsettings-configured path mapping — see <see cref="PathMappingEnvConfig"/>.
/// Only one is supported via env vars (unlike the DB-backed Settings page, which allows several) —
/// a deployment only ever has one qBittorrent/javinizer-go path-layout pairing to configure.</summary>
public sealed record PathMappingEntry(string QBittorrentPrefix, string JavinizerPrefix, string? AppPrefix);

/// <summary>Reads the env/appsettings-configured path mapping ("PathMapping:QBittorrentPrefix",
/// "PathMapping:JavinizerPrefix", "PathMapping:AppPrefix" — standard .NET env form
/// "PathMapping__QBittorrentPrefix" etc.), which takes precedence over the Settings page when set.</summary>
public static class PathMappingEnvConfig
{
    public static PathMappingEntry? GetMapping(IConfiguration configuration)
    {
        var qbittorrentPrefix = configuration["PathMapping:QBittorrentPrefix"];
        var javinizerPrefix = configuration["PathMapping:JavinizerPrefix"];
        if (string.IsNullOrWhiteSpace(qbittorrentPrefix) || string.IsNullOrWhiteSpace(javinizerPrefix)) return null;

        var appPrefix = configuration["PathMapping:AppPrefix"];
        return new PathMappingEntry(qbittorrentPrefix, javinizerPrefix, string.IsNullOrWhiteSpace(appPrefix) ? null : appPrefix);
    }

    public static bool IsSet(IConfiguration configuration) => GetMapping(configuration) is not null;
}

public interface IPathMappingService
{
    Task<List<PathMapping>> GetAllAsync(CancellationToken ct = default);
    Task<PathMapping> AddAsync(string qbittorrentPrefix, string javinizerPrefix, string? appPrefix, CancellationToken ct = default);
    Task UpdateAsync(int id, string qbittorrentPrefix, string javinizerPrefix, string? appPrefix, CancellationToken ct = default);
    Task DeleteAsync(int id, CancellationToken ct = default);

    /// <summary>Rewrites path using the longest matching configured prefix (qBittorrent-side →
    /// javinizer-go-side), matched on a path-segment boundary so e.g. "/downloads/javinizarr"
    /// doesn't also match "/downloads/javinizarr2/...". Returns path unchanged if no configured
    /// prefix matches. A path outside every mapping, such as a torrent in another qBittorrent category, falls back to
    /// the parents of mappings whose both sides end in Javbuddy's qBittorrent category folder.</summary>
    Task<string> TranslateAsync(string path, CancellationToken ct = default);

    /// <summary>Rewrites path using the longest matching configured prefix (qBittorrent-side →
    /// Javbuddy's own process view), for callers that need to open the file directly (see the VR
    /// VR merge), with the same category-parent fallback as TranslateAsync. Returns path
    /// unchanged if no configured mapping has an AppPrefix.</summary>
    Task<string> TranslateToAppPathAsync(string path, CancellationToken ct = default);

    /// <summary>The way back: a path as javinizer-go sees it, rewritten to Javbuddy's own view. A mapping without an
    /// AppPrefix leads to the qBittorrent side, which is the same place where Javbuddy shares qBittorrent's paths.</summary>
    Task<string> TranslateFromJavinizerAsync(string path, CancellationToken ct = default);
}

/// <summary>Manages user-configured path-prefix rewrite rules bridging qBittorrent's filesystem
/// view of a download to javinizer-go's own filesystem view of the same file — the two commonly
/// run on different hosts/containers with different mounts.</summary>
public sealed class PathMappingService(IDbContextFactory<AppDbContext> dbFactory, IConfiguration configuration, IQBittorrentClient qBittorrentClient) : IPathMappingService
{
    public async Task<List<PathMapping>> GetAllAsync(CancellationToken ct = default)
    {
        var envMapping = PathMappingEnvConfig.GetMapping(configuration);
        if (envMapping is not null)
        {
            return
            [
                new PathMapping
                {
                    QBittorrentPrefix = TrimTrailingSlashes(envMapping.QBittorrentPrefix),
                    JavinizerPrefix = TrimTrailingSlashes(envMapping.JavinizerPrefix),
                    AppPrefix = string.IsNullOrWhiteSpace(envMapping.AppPrefix) ? null : TrimTrailingSlashes(envMapping.AppPrefix)
                }
            ];
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.PathMappings.AsNoTracking().OrderBy(m => m.QBittorrentPrefix).ToListAsync(ct);
    }

    public async Task<PathMapping> AddAsync(string qbittorrentPrefix, string javinizerPrefix, string? appPrefix, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var mapping = new PathMapping
        {
            QBittorrentPrefix = TrimTrailingSlashes(qbittorrentPrefix),
            JavinizerPrefix = TrimTrailingSlashes(javinizerPrefix),
            AppPrefix = string.IsNullOrWhiteSpace(appPrefix) ? null : TrimTrailingSlashes(appPrefix)
        };
        db.PathMappings.Add(mapping);
        await db.SaveChangesAsync(ct);
        return mapping;
    }

    public async Task UpdateAsync(int id, string qbittorrentPrefix, string javinizerPrefix, string? appPrefix, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var existing = await db.PathMappings.FindAsync([id], ct);
        if (existing is null) return;

        existing.QBittorrentPrefix = TrimTrailingSlashes(qbittorrentPrefix);
        existing.JavinizerPrefix = TrimTrailingSlashes(javinizerPrefix);
        existing.AppPrefix = string.IsNullOrWhiteSpace(appPrefix) ? null : TrimTrailingSlashes(appPrefix);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var existing = await db.PathMappings.FindAsync(new object[] { id }, ct);
        if (existing is null) return;

        db.PathMappings.Remove(existing);
        await db.SaveChangesAsync(ct);
    }

    public async Task<string> TranslateAsync(string path, CancellationToken ct = default) =>
        await TranslateAsync(path, m => m.QBittorrentPrefix, m => m.JavinizerPrefix, ct);

    public async Task<string> TranslateToAppPathAsync(string path, CancellationToken ct = default) =>
        await TranslateAsync(path, m => m.QBittorrentPrefix, m => m.AppPrefix, ct);

    public async Task<string> TranslateFromJavinizerAsync(string path, CancellationToken ct = default) =>
        await TranslateAsync(path, m => m.JavinizerPrefix, m => string.IsNullOrEmpty(m.AppPrefix) ? m.QBittorrentPrefix : m.AppPrefix, ct);

    private async Task<string> TranslateAsync(
        string path,
        Func<PathMapping, string?> sourcePrefixSelector,
        Func<PathMapping, string?> targetPrefixSelector,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;

        var mappings = await GetAllAsync(ct);
        var pairs = mappings
            .Select(m => (Source: sourcePrefixSelector(m), Target: targetPrefixSelector(m)))
            .Where(p => !string.IsNullOrEmpty(p.Source) && !string.IsNullOrEmpty(p.Target))
            .Select(p => (Source: p.Source!, Target: p.Target!))
            .ToList();

        var translated = TranslateWithLongestMatch(path, pairs);
        if (translated is not null) return translated;

        // A torrent taken over from another qBittorrent category sits beside Javbuddy's category folder, not inside it.
        // A mapping whose two sides both end in that category folder ("/downloads/javbuddy" → "/scratch/torrent/javbuddy")
        // says how the parents line up too ("/downloads" → "/scratch/torrent"), so fall back to those.
        // Only for a path no mapping covers at all: one covered by a mapping without this target (say, no Javbuddy
        // prefix) keeps that mapping's meaning rather than borrowing another's parent.
        if (pairs.Count == 0 || mappings.Any(m => IsUnderPrefix(path, sourcePrefixSelector(m)))) return path;
        var category = await qBittorrentClient.GetCategoryAsync(ct);
        if (string.IsNullOrEmpty(category)) return path;

        var parentPairs = pairs
            .Select(p => (Source: ParentOfCategoryFolder(p.Source, category), Target: ParentOfCategoryFolder(p.Target, category)))
            .Where(p => p.Source is not null && p.Target is not null)
            .Select(p => (Source: p.Source!, Target: p.Target!))
            .ToList();
        return TranslateWithLongestMatch(path, parentPairs) ?? path;
    }

    /// <summary>Rewrites path with the longest source prefix it starts with on a path-segment boundary, or null when none does.</summary>
    private static string? TranslateWithLongestMatch(string path, List<(string Source, string Target)> pairs)
    {
        (string Source, string Target)? best = null;
        foreach (var pair in pairs)
        {
            if (!IsUnderPrefix(path, pair.Source)) continue;
            if (best is null || pair.Source.Length > best.Value.Source.Length) best = pair;
        }

        if (best is null) return null;

        // The root ("/") is the only prefix that ends in a separator, which is also the one the rest starts with.
        var translated = best.Value.Target.TrimEnd('/', '\\') + path[best.Value.Source.TrimEnd('/', '\\').Length..];
        return translated.Length == 0 ? best.Value.Target : translated;
    }

    /// <summary>Whether path is prefix itself or inside it, matched on a path-segment boundary.</summary>
    internal static bool IsUnderPrefix(string path, string? prefix)
    {
        if (string.IsNullOrEmpty(prefix)) return false;
        if (prefix is "/" or "\\") return path.StartsWith(prefix, StringComparison.Ordinal);
        var isSegmentMatch = path.Length == prefix.Length || (prefix.Length < path.Length && path[prefix.Length] is '/' or '\\');
        return isSegmentMatch && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The prefix with its trailing category folder removed ("/scratch/torrent/javbuddy" → "/scratch/torrent"),
    /// or null when it doesn't end in that folder or nothing would be left. A nested category ("jav/vr") is a nested folder.</summary>
    public static string? ParentOfCategoryFolder(string prefix, string category)
    {
        var folder = category.Replace('\\', '/').Trim('/');
        if (folder.Length == 0) return null;

        var normalized = prefix.Replace('\\', '/');
        if (!normalized.EndsWith("/" + folder, StringComparison.OrdinalIgnoreCase)) return null;

        var parent = prefix[..(prefix.Length - folder.Length - 1)];
        return parent.Length == 0 ? null : parent;
    }

    /// <summary>The root stays "/": without it, nothing would be left to match.</summary>
    private static string TrimTrailingSlashes(string value)
    {
        var trimmed = value.TrimEnd('/', '\\');
        return trimmed.Length == 0 && value.Length > 0 ? value[..1] : trimmed;
    }
}
