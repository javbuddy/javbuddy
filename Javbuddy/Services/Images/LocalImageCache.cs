using Javbuddy.Models;
using Javbuddy.Services.DeoVr;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.SceneMedia;

namespace Javbuddy.Services.Images;

public enum ImageCacheMode
{
    Disabled,
    Thumbnails,
    LocalMovies,
    AllMovies,
}

/// <summary>Controls which images use the on-disk cache and optional retention limits. Settings
/// come from ImageCache:Mode, ImageCache:TtlHours, and ImageCache:MaxSizeMb (environment form
/// ImageCache__Mode, ImageCache__TtlHours, and ImageCache__MaxSizeMb). Unset or invalid limits
/// are unlimited, and the default mode caches every local movie and actor image only.</summary>
public sealed record ImageCacheSettings(ImageCacheMode Mode, TimeSpan? Ttl, long? MaxSizeBytes)
{
    public static ImageCacheSettings Default { get; } = new(ImageCacheMode.LocalMovies, null, null);

    public static ImageCacheSettings FromConfiguration(IConfiguration configuration)
    {
        var mode = EnvConfig.GetEnum<ImageCacheMode>(configuration, "ImageCache:Mode") ?? Default.Mode;
        return new ImageCacheSettings(mode, GetTtl(configuration), GetMaxSizeBytes(configuration));
    }

    /// <summary><c>ImageCache:TtlHours</c>, or null (no expiry) when unset or not a positive number.</summary>
    public static TimeSpan? GetTtl(IConfiguration configuration)
    {
        if (EnvConfig.GetDouble(configuration, "ImageCache:TtlHours", positive: true) is not { } hours) return null;
        // Beyond TimeSpan's range is as good as no expiry.
        return hours < TimeSpan.MaxValue.TotalHours ? TimeSpan.FromHours(hours) : null;
    }

    /// <summary><c>ImageCache:MaxSizeMb</c> in bytes, or null (no limit) when unset or not a positive number.</summary>
    public static long? GetMaxSizeBytes(IConfiguration configuration) =>
        EnvConfig.GetDouble(configuration, "ImageCache:MaxSizeMb", positive: true) is { } maxSizeMb ? ToMaxSizeBytes(maxSizeMb) : null;

    public bool CachesLocalVariant(string variant) => Mode switch
    {
        ImageCacheMode.Disabled => false,
        ImageCacheMode.Thumbnails => variant == LocalImageCacheService.VariantThumb,
        _ => true,
    };

    public bool CachesExternalImages => Mode == ImageCacheMode.AllMovies;

    public bool IsExpired(DateTime updatedAtUtc) => Ttl is { } ttl && updatedAtUtc < DateTime.UtcNow - ttl;

    // A configured MaxSizeMb large enough to overflow long once converted to bytes is invalid
    // input, not a real limit — fall back to unlimited rather than throwing at startup.
    private static long? ToMaxSizeBytes(double maxSizeMb)
    {
        var bytes = maxSizeMb * 1024d * 1024d;
        return bytes < long.MaxValue ? (long)bytes : null;
    }
}

/// <summary>Reads the local image cache root directory and WebP quality settings from environment
/// variables / appsettings. Path falls back to a folder next to the app when unset; quality falls
/// back to ImageConverter built-in defaults.</summary>
public static class LocalImageCacheEnvConfig
{
    public static string? GetPath(IConfiguration configuration)
    {
        var path = configuration["ImageCache:Path"];
        return string.IsNullOrWhiteSpace(path) ? null : path;
    }

    public static int GetQuality(IConfiguration configuration, string key, int defaultValue) =>
        EnvConfig.GetInt(configuration, $"ImageCache:{key}") is { } value ? Math.Clamp(value, 1, 100) : defaultValue;
}

/// <summary>Maps a cached image opaque StorageId to its sharded WebP location (a WebM video for a
/// scene/highlight hover preview, a JPEG for a DeoVR timeline mosaic).</summary>
public interface ILocalImageCache
{
    /// <summary>Every cached file under the root, in one walk of its shard folders. Only the cache's own layout is
    /// listed: a file in a two-hex shard folder directly under the root (<c>ab/</c>), named after a storage id in Guid
    /// "N" form that starts with that shard (<c>ab….webp</c>), with a cache extension (.webp, .webm or .jpg), or the
    /// <see cref="TempPath"/> a generator writes it through (<c>ab….tmp.webm</c>), which an interrupted run leaves behind
    /// and the sweep has to clean up. Anything
    /// else under the root (another folder, such as <c>clip-exports/</c>, which its own sweeper looks after, or a file
    /// some other program put there) is never listed, so cache maintenance never deletes it. The FileInfos come
    /// straight from the enumeration, so reading Length or LastWriteTimeUtc needs no second look-up per file.</summary>
    static IEnumerable<FileInfo> EnumerateFileInfos(string rootPath) =>
        new DirectoryInfo(rootPath).EnumerateDirectories()
            .Where(directory => IsShardDirectoryName(directory.Name))
            .SelectMany(directory => directory.EnumerateFiles().Where(file => IsCacheFile(directory.Name, file.Name)));

    static IEnumerable<string> EnumerateFiles(string rootPath) =>
        EnumerateFileInfos(rootPath).Select(file => file.FullName);

    /// <summary>A storage id's sharded path under the root: <c>&lt;root&gt;/ab/ab….webp</c>.</summary>
    static string ShardedPath(string rootPath, Guid storageId)
    {
        var name = storageId.ToString("N");
        return Path.Combine(rootPath, name[..2], name + ".webp");
    }

