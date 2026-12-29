using Javbuddy.Services.Common;
using Javbuddy.Services.Torrents;

namespace Javbuddy.Services.Javinizer;

public enum DestinationAccessProblem
{
    /// <summary>Not inside any of javinizer-go's <c>allowed_directories</c>.</summary>
    NotAllowed,
    /// <summary>Inside one of javinizer-go's <c>denied_directories</c>.</summary>
    Denied
}

public enum DestinationAccessPathKind
{
    /// <summary>A sort destination (<c>Javinizer__DestinationAliases</c>): javinizer-go organizes into it.</summary>
    Destination,
    /// <summary>A path mapping's javinizer-go-side prefix: javinizer-go scans downloads there.</summary>
    DownloadFolder
}

/// <summary>A javinizer-go-side folder Javbuddy hands to javinizer-go: <paramref name="Name"/> is the
/// alias name for a destination, or the qBittorrent-side prefix for a path mapping.</summary>
public sealed record DestinationAccessPath(DestinationAccessPathKind Kind, string Name, string Path);

public sealed record DestinationAccessIssue(DestinationAccessPath Path, DestinationAccessProblem Problem);

/// <summary>Outcome of comparing the configured destination aliases and path mappings with javinizer-go's directory
/// rules. <see cref="CheckError"/> is set when the rules couldn't be read, in which case
/// <see cref="Issues"/> is empty but says nothing.</summary>
public sealed record DestinationAccessReport(IReadOnlyList<DestinationAccessIssue> Issues, string? CheckError)
{
    public static readonly DestinationAccessReport None = new([], null);
}

/// <summary>Mirrors the allow/deny part of javinizer-go's <c>PathValidator</c>
/// (internal/api/core/path_validator.go) on the path strings alone: a path is covered by a base
/// when it equals it or lies below it by whole segments, so <c>/library</c> doesn't cover
/// <c>/library2</c>. An empty allowlist denies everything, as javinizer-go does. Symlinks and
/// <c>~</c> can't be resolved from here, so a path that only matches after resolution is reported
/// as uncovered.</summary>
public static class DestinationAccessChecker
{
    public static IReadOnlyList<DestinationAccessIssue> Evaluate(IEnumerable<DestinationAccessPath> paths, JavinizerSecurityConfigDto security)
    {
        var issues = new List<DestinationAccessIssue>();
        foreach (var path in paths)
        {
            if (!IsAllowed(path.Path, security.AllowedDirectories))
            {
                issues.Add(new DestinationAccessIssue(path, DestinationAccessProblem.NotAllowed));
            }
            else if (security.DeniedDirectories.Any(b => IsWithin(path.Path, b)))
            {
                issues.Add(new DestinationAccessIssue(path, DestinationAccessProblem.Denied));
            }
        }
        return issues;
    }

    /// <summary>Whether <paramref name="path"/> is inside a usable allowlist entry. Like javinizer-go,
    /// an entry that is a filesystem root (<c>/</c>, <c>C:\</c>) doesn't count: it fails closed.</summary>
    public static bool IsAllowed(string path, IEnumerable<string> allowedDirectories) =>
        allowedDirectories.Where(b => !IsFilesystemRoot(b)).Any(b => IsWithin(path, b));

    public static bool IsFilesystemRoot(string path)
    {
        var n = Normalize(path);
        return n == "/" || (n.Length == 2 && char.IsAsciiLetter(n[0]) && n[1] == ':');
    }

    public static bool IsWithin(string path, string baseDir)
    {
        var p = Normalize(path);
        var b = Normalize(baseDir);
        if (p.Length == 0 || b.Length == 0) return false;
        if (p == b) return true;
        var prefix = b.EndsWith('/') ? b : b + "/";
        return p.StartsWith(prefix, StringComparison.Ordinal);
    }

    /// <summary>Collapses separators and <c>.</c>/<c>..</c> segments the way Go's
    /// <c>filepath.Clean</c> does, treating <c>\</c> as a separator too.</summary>
    private static string Normalize(string path)
    {
        var trimmed = path.Trim().Replace('\\', '/');
        if (trimmed.Length == 0) return "";
        var rooted = trimmed.StartsWith('/');
        var segments = new List<string>();
        foreach (var segment in trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".") continue;
            if (segment == ".." && segments.Count > 0 && segments[^1] != "..")
            {
                segments.RemoveAt(segments.Count - 1);
                continue;
            }
            segments.Add(segment);
        }
        var joined = string.Join('/', segments);
        return rooted ? "/" + joined : joined;
    }
}

