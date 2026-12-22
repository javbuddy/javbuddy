using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace Javbuddy.Services.Actors;

public sealed record ActorPhotoAlbumSummary(int Id, string Name, int PhotoCount);

public sealed record ActorPhotoSummary(
    int Id,
    int? AlbumId,
    DateTime UploadedAt,
    double AspectRatio = 1.0,
    bool HasOriginal = false,
    ActorPhotoMediaKind MediaKind = ActorPhotoMediaKind.Still);

public sealed record ActorPhotoGalleryData(
    IReadOnlyList<ActorPhotoAlbumSummary> Albums,
    IReadOnlyList<ActorPhotoSummary> Photos);

public sealed record GlobalActorPhotoItem(
    int Id,
    int ActorId,
    string ActorDisplayName,
    int? AlbumId,
    string? AlbumName,
    double AspectRatio,
    DateTime UploadedAt,
    bool IsFavorite = false,
    bool HasOriginal = false,
    ActorPhotoMediaKind MediaKind = ActorPhotoMediaKind.Still);

public sealed record ActorWithPhotoCountSummary(
    int Id,
    string DisplayName,
    int PhotoCount);


/// <summary>One file of an upload batch. <see cref="FileName"/> only orders the batch and isn't stored.</summary>
public sealed record ActorPhotoUploadItem(Func<Stream> OpenStream, long Length, string FileName = "")
{
    public static implicit operator ActorPhotoUploadItem(byte[] bytes) =>
        new(() => new MemoryStream(bytes), bytes.LongLength);
}

/// <summary>What <see cref="IActorPhotoService.GetGlobalPhotosAsync(GlobalPhotoFilter, CancellationToken)"/> returns.
/// Sort is "newest" (default), "oldest" or "actor"; Search matches an actor's names or an album's name, ignoring ASCII case.</summary>
public sealed record GlobalPhotoFilter(
    int? ActorId = null,
    int? AlbumId = null,
    bool UncategorizedOnly = false,
    bool InAlbumOnly = false,
    bool FavoritesOnly = false,
    string? Search = null,
    string? Sort = null);

/// <summary>An upload's outcome: the ids of the photos it added (in album order), or why the batch was refused.</summary>
public sealed record ActorPhotoUploadResult(bool Success, string? ErrorMessage, IReadOnlyList<int> PhotoIds)
{
    public static ActorPhotoUploadResult Ok(IReadOnlyList<int> photoIds) => new(true, null, photoIds);
    public static ActorPhotoUploadResult Fail(string error) => new(false, error, []);
}

public interface IActorPhotoService
{
    Task<ActorPhotoGalleryData> GetGalleryAsync(int actorId, CancellationToken ct = default);

    /// <summary>Whether the photo is one of the actor's.</summary>
    Task<bool> OwnsPhotoAsync(int actorId, int photoId, CancellationToken ct = default);

    /// <summary>Whether the album is one of the actor's.</summary>
    Task<bool> OwnsAlbumAsync(int actorId, int albumId, CancellationToken ct = default);

    /// <summary>The actor's albums by name, as <see cref="GetGalleryAsync"/> lists them, without the photos.</summary>
    Task<IReadOnlyList<ActorPhotoAlbumSummary>> GetAlbumsAsync(int actorId, CancellationToken ct = default);

    /// <summary>Those of the actor's photos with one of these ids, newest first as in <see cref="GetGalleryAsync"/>.</summary>
    Task<IReadOnlyList<ActorPhotoSummary>> GetPhotosAsync(int actorId, IReadOnlyCollection<int> photoIds, CancellationToken ct = default);
    Task<IReadOnlyList<GlobalActorPhotoItem>> GetGlobalPhotosAsync(
        int? actorId = null,
        int? albumId = null,
        bool uncategorizedOnly = false,
        bool favoritesOnly = false,
        string? search = null,
        string? sort = null,
        CancellationToken ct = default);

    /// <summary>The Photos page's query: every filter and the sort run in SQL.</summary>
    Task<IReadOnlyList<GlobalActorPhotoItem>> GetGlobalPhotosAsync(GlobalPhotoFilter filter, CancellationToken ct = default);

