using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.DeoVr;

/// <summary>A movie's DeoVR list thumbnail: a JPEG to stream, else a remote URL to redirect to.</summary>
public sealed record DeoVrThumbnail(StoredObject? Image, string? RedirectUrl);

/// <summary>Serves a movie's DeoVR list thumbnail. DeoVR doesn't show WebP, so this is the local
/// fanart (any format the image cache reads) downscaled and re-encoded as JPEG, kept in the
/// disposable image cache, one entry per movie stamped with the source file's size and write time:
/// built on first request, or ahead of time by the Image Cache task (see PregenerateAsync), a changed
/// fanart rebuilds it in place, and the cache's TTL, size eviction and purge apply as to any cached image. With ImageCache:Mode Disabled it's built on every request and not kept. A movie
/// with no local fanart redirects to its remote cover.</summary>
public interface IDeoVrThumbnailService
{
    /// <summary>Null when the movie doesn't exist or has no image. The caller disposes the result's Image.</summary>
    Task<DeoVrThumbnail?> GetAsync(int movieId, CancellationToken ct = default);

    /// <summary>Builds and caches the movie's thumbnail unless it's already cached and up to date.
    /// True when it's cached; false when its fanart couldn't be converted; null when there's nothing
    /// to cache (no local fanart, or ImageCache:Mode Disabled).</summary>
    Task<bool?> PregenerateAsync(string code, CancellationToken ct = default);
}

public sealed class DeoVrThumbnailService(
    IDbContextFactory<AppDbContext> dbFactory,
    ILocalImageCacheService imageCacheService,
    ILocalImageCache imageCache,
    IImageCacheMaintenanceService cacheMaintenance,
    InFlightImageConversions inFlightConversions,
    ILogger<DeoVrThumbnailService> logger,
    TimeProvider timeProvider) : IDeoVrThumbnailService
{
    public const string CacheRole = "deovr-thumb";
    public const string CacheVariant = "deovr-thumb";
    public const int MaxEdge = 800;
    public const int JpegQuality = 80;

    private readonly DeoVrJpegCache cache = new(dbFactory, imageCache, cacheMaintenance, CacheRole, CacheVariant, timeProvider);

    private sealed record Thumbnail(byte[] Bytes, DateTimeOffset LastModified);

    public async Task<DeoVrThumbnail?> GetAsync(int movieId, CancellationToken ct = default)
    {
        string? code;
        string? coverUrl;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var movie = await db.Movies.AsNoTracking()
                .Where(m => m.Id == movieId)
                .Select(m => new { m.Code, m.MetaCoverUrl })
                .FirstOrDefaultAsync(ct);
            (code, coverUrl) = (movie?.Code, movie?.MetaCoverUrl);
        }
        if (string.IsNullOrWhiteSpace(code)) return null;

        var sourcePath = await imageCacheService.ResolveSourcePathAsync(code, LocalImageCacheService.RoleFanart, 0, ct);
        var source = string.IsNullOrEmpty(sourcePath) ? null : new FileInfo(sourcePath);
        if (source is { Exists: true } && await OpenAsync(code, source, ct) is { } image) return new DeoVrThumbnail(image, null);

        return Uri.TryCreate(coverUrl, UriKind.Absolute, out var remote) && (remote.Scheme == Uri.UriSchemeHttp || remote.Scheme == Uri.UriSchemeHttps)
            ? new DeoVrThumbnail(null, remote.AbsoluteUri)
            : null;
    }

    public async Task<bool?> PregenerateAsync(string code, CancellationToken ct = default)
    {
        if (!cache.IsEnabled) return null;

        var sourcePath = await imageCacheService.ResolveSourcePathAsync(code, LocalImageCacheService.RoleFanart, 0, ct);
        var source = string.IsNullOrEmpty(sourcePath) ? null : new FileInfo(sourcePath);
        if (source is not { Exists: true }) return null;

        if (await cache.HasCurrentAsync(code, row => MatchesSource(row, source), ct)) return true;

        var thumbnail = await inFlightConversions.RunOnceAsync(
            $"deovr-thumb:{code}", () => BuildAsync(code, source, caches: true, CancellationToken.None), ct);
        return thumbnail is not null;
    }

    private async Task<StoredObject?> OpenAsync(string code, FileInfo source, CancellationToken ct)
    {
        var caches = cache.IsEnabled;
        if (caches && await cache.OpenAsync(code, row => MatchesSource(row, source), ct) is { } cached) return cached;

        // Built detached from this request's cancellation (see RunOnceAsync), so the build shared with
        // concurrent requests for the same movie isn't lost when the first one goes away.
        var thumbnail = await inFlightConversions.RunOnceAsync(
            $"deovr-thumb:{code}", () => BuildAsync(code, source, caches, CancellationToken.None), ct);
        return thumbnail is null ? null : DeoVrJpegCache.FromMemory($"{CacheRole}/{code}", thumbnail.Bytes, thumbnail.LastModified);
    }

    private static bool MatchesSource(CachedImage row, FileInfo source) =>
        row.SourceLength == source.Length && row.SourceLastWriteUtc == source.LastWriteTimeUtc;

    private async Task<Thumbnail?> BuildAsync(string code, FileInfo source, bool caches, CancellationToken ct)
    {
        byte[] bytes;
        try
        {
            bytes = await ImageConversionGate.RunAsync(() => ImageConverter.ConvertToJpeg(source.FullName, MaxEdge, JpegQuality), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Couldn't build the DeoVR thumbnail for {Code} from {Path}", code, source.FullName);
            return null;
        }

        var lastModified = timeProvider.GetUtcNow();
        if (caches)
        {
            lastModified = await cache.TryWriteAsync(
                code,
                bytes,
                row => (row.SourceLength, row.SourceLastWriteUtc) = (source.Length, source.LastWriteTimeUtc),
                ex => logger.LogWarning(ex, "Couldn't cache the DeoVR thumbnail for {Code}", code),
                ct) ?? lastModified;
        }
        return new Thumbnail(bytes, lastModified);
    }
}