public interface IJavinizerDestinationAccessService
{
    /// <summary>Checks every configured destination alias, and the javinizer-go side of every path
    /// mapping (javinizer-go only scans inside its allowed directories too), against javinizer-go's
    /// directory rules. Returns <see cref="DestinationAccessReport.None"/> when neither is configured.</summary>
    Task<DestinationAccessReport> CheckAsync(CancellationToken ct = default);

    /// <summary>Why javinizer-go may not scan <paramref name="scanPath"/>, or null when its directory rules aren't the reason
    /// (or couldn't be read). A folder that isn't allowed is reported as the one to allow:
    /// <paramref name="savePath"/>, where the download client saves everything, when the scanned path is inside it, so that
    /// the next download works too. Both paths are as javinizer-go sees them.</summary>
    Task<DestinationAccessIssue?> CheckScanPathAsync(string scanPath, string? savePath, CancellationToken ct = default);

    /// <summary>Adds <paramref name="path"/> to javinizer-go's <c>allowed_directories</c>, sending
    /// the other security fields back unchanged. Only ever called on an explicit user action.</summary>
    Task<OperationResult> AllowDirectoryAsync(string path, CancellationToken ct = default);
}

public sealed class JavinizerDestinationAccessService(IJavinizerClient javinizerClient, IPathMappingService pathMappingService, IConfiguration configuration) : IJavinizerDestinationAccessService
{
    public async Task<DestinationAccessReport> CheckAsync(CancellationToken ct = default)
    {
        var mappings = await pathMappingService.GetAllAsync(ct);
        List<DestinationAccessPath> paths =
        [
            .. JavinizerEnvConfig.GetDestinationAliases(configuration)
                .Select(a => new DestinationAccessPath(DestinationAccessPathKind.Destination, a.Name, a.Path)),
            .. mappings
                // A mapping of the root says nothing about which folders are used, and javinizer-go ignores a root it is told to allow.
                .Where(m => !string.IsNullOrWhiteSpace(m.JavinizerPrefix) && !DestinationAccessChecker.IsFilesystemRoot(m.JavinizerPrefix))
                .Select(m => new DestinationAccessPath(DestinationAccessPathKind.DownloadFolder, m.QBittorrentPrefix, m.JavinizerPrefix))
        ];
        if (paths.Count == 0)
        {
            return DestinationAccessReport.None;
        }

        var result = await javinizerClient.GetSecurityConfigAsync(ct);
        if (!result.Success || result.Security is null)
        {
            return new DestinationAccessReport([], result.ErrorMessage ?? "Could not read javinizer-go's allowed directories.");
        }

        return new DestinationAccessReport(DestinationAccessChecker.Evaluate(paths, result.Security), null);
    }

    public async Task<DestinationAccessIssue?> CheckScanPathAsync(string scanPath, string? savePath, CancellationToken ct = default)
    {
        var result = await javinizerClient.GetSecurityConfigAsync(ct);
        if (!result.Success || result.Security is null) return null;

        var scanned = new DestinationAccessPath(DestinationAccessPathKind.DownloadFolder, "", scanPath);
        var issue = DestinationAccessChecker.Evaluate([scanned], result.Security).FirstOrDefault();
        if (issue?.Problem != DestinationAccessProblem.NotAllowed) return issue;

        // javinizer-go ignores an allowed directory that is a filesystem root, so offering one wouldn't help.
        var folder = new[] { savePath, scanPath }.FirstOrDefault(p =>
            !string.IsNullOrWhiteSpace(p) && !DestinationAccessChecker.IsFilesystemRoot(p) && DestinationAccessChecker.IsWithin(scanPath, p));
        return folder is null ? null : issue with { Path = scanned with { Path = folder } };
    }

    public async Task<OperationResult> AllowDirectoryAsync(string path, CancellationToken ct = default)
    {
        var current = await javinizerClient.GetSecurityConfigAsync(ct);
        if (!current.Success || current.Security is null)
        {
            return OperationResult.Fail(current.ErrorMessage ?? "Could not read javinizer-go's allowed directories.");
        }

        var security = current.Security;
        if (DestinationAccessChecker.IsAllowed(path, security.AllowedDirectories))
        {
            return OperationResult.Ok();
        }

        security.AllowedDirectories = [.. security.AllowedDirectories, path];
        var updated = await javinizerClient.UpdateSecurityConfigAsync(security, ct);
        return updated.Success ? OperationResult.Ok() : OperationResult.Fail(updated.ErrorMessage ?? "javinizer-go rejected the change.");
    }
}