    /// <summary>The suffix a cache file's temp stem carries; see <see cref="TempPath"/>.</summary>
    const string TempStemSuffix = ".tmp";

    /// <summary>The sibling temp file a cache file is written through before it's moved into place
    /// (<c>ab….webm</c> → <c>ab….tmp.webm</c>). It keeps the cache layout, so a leftover is still listed (and swept).</summary>
    static string TempPath(string storagePath) =>
        Path.ChangeExtension(storagePath, TempStemSuffix + Path.GetExtension(storagePath));

    /// <summary>Writes a cache file without ever exposing a half-written one: the bytes go to a
    /// sibling temp file with a fresh name (still in the cache layout, so a leftover from a crash is
    /// listed and swept like any orphan), which then replaces <paramref name="storagePath"/> in one
    /// rename. A reconversion that reuses a storage id therefore never truncates the file a
    /// concurrent <c>/image-cache</c> request, or a browser range request, is reading.</summary>
    static async Task WriteFileAtomicallyAsync(string storagePath, byte[] bytes, CancellationToken ct)
    {
        var shard = Path.GetFileName(Path.GetDirectoryName(storagePath)) ?? "";
        var fresh = Guid.NewGuid().ToString("N");
        var stem = shard.Length == 2 && IsShardDirectoryName(shard) ? shard + fresh[2..] : fresh;
        var temp = Path.Combine(Path.GetDirectoryName(storagePath)!, stem + TempStemSuffix + Path.GetExtension(storagePath));
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, ct);
            File.Move(temp, storagePath, overwrite: true);
        }
        catch
        {
            BestEffortFile.TryDeleteFile(temp);
            throw;
        }
    }

    private static bool IsShardDirectoryName(string name) =>
        name.Length == 2 && name.All(char.IsAsciiHexDigitLower);

    private static bool IsCacheFile(string shard, string fileName)
    {
        var extension = Path.GetExtension(fileName);
        if (!extension.Equals(".webp", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".webm", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Exactly the name GetStoragePath (or TempPath) writes: lowercase Guid "N", in the folder named after its first
        // two characters.
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (stem.EndsWith(TempStemSuffix, StringComparison.Ordinal)) stem = stem[..^TempStemSuffix.Length];
        return Guid.TryParseExact(stem, "N", out var storageId)
            && string.Equals(stem, storageId.ToString("N"), StringComparison.Ordinal)
            && stem.StartsWith(shard, StringComparison.Ordinal);
    }

    static string FileExtension(string variant) => variant switch
    {
        SceneMediaService.VariantPreview => ".webm",
        DeoVrTimeline.CacheVariant => ".jpg",
        DeoVrThumbnailService.CacheVariant => ".jpg",
        _ => ".webp",
    };

    string RootPath { get; }

    int QualityFull { get; }

    int QualityThumb { get; }

    ImageCacheSettings Settings => ImageCacheSettings.Default;

    string GetStoragePath(Guid storageId);

    string GetStoragePath(Guid storageId, string variant) => Path.ChangeExtension(GetStoragePath(storageId), FileExtension(variant));

    string GetStoragePath(CachedImage row) => GetStoragePath(row.StorageId, row.Variant);

    bool IsCachedFile(string path)
    {
        var relativePath = Path.GetRelativePath(RootPath, path);
        return relativePath != ".." && !relativePath.StartsWith(".." + Path.DirectorySeparatorChar);
    }

    /// <summary>How stale a file's last-access time gets before <see cref="MarkServed"/> sets it again.</summary>
    static readonly TimeSpan ServedTimeResolution = TimeSpan.FromHours(1);

    /// <summary>Records that a cache file is being served, as its last-access time, which size-limit eviction orders by
    /// (least recently used first). Set explicitly because volumes are commonly mounted <c>noatime</c>, and at most once per
    /// <see cref="ServedTimeResolution"/>, so serving a grid of posters doesn't write metadata for each. The write time,
    /// which the ETag is made of, stays. Does nothing for a file that isn't the cache's own (a library image served as is).</summary>
    void MarkServed(FileInfo file)
    {
        if (!IsCachedFile(file.FullName) || !IsCacheFile(file.Directory?.Name ?? "", file.Name)) return;
        try
        {
            var now = DateTime.UtcNow;
            if (now - file.LastAccessTimeUtc >= ServedTimeResolution) file.LastAccessTimeUtc = now;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Evicted meanwhile, or not ours to touch: it only costs the file its place in the eviction order.
        }
    }
}

public sealed class LocalImageCache(IConfiguration configuration, IWebHostEnvironment env) : ILocalImageCache
{
    public string RootPath { get; } = ResolveRootPath(configuration, env.ContentRootPath);

    /// <summary>The cache root: <c>ImageCache:Path</c>, else <c>&lt;content root&gt;/cache</c>.</summary>
    public static string ResolveRootPath(IConfiguration configuration, string contentRootPath) =>
        LocalImageCacheEnvConfig.GetPath(configuration) ?? Path.Combine(contentRootPath, "cache");

    public int QualityFull { get; } = LocalImageCacheEnvConfig.GetQuality(configuration, "QualityFull", ImageConverter.WebPQualityFull);

    public int QualityThumb { get; } = LocalImageCacheEnvConfig.GetQuality(configuration, "QualityThumb", ImageConverter.WebPQualityThumb);

    public ImageCacheSettings Settings { get; } = ImageCacheSettings.FromConfiguration(configuration);

    public string GetStoragePath(Guid storageId) => ILocalImageCache.ShardedPath(RootPath, storageId);
}
