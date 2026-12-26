using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Trickplay;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.DeoVr;

/// <summary>Serves a movie's DeoVR timeline mosaic (see DeoVrTimeline). It's built from
/// the movie's trickplay set on first request, or ahead of time by the Image Cache task (see PregenerateAsync),
/// and kept in the disposable image cache,
/// one entry per movie stamped with the set's identity: a request for another set rebuilds it in
/// place, and the cache's TTL, size eviction and purge apply as to any cached image. With
/// ImageCache:Mode Disabled it's built on every request and not kept.</summary>
public interface IDeoVrTimelineService
{
    /// <summary>The mosaic for the movie's trickplay set with this identity, built if it isn't cached
    /// yet; null when the movie or set doesn't exist. The caller disposes the result.</summary>
    Task<StoredObject?> OpenAsync(int movieId, string identity, CancellationToken ct = default);

    /// <summary>Builds and caches the mosaic for the trickplay set of the movie's main file (the one
    /// DeoVR's video document points its timeline at) unless it's already cached and up to date.
    /// True when it's cached; false when it couldn't be built or written to the cache; null when there's nothing to cache
    /// (no file, no trickplay set for the main file, or ImageCache:Mode Disabled).</summary>
    Task<bool?> PregenerateAsync(string code, CancellationToken ct = default);
}

public sealed class DeoVrTimelineService(
    IDbContextFactory<AppDbContext> dbFactory,
    ITrickplayStore store,
    ILocalImageCache imageCache,
    IImageCacheMaintenanceService cacheMaintenance,
    InFlightImageConversions inFlightConversions,
    ILogger<DeoVrTimelineService> logger,
    TimeProvider timeProvider) : IDeoVrTimelineService
{
    private readonly DeoVrJpegCache cache = new(dbFactory, imageCache, cacheMaintenance, DeoVrTimeline.CacheRole, DeoVrTimeline.CacheVariant, timeProvider);

    /// <summary>Cached: whether it was written to the image cache (a request still serves one that wasn't).</summary>
    private sealed record Mosaic(byte[] Bytes, DateTimeOffset LastModified, bool Cached);

    public async Task<StoredObject?> OpenAsync(int movieId, string identity, CancellationToken ct = default)
    {
        if (!TrickplayIdentity.IsValid(identity)) return null;

        string? code;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            code = await db.Movies.AsNoTracking().Where(m => m.Id == movieId).Select(m => m.Code).FirstOrDefaultAsync(ct);
        }
        if (string.IsNullOrWhiteSpace(code) || await store.GetSetAsync(code, identity, ct) is not { } set) return null;

        var caches = cache.IsEnabled;
        if (caches && await cache.OpenAsync(code, row => row.SourceIdentity == identity, ct) is { } cached) return cached;

        // Built detached from this request's cancellation (see RunOnceAsync), so the build shared with
        // concurrent requests for the same set isn't lost when the first one goes away.
        var mosaic = await inFlightConversions.RunOnceAsync(
            $"deovr-timeline:{code}:{identity}", () => BuildAsync(code, set, caches, CancellationToken.None), ct);
        return mosaic is null ? null : DeoVrJpegCache.FromMemory($"{DeoVrTimeline.CacheRole}/{code}/{identity}", mosaic.Bytes, mosaic.LastModified);
    }

    public async Task<bool?> PregenerateAsync(string code, CancellationToken ct = default)
    {
        if (!cache.IsEnabled) return null;

        List<MovieFile> files;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            files = await db.MovieFiles.AsNoTracking().Where(f => f.Movie.Code == code).ToListAsync(ct);
        }
        // The same main file DeoVrService.GetVideoAsync points the timeline at.
        var primary = files.MainFirst().FirstOrDefault();
        var identity = primary is null ? null : TrickplayIdentity.For(primary.FileName, primary.DurationSeconds, primary.Width, primary.Height);
        if (identity is null || await store.GetSetAsync(code, identity, ct) is not { } set) return null;

        if (await cache.HasCurrentAsync(code, row => row.SourceIdentity == identity, ct)) return true;

        // Same key as OpenAsync, so a request arriving meanwhile shares this build.
        var mosaic = await inFlightConversions.RunOnceAsync(
            $"deovr-timeline:{code}:{identity}", () => BuildAsync(code, set, caches: true, CancellationToken.None), ct);
        return mosaic?.Cached ?? false;
    }

    private async Task<Mosaic?> BuildAsync(string code, TrickplaySet set, bool caches, CancellationToken ct)
    {
        var sheets = new List<byte[]>();
        for (var index = 0; index < DeoVrTimeline.SheetCount(set); index++)
        {
            await using var sheet = await store.OpenSheetAsync(code, set.Identity, index, ct);
            if (sheet is null) break;
            using var buffer = new MemoryStream();
            await sheet.Content.CopyToAsync(buffer, ct);
            sheets.Add(buffer.ToArray());
        }
        if (sheets.Count == 0)
        {
            logger.LogWarning("Trickplay set {Identity} for {Code} has no tile sheets to build a DeoVR timeline from", set.Identity, code);
            return null;
        }

        var bytes = await ImageConversionGate.RunAsync(() => DeoVrTimeline.Compose(set, sheets), ct);
        var written = caches
            ? await cache.TryWriteAsync(
                code,
                bytes,
                row => row.SourceIdentity = set.Identity,
                ex => logger.LogWarning(ex, "Couldn't cache the DeoVR timeline for {Code}", code),
                ct)
            : null;
        return new Mosaic(bytes, written ?? timeProvider.GetUtcNow(), written is not null);
    }
}