    Task<IReadOnlyList<ActorWithPhotoCountSummary>> GetActorsWithPhotosAsync(CancellationToken ct = default);
    Task<int> GetTotalPhotoCountAsync(CancellationToken ct = default);
    Task<ActorPhotoUploadResult> UploadAsync(int actorId, IReadOnlyList<byte[]> images, int? albumId, CancellationToken ct = default);
    Task<ActorPhotoUploadResult> UploadAsync(int actorId, IReadOnlyList<ActorPhotoUploadItem> items, int? albumId, IProgress<int>? progress = null, CancellationToken ct = default);
    Task<(OperationResult Result, ActorPhotoAlbumSummary? Album)> CreateAlbumAsync(int actorId, string name, CancellationToken ct = default);
    Task<OperationResult> RenameAlbumAsync(int actorId, int albumId, string name, CancellationToken ct = default);
    Task<OperationResult> DeleteAlbumAsync(int actorId, int albumId, CancellationToken ct = default);
    Task<OperationResult> MovePhotoAsync(int actorId, int photoId, int? albumId, CancellationToken ct = default);
    Task<OperationResult> DeletePhotoAsync(int actorId, int photoId, CancellationToken ct = default);
    Task<byte[]?> GetPhotoBytesAsync(int actorId, int photoId, CancellationToken ct = default);
    Task<ImageServingResult> GetImageAsync(int photoId, string variant, CancellationToken ct = default);
    Task<(string? ThumbPath, string? FullPath)> GetOrCreateBothAsync(int photoId, CancellationToken ct = default);
    Task DeleteAllForActorAsync(int actorId, CancellationToken ct = default);
}

public sealed class ActorPhotoService(
    IDbContextFactory<AppDbContext> dbFactory,
    ILocalImageCache imageCache,
    IActorImageDataStore? dataStore = null,
    ImageUploadSettings? uploadSettings = null,
    IImageCacheMaintenanceService? cacheMaintenance = null,
    IFfmpegClient? ffmpeg = null) : IActorPhotoService
{
    public const string VariantOriginal = "original";

    private readonly ImageUploadSettings uploadSettings = uploadSettings ?? ImageUploadSettings.Default;

    public async Task<ActorPhotoGalleryData> GetGalleryAsync(int actorId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var albums = await AlbumsOf(db, actorId).ToListAsync(ct);
        var photos = await PhotoSummaries(db.ActorPhotos.Where(photo => photo.ActorId == actorId)).ToListAsync(ct);
        return new ActorPhotoGalleryData(albums, photos);
    }

    public async Task<bool> OwnsPhotoAsync(int actorId, int photoId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.ActorPhotos.AnyAsync(photo => photo.Id == photoId && photo.ActorId == actorId, ct);
    }

    public async Task<bool> OwnsAlbumAsync(int actorId, int albumId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.ActorAlbums.AnyAsync(album => album.Id == albumId && album.ActorId == actorId, ct);
    }

    public async Task<IReadOnlyList<ActorPhotoAlbumSummary>> GetAlbumsAsync(int actorId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await AlbumsOf(db, actorId).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ActorPhotoSummary>> GetPhotosAsync(int actorId, IReadOnlyCollection<int> photoIds, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await PhotoSummaries(db.ActorPhotos.Where(photo => photo.ActorId == actorId && photoIds.Contains(photo.Id))).ToListAsync(ct);
    }

    private static IQueryable<ActorPhotoAlbumSummary> AlbumsOf(AppDbContext db, int actorId) => db.ActorAlbums
        .AsNoTracking()
        .Where(album => album.ActorId == actorId)
        .OrderBy(album => album.Name)
        .Select(album => new ActorPhotoAlbumSummary(album.Id, album.Name, album.Photos.Count));

    private static IQueryable<ActorPhotoSummary> PhotoSummaries(IQueryable<ActorPhoto> photos) => photos
        .AsNoTracking()
        .OrderByDescending(photo => photo.UploadedAt)
        .ThenByDescending(photo => photo.Id)
        .Select(photo => new ActorPhotoSummary(photo.Id, photo.AlbumId, photo.UploadedAt, photo.AspectRatio ?? 1.0, photo.SourceStorageId != null, photo.MediaKind));

    public Task<IReadOnlyList<GlobalActorPhotoItem>> GetGlobalPhotosAsync(
        int? actorId = null,
        int? albumId = null,
        bool uncategorizedOnly = false,
        bool favoritesOnly = false,
        string? search = null,
        string? sort = null,
        CancellationToken ct = default) =>
        GetGlobalPhotosAsync(new GlobalPhotoFilter(actorId, albumId, uncategorizedOnly, FavoritesOnly: favoritesOnly, Search: search, Sort: sort), ct);

    public async Task<IReadOnlyList<GlobalActorPhotoItem>> GetGlobalPhotosAsync(GlobalPhotoFilter filter, CancellationToken ct = default)
    {
        var (actorId, albumId, uncategorizedOnly, inAlbumOnly, favoritesOnly, search, sort) = filter;
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var query = db.ActorPhotos.AsNoTracking().Include(p => p.Actor).Include(p => p.Album).AsQueryable();

        if (actorId.HasValue)
        {
            query = query.Where(p => p.ActorId == actorId.Value);
        }

        if (albumId.HasValue)
        {
            query = query.Where(p => p.AlbumId == albumId.Value);
        }
        else if (uncategorizedOnly)
        {
            query = query.Where(p => p.AlbumId == null);
        }
        else if (inAlbumOnly)
        {
            query = query.Where(p => p.AlbumId != null);
        }

        if (favoritesOnly)
        {
            query = query.Where(p => p.Actor != null && p.Actor.IsFavorite);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = SqlLike.Contains(search.Trim());
            const string esc = SqlLike.EscapeChar;
            query = query.Where(p =>
                (p.Actor != null && (
                    (p.Actor.FirstName != null && DbText.Like(p.Actor.FirstName, pattern, esc)) ||
                    (p.Actor.LastName != null && DbText.Like(p.Actor.LastName, pattern, esc)) ||
                    (p.Actor.LastName != null && p.Actor.FirstName != null && DbText.Like(p.Actor.LastName + " " + p.Actor.FirstName, pattern, esc)) ||
                    (p.Actor.FirstName != null && p.Actor.LastName != null && DbText.Like(p.Actor.FirstName + " " + p.Actor.LastName, pattern, esc)) ||
                    (p.Actor.JapaneseNameKanji != null && DbText.Like(p.Actor.JapaneseNameKanji, pattern, esc)) ||
                    (p.Actor.JapaneseNameKana != null && DbText.Like(p.Actor.JapaneseNameKana, pattern, esc)))) ||
                (p.Album != null && DbText.Like(p.Album.Name, pattern, esc)));
        }

        query = sort switch
        {
            "oldest" => query.OrderBy(p => p.UploadedAt).ThenBy(p => p.Id),
            // "actor" is newest first here and regrouped by display name below.
            _ => query.OrderByDescending(p => p.UploadedAt).ThenByDescending(p => p.Id)
        };

        var raw = await query
            .Select(p => new
            {
                p.Id,
                p.ActorId,
                FirstName = p.Actor != null ? p.Actor.FirstName : null,
                LastName = p.Actor != null ? p.Actor.LastName : null,
                PlaceholderMovieId = p.Actor != null ? p.Actor.PlaceholderMovieId : null,
                p.AlbumId,
                AlbumName = p.Album != null ? p.Album.Name : null,
                p.AspectRatio,
                p.UploadedAt,
                IsFavorite = p.Actor != null && p.Actor.IsFavorite,
                HasOriginal = p.SourceStorageId != null,
                p.MediaKind
            })
            .ToListAsync(ct);

        var items = raw
            .Select(p => new GlobalActorPhotoItem(
                p.Id,
                p.ActorId,
                ActorDisplayName.For(p.FirstName, p.LastName, p.PlaceholderMovieId),
                p.AlbumId,
                p.AlbumName,
                p.AspectRatio ?? 1.0,
                p.UploadedAt,
                p.IsFavorite,
                p.HasOriginal,
                p.MediaKind))
            .ToList();

        // The display name (a one-name actor sorts under her name, a placeholder under its label) has no SQL form.
        // OrderBy is stable, so each actor's photos stay newest first.
        return sort == "actor" ? [.. items.OrderBy(p => p.ActorDisplayName, StringComparer.OrdinalIgnoreCase)] : items;
    }

    public async Task<IReadOnlyList<ActorWithPhotoCountSummary>> GetActorsWithPhotosAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var groups = await db.ActorPhotos
            .AsNoTracking()
            .Where(p => p.Actor != null)
            .GroupBy(p => new { p.ActorId, p.Actor!.FirstName, p.Actor!.LastName, p.Actor!.PlaceholderMovieId })
            .Select(g => new
            {
                g.Key.ActorId,
                g.Key.FirstName,
                g.Key.LastName,
                g.Key.PlaceholderMovieId,
                Count = g.Count()
            })
            .ToListAsync(ct);

        return groups
            .Select(g => new ActorWithPhotoCountSummary(
                g.ActorId,
                ActorDisplayName.For(g.FirstName, g.LastName, g.PlaceholderMovieId),
                g.Count))
            .OrderBy(a => a.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<int> GetTotalPhotoCountAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.ActorPhotos.CountAsync(ct);
    }

    public Task<ActorPhotoUploadResult> UploadAsync(int actorId, IReadOnlyList<byte[]> images, int? albumId, CancellationToken ct = default)
    {
        var items = images.Select(image => new ActorPhotoUploadItem(() => new MemoryStream(image), image.LongLength)).ToList();
        return UploadAsync(actorId, items, albumId, null, ct);
    }

    public async Task<ActorPhotoUploadResult> UploadAsync(
        int actorId,
        IReadOnlyList<ActorPhotoUploadItem> items,
        int? albumId,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        if (items.Count == 0) return ActorPhotoUploadResult.Fail("Choose at least one image.");
        if (items.Count > uploadSettings.MaxBatchFiles)
            return ActorPhotoUploadResult.Fail($"You can upload at most {uploadSettings.MaxBatchFiles} photos at a time.");

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!await db.Actors.AnyAsync(actor => actor.Id == actorId, ct)) return ActorPhotoUploadResult.Fail("Actor not found.");
        if (albumId.HasValue && !await db.ActorAlbums.AnyAsync(album => album.Id == albumId && album.ActorId == actorId, ct))
        {
            return ActorPhotoUploadResult.Fail("Album not found.");
        }

        var photos = new List<ActorPhoto>(items.Count);
        try
        {
            int processed = 0;
            // Albums order by UploadedAt, so it comes from the position in the batch: reading the clock per file would
            // let a clock step during a long upload reorder the pages. One microsecond apart, the finest step Postgres
            // keeps (SQLite keeps the 100 ns tick).
            var batchStart = DateTime.UtcNow;
            foreach (var item in PhotoFileNameOrder.Sort(items, item => item.FileName))
            {
                ct.ThrowIfCancellationRequested();
                // Spooled to a temp file rather than memory: a video clip has no size limit.
                using var upload = new TempFile(".upload");
                await using (var stream = item.OpenStream())
                await using (var file = File.Create(upload.Path))
                {
                    await stream.CopyToAsync(file, ct);
                }

                photos.Add(await IngestAsync(actorId, albumId, upload.Path, batchStart.AddMicroseconds(processed), ct));
                processed++;
                progress?.Report(processed);
            }

            db.ActorPhotos.AddRange(photos);
            await db.SaveChangesAsync(ct);

            if (dataStore is not null)
            {
                foreach (var photo in photos)
                {
                    if (photo.SourceStorageId is { } sourceStorageId)
                    {
                        // The rows are saved, so the commit must finish even if the upload is cancelled now.
                        await dataStore.CommitAsync(sourceStorageId, CancellationToken.None);
                    }
                }
            }

            return ActorPhotoUploadResult.Ok([.. photos.Select(photo => photo.Id)]);
        }
        catch (Exception ex)
        {
            foreach (var photo in photos)
            {
                DeleteFile(photo.ThumbStorageId);
                DeleteFile(photo.FullStorageId);
                await DeleteSourceAsync(photo.SourceStorageId, photo.SourceExtension);
            }

            if (ex is UploadRejectedException rejected) return ActorPhotoUploadResult.Fail(rejected.Message);
            if (ct.IsCancellationRequested || ex is OperationCanceledException)
            {
                throw;
            }

            return ActorPhotoUploadResult.Fail("One or more images could not be processed.");
        }
    }

    /// <summary>Builds one upload's row: stages its original (when there's a durable store) and, for a video or
    /// when there's no store, writes the WebP variants now. A still or an animated image counts against the image
    /// size limit; a video clip doesn't. Throws <see cref="UploadRejectedException"/> with the message to show.</summary>
    private async Task<ActorPhoto> IngestAsync(int actorId, int? albumId, string uploadPath, DateTime uploadedAt, CancellationToken ct)
    {
        var length = new FileInfo(uploadPath).Length;
        var header = new byte[ActorPhotoMedia.HeaderLength];
        int headerLength;
        await using (var file = File.OpenRead(uploadPath))
        {
            headerLength = await file.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, ct);
        }

        var format = ActorPhotoMedia.DetectVideo(header.AsSpan(0, headerLength));
        byte[]? imageBytes = null;
        if (format is null)
        {
            if (length == 0 || length > uploadSettings.MaxSizeBytes)
            {
                throw new UploadRejectedException($"Each image must be no larger than {uploadSettings.MaxSizeMb} MB.");
            }

            imageBytes = await File.ReadAllBytesAsync(uploadPath, ct);
            format = ActorPhotoMedia.DetectImage(imageBytes)
                ?? throw new UploadRejectedException("One or more images could not be processed.");
            // Rejected now: with a source store the original is only converted when first shown.
            using var codec = SKCodec.Create(new MemoryStream(imageBytes));
            if (ImageConverter.ExceedsPixelLimit(codec))
            {
                throw new UploadRejectedException($"An image has too many pixels ({codec.Info.Width} × {codec.Info.Height}).");
            }
        }

        if (format.Kind != ActorPhotoMediaKind.Still && dataStore is null)
        {
            // Only the WebP variants would survive this request, so the animation would be lost.
            throw new UploadRejectedException("Animated photos and video clips can't be stored here.");
        }

        var photo = new ActorPhoto
        {
            ActorId = actorId,
            AlbumId = albumId,
            ThumbStorageId = Guid.NewGuid(),
            FullStorageId = Guid.NewGuid(),
            SourceStorageId = dataStore is null ? null : Guid.NewGuid(),
            MediaKind = format.Kind,
            UploadedAt = uploadedAt,
        };

        try
        {
            await WriteVariantsAndStageAsync(photo, format, uploadPath, imageBytes, ct);
        }
        catch
        {
            // The photo never reaches the caller's cleanup list, so what it wrote before failing (a video's poster
            // variants, a partly staged original) is removed here.
            DeleteFile(photo.ThumbStorageId);
            DeleteFile(photo.FullStorageId);
            if (photo.SourceStorageId is { } staged) dataStore?.DeleteStaged(staged);
            throw;
        }

        return photo;
    }

    private async Task WriteVariantsAndStageAsync(ActorPhoto photo, ActorPhotoMediaFormat format, string uploadPath, byte[]? imageBytes, CancellationToken ct)
    {
        // A video's poster frame comes from ffmpeg, so it's made now, while the clip is a local file, which also
        // proves the clip can be read. Images are converted lazily from the staged original, as before.
        var posterBytes = format.Kind == ActorPhotoMediaKind.Video
            ? await ExtractVideoPosterAsync(uploadPath, ct)
                ?? throw new UploadRejectedException("A video clip could not be read. Adding video clips needs ffmpeg.")
            : imageBytes!;
        photo.AspectRatio = TryExtractAspectRatioFromBytes(posterBytes, out var aspectRatio) ? aspectRatio : null;

        if (format.Kind == ActorPhotoMediaKind.Video || photo.SourceStorageId is null)
        {
            // Without a durable source store the original bytes would otherwise be lost once this request
            // completes, so the cache variants must be generated now.
            var (thumbBytes, fullBytes) = await ImageConversionGate.RunAsync(() => ImageConverter.ConvertBytesToBothWebP(
                posterBytes, qualityFull: imageCache.QualityFull, qualityThumb: imageCache.QualityThumb), ct);
            await WriteAsync(photo.ThumbStorageId, thumbBytes, ct);
            await WriteAsync(photo.FullStorageId, fullBytes, ct);
        }

        if (photo.SourceStorageId is { } sourceStorageId)
        {
            // Source bytes are kept in staging during upload, then committed to permanent storage after the
            // database transaction succeeds.
            photo.SourceExtension = format.Extension;
            await using var source = File.OpenRead(uploadPath);
            await dataStore!.StageAsync(sourceStorageId, source, format.Extension, ct);
        }
    }

    public async Task<(OperationResult Result, ActorPhotoAlbumSummary? Album)> CreateAlbumAsync(int actorId, string name, CancellationToken ct = default)
    {
        var normalized = name.Trim();
        if (string.IsNullOrWhiteSpace(normalized)) return (OperationResult.Fail("Album name is required."), null);
        if (normalized.Length > 100) return (OperationResult.Fail("Album names can be at most 100 characters."), null);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!await db.Actors.AnyAsync(actor => actor.Id == actorId, ct)) return (OperationResult.Fail("Actor not found."), null);
        if (await db.ActorAlbums.AnyAsync(album => album.ActorId == actorId && album.Name == normalized, ct))
        {
            return (OperationResult.Fail("An album with this name already exists."), null);
        }

        var album = new ActorAlbum { ActorId = actorId, Name = normalized };
        db.ActorAlbums.Add(album);
        await db.SaveChangesAsync(ct);
        return (OperationResult.Ok(), new ActorPhotoAlbumSummary(album.Id, album.Name, 0));
    }

    public async Task<OperationResult> RenameAlbumAsync(int actorId, int albumId, string name, CancellationToken ct = default)
    {
        var normalized = name.Trim();
        if (string.IsNullOrWhiteSpace(normalized)) return OperationResult.Fail("Album name is required.");
        if (normalized.Length > 100) return OperationResult.Fail("Album names can be at most 100 characters.");

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var album = await db.ActorAlbums.FirstOrDefaultAsync(candidate => candidate.Id == albumId && candidate.ActorId == actorId, ct);
        if (album is null) return OperationResult.Fail("Album not found.");
        if (await db.ActorAlbums.AnyAsync(candidate => candidate.ActorId == actorId && candidate.Id != albumId && candidate.Name == normalized, ct))
        {
            return OperationResult.Fail("An album with this name already exists.");
        }

        album.Name = normalized;
        await db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> DeleteAlbumAsync(int actorId, int albumId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var album = await db.ActorAlbums.FirstOrDefaultAsync(candidate => candidate.Id == albumId && candidate.ActorId == actorId, ct);
        if (album is null) return OperationResult.Fail("Album not found.");

        var photos = await db.ActorPhotos.Where(photo => photo.AlbumId == albumId).ToListAsync(ct);
        db.ActorPhotos.RemoveRange(photos);
        db.ActorAlbums.Remove(album);
        await db.SaveChangesAsync(ct);
        await DeleteFilesAsync(photos);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> MovePhotoAsync(int actorId, int photoId, int? albumId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var photo = await db.ActorPhotos.FirstOrDefaultAsync(candidate => candidate.Id == photoId && candidate.ActorId == actorId, ct);
        if (photo is null) return OperationResult.Fail("Photo not found.");
        if (albumId.HasValue && !await db.ActorAlbums.AnyAsync(album => album.Id == albumId && album.ActorId == actorId, ct))
        {
            return OperationResult.Fail("Album not found.");
        }

        photo.AlbumId = albumId;
        await db.SaveChangesAsync(ct);
        return OperationResult.Ok();
    }

    public async Task<OperationResult> DeletePhotoAsync(int actorId, int photoId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var photo = await db.ActorPhotos.FirstOrDefaultAsync(candidate => candidate.Id == photoId && candidate.ActorId == actorId, ct);
        if (photo is null) return OperationResult.Fail("Photo not found.");

        db.ActorPhotos.Remove(photo);
        await db.SaveChangesAsync(ct);
        await DeleteFilesAsync([photo]);
        return OperationResult.Ok();
    }

    public async Task<byte[]?> GetPhotoBytesAsync(int actorId, int photoId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var photo = await db.ActorPhotos.AsNoTracking().FirstOrDefaultAsync(candidate => candidate.Id == photoId && candidate.ActorId == actorId, ct);
        if (photo is null) return null;

        // An animated photo or a clip hands over its still: the full-size first or poster frame.
        // A GIF still also hands over its WebP: a portrait's original must be JPEG, PNG or WebP.
        if (photo.MediaKind != ActorPhotoMediaKind.Still || photo.SourceExtension == ".gif")
        {
            var (_, fullPath) = await GetOrCreateBothAsync(photoId, ct);
            return fullPath is not null ? await File.ReadAllBytesAsync(fullPath, ct) : null;
        }

        if (photo.SourceStorageId is { } sourceStorageId && dataStore is not null)
        {
            return await dataStore.ReadAsync(sourceStorageId, photo.SourceExtension, ct);
        }

        var path = imageCache.GetStoragePath(photo.FullStorageId);
        return File.Exists(path) ? await File.ReadAllBytesAsync(path, ct) : null;
    }

    public async Task<ImageServingResult> GetImageAsync(int photoId, string variant, CancellationToken ct = default)
    {
        if (variant == VariantOriginal)
        {
            // Serves the canonical uploaded bytes as-is, bypassing the WebP cache
            // entirely. Only available when a durable source store is configured and this photo
            // still has its original bytes (see ActorPhotoSummary.HasOriginal).
            if (dataStore is null) return ImageServingResult.NotFound();
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var original = await db.ActorPhotos.AsNoTracking()
                .Where(photo => photo.Id == photoId)
                .Select(photo => new { photo.SourceStorageId, photo.SourceExtension })
                .FirstOrDefaultAsync(ct);
            return original?.SourceStorageId is { } storageId && await dataStore.OpenReadAsync(storageId, original.SourceExtension, ct) is { } source
                ? ImageServingResult.Stored(source)
                : ImageServingResult.NotFound();
        }

        if (variant is not (ActorImageCacheService.VariantThumb or ActorImageCacheService.VariantFull)) return ImageServingResult.NotFound();
        var (thumb, full) = await GetOrCreateBothAsync(photoId, ct);
        return ImageServingResult.LocalFileOrNotFound(variant == ActorImageCacheService.VariantThumb ? thumb : full);
    }

    public async Task<(string? ThumbPath, string? FullPath)> GetOrCreateBothAsync(int photoId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var photo = await db.ActorPhotos.FirstOrDefaultAsync(photo => photo.Id == photoId, ct);
        if (photo is null) return (null, null);

        var thumbPath = imageCache.GetStoragePath(photo.ThumbStorageId);
        var fullPath = imageCache.GetStoragePath(photo.FullStorageId);
        var thumbExists = File.Exists(thumbPath);
        var fullExists = File.Exists(fullPath);

        var needsDbUpdate = false;

        if (thumbExists && fullExists)
        {
            if (photo.AspectRatio == null)
            {
                if (TryExtractAspectRatioFromFile(fullPath, out var ar) || TryExtractAspectRatioFromFile(thumbPath, out ar))
                {
                    photo.AspectRatio = ar;
                    needsDbUpdate = true;
                }
            }

            if (needsDbUpdate)
            {
                await db.SaveChangesAsync(ct);
            }

            return (thumbPath, fullPath);
        }

        if (photo.SourceStorageId is { } sourceStorageId && dataStore is not null)
        {
            var sourceBytes = photo.MediaKind == ActorPhotoMediaKind.Video
                ? await ReadVideoPosterAsync(sourceStorageId, photo.SourceExtension, ct)
                : await dataStore.ReadAsync(sourceStorageId, photo.SourceExtension, ct);
            if (sourceBytes is not null)
            {
                var (thumbBytes, fullBytes) = await ImageConversionGate.RunAsync(() => ImageConverter.ConvertBytesToBothWebP(
                    sourceBytes, qualityFull: imageCache.QualityFull, qualityThumb: imageCache.QualityThumb), ct);
                await WriteAsync(photo.ThumbStorageId, thumbBytes, ct);
                await WriteAsync(photo.FullStorageId, fullBytes, ct);

                if (photo.AspectRatio == null)
                {
                    if (TryExtractAspectRatioFromBytes(sourceBytes, out var ar))
                    {
                        photo.AspectRatio = ar;
                        needsDbUpdate = true;
                    }
                }

                if (needsDbUpdate)
                {
                    await db.SaveChangesAsync(ct);
                }

                return (thumbPath, fullPath);
            }
        }

        if (photo.AspectRatio == null)
        {
            if ((fullExists && TryExtractAspectRatioFromFile(fullPath, out var ar)) ||
                (thumbExists && TryExtractAspectRatioFromFile(thumbPath, out ar)))
            {
                photo.AspectRatio = ar;
                await db.SaveChangesAsync(ct);
            }
        }

        return (thumbExists ? thumbPath : null, fullExists ? fullPath : null);
    }

    public async Task DeleteAllForActorAsync(int actorId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var photos = await db.ActorPhotos.Where(photo => photo.ActorId == actorId).ToListAsync(ct);
        db.ActorPhotos.RemoveRange(photos);
        await db.SaveChangesAsync(ct);
        await DeleteFilesAsync(photos);
    }

    private async Task WriteAsync(Guid storageId, byte[] bytes, CancellationToken ct)
    {
        var path = imageCache.GetStoragePath(storageId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, bytes, ct);
        if (cacheMaintenance is not null) cacheMaintenance.ReportWritten(bytes.Length);
    }

    private async Task DeleteFilesAsync(IEnumerable<ActorPhoto> photos)
    {
        foreach (var photo in photos)
        {
            DeleteFile(photo.ThumbStorageId);
            DeleteFile(photo.FullStorageId);
            await DeleteSourceAsync(photo.SourceStorageId, photo.SourceExtension);
        }
    }

    private void DeleteFile(Guid storageId)
    {
        try
        {
            File.Delete(imageCache.GetStoragePath(storageId));
        }
        catch (IOException)
        {
            // The row is already gone; a later cache cleanup can remove a transiently locked file.
        }
    }

    /// <summary>Cleanup after the rows are gone or were never saved, so it isn't cancelled.</summary>
    private async Task DeleteSourceAsync(Guid? storageId, string? extension)
    {
        if (storageId is { } sourceStorageId && dataStore is not null)
        {
            dataStore.DeleteStaged(sourceStorageId);
            await dataStore.DeleteAsync(sourceStorageId, extension, CancellationToken.None);
        }
    }

    /// <summary>The poster frame of a stored clip: copied to a local file first, since ffmpeg reads a path and the
    /// store hands out streams. Null when the clip is gone or ffmpeg can't read it.</summary>
    private async Task<byte[]?> ReadVideoPosterAsync(Guid sourceStorageId, string? extension, CancellationToken ct)
    {
        await using var stored = await dataStore!.OpenReadAsync(sourceStorageId, extension, ct);
        if (stored is null) return null;

        using var local = new TempFile(Path.GetExtension(stored.Key));
        await using (var file = File.Create(local.Path))
        {
            await stored.Content.CopyToAsync(file, ct);
        }
        return await ExtractVideoPosterAsync(local.Path, ct);
    }

    /// <summary>The clip's first frame as full-size WebP bytes (ffmpeg applies the clip's rotation, so its
    /// aspect ratio is the one shown). Null without ffmpeg or when the clip can't be decoded.</summary>
    private async Task<byte[]?> ExtractVideoPosterAsync(string videoPath, CancellationToken ct)
    {
        if (ffmpeg is null) return null;

        using var poster = new TempFile(".webp");
        var result = await ffmpeg.ExtractFrameWebpAsync(videoPath, 0, leftEyeOnly: false, poster.Path, ct);
        return result.Success && File.Exists(poster.Path) && new FileInfo(poster.Path).Length > 0
            ? await File.ReadAllBytesAsync(poster.Path, ct)
            : null;
    }

    /// <summary>A rejected upload, with the message to show; the batch is rolled back.</summary>
    private sealed class UploadRejectedException(string message) : Exception(message);

    /// <summary>A uniquely named file under the OS temp directory, deleted on dispose.</summary>
    private sealed class TempFile(string extension) : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"javbuddy-actor-photo-{Guid.NewGuid():N}{extension}");

        public void Dispose() => BestEffortFile.TryDeleteFile(Path);
    }

    private static bool TryExtractAspectRatioFromFile(string path, out double aspectRatio)
    {
        try
        {
            using var stream = File.OpenRead(path);
            using var codec = SKCodec.Create(stream);
            if (codec is not null && codec.Info.Height > 0)
            {
                aspectRatio = Math.Round((double)codec.Info.Width / codec.Info.Height, 4);
                return true;
            }
        }
        catch (Exception ex) when (ImageConverter.IsUnreadableImage(ex))
        {
            // A missing or unreadable file has no ratio; a corrupt one just gives no codec.
        }

        aspectRatio = default;
        return false;
    }

    private static bool TryExtractAspectRatioFromBytes(byte[] bytes, out double aspectRatio)
    {
        try
        {
            using var codec = SKCodec.Create(new MemoryStream(bytes));
            if (codec is not null && codec.Info.Height > 0)
            {
                aspectRatio = Math.Round((double)codec.Info.Width / codec.Info.Height, 4);
                return true;
            }
        }
        catch (Exception ex) when (ImageConverter.IsUnreadableImage(ex))
        {
            // Corrupt bytes just give no codec.
        }

        aspectRatio = default;
        return false;
    }
}
