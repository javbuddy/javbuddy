using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Trickplay;
using Microsoft.Net.Http.Headers;

namespace Javbuddy.Startup;

/// <summary>The image, video-stream, trickplay and scene/highlight media endpoints.</summary>
public static class MediaEndpoints
{
    public static void MapMediaEndpoints(this WebApplication app)
    {
        // The image routes answer a missing image with a bare 404, not the HTML not-found page: an <img> can't show
        // that page, and re-executing it renders the whole app shell (layout, nav menu and its queries) for every
        // missing thumbnail, poster or clip screenshot still being generated.
        var images = app.MapGroup("").WithMetadata(new SkipStatusCodePages());

        // Serves a movie's poster/fanart out of the local WebP image cache (converted, opaquely stored; see
        // ILocalImageCacheService), converting on demand on a cache miss. Without a local file, a cover the user
        // cropped comes from the object store (see IMovieCoverCropCache). A poster with no local file on a
        // Missing movie is cropped locally from the remote cover instead of serving the raw (often
        // uncropped) remote image; see IRemotePosterCropService. The same crop applies to a code that isn't
        // tracked yet, using its r18.dev preview cover (see MovieDetail.razor's preview branch); that
        // "movie" is code-shaped, not a Movie row, so RemotePosterCropService's Code-keyed cache works for it
        // unchanged. Anything else with no local file falls back to a 302 to the movie's remote metadata
        // image, so every consumer can point at this one URL shape.
        images.MapGet("/image-cache/{code}/{role}/{variant}", async (
            HttpContext http, string code, string role, string variant,
            IImageServingService imageServingService, ILocalImageCache imageCache, CancellationToken ct) =>
        {
            var result = await imageServingService.GetPosterOrFanartAsync(code, role, variant, ct);
            return result.Kind switch
            {
                ImageServingResultKind.LocalFile => ImageFile(http, result.FilePath!, imageCache.IsCachedFile(result.FilePath!) ? "private, max-age=300" : null),
                ImageServingResultKind.Stored => StoredImage(http, result.Object!, "private, max-age=300"),
                ImageServingResultKind.Redirect => RedirectToRemoteImage(http, result.RedirectUrl!),
                _ => Results.NotFound(),
            };
        });

        // Streams a movie's main local video file for the player, so playback doesn't need
        // Jellyfin. With ?fileId= it streams one of the movie's other versions. Range requests (206) let the
        // browser seek without downloading the whole file. The path is only ever the one
        // IMovieStreamService resolves inside a library root, never one from the request.
        // VideoFile's headers don't reach the videos a page holds in memory, so the players add the file's version
        // to the URL (MovieStreamService.PlayerUrl); it isn't read here.
        app.MapGet("/stream/movies/{movieId:int}", async (HttpContext http, int movieId, int? fileId, IMovieStreamService streamService, CancellationToken ct) =>
        {
            var path = fileId is { } id
                ? await streamService.GetFilePathAsync(movieId, id, ct)
                : await streamService.GetMainFilePathAsync(movieId, ct);
            return VideoFile(http, path);
        });

        // A sidecar subtitle beside the movie's video file (or its ?fileId= version), as WebVTT for a
        // <track>. It is named by its index among the file's siblings, never by a path from the request.
        app.MapGet("/subtitles/movies/{movieId:int}/{index:int}", async (int movieId, int index, int? fileId, IMovieSubtitleService subtitles, CancellationToken ct) =>
        {
            var vtt = await subtitles.GetWebVttAsync(movieId, fileId, index, ct);
            return vtt is null ? Results.NotFound() : Results.Text(vtt, "text/vtt", System.Text.Encoding.UTF8);
        });

        // One sheet of a movie's locally generated trickplay. The identity names one exact
        // video file, so a sheet never changes under its URL.
        images.MapGet("/trickplay/{movieId:int}/{identity}/{index:int}.webp", async (
            HttpContext http, int movieId, string identity, int index, ITrickplayService trickplay, CancellationToken ct) =>
        {
            var tile = await trickplay.OpenTileAsync(movieId, identity, index, ct);
            return tile is null ? Results.NotFound() : StoredImage(http, tile, "private, max-age=86400");
        });

        // A scene's generated screenshot ("thumb") or hover preview video ("preview").
        // 404 while it's missing or stale; that request also queues its (re)generation.
        images.MapGet("/scene-image/{sceneId:int}/{variant}", (
            HttpContext http, int sceneId, string variant, ISceneMediaService sceneMedia, CancellationToken ct) =>
            ClipImageAsync(http, sceneMedia.GetFilePathAsync(sceneId, variant, ct)));

        // A highlight's generated screenshot or hover preview; same contract as /scene-image.
        images.MapGet("/highlight-image/{highlightId:int}/{variant}", (
            HttpContext http, int highlightId, string variant, IHighlightMediaService highlightMedia, CancellationToken ct) =>
            ClipImageAsync(http, highlightMedia.GetFilePathAsync(highlightId, variant, ct)));

        // An apex's generated screenshot or hover preview; same contract as /highlight-image.
        images.MapGet("/apex-image/{apexId:int}/{variant}", (
            HttpContext http, int apexId, string variant, IApexMediaService apexMedia, CancellationToken ct) =>
            ClipImageAsync(http, apexMedia.GetFilePathAsync(apexId, variant, ct)));

        // Serves one image from a movie's local "extrafanart" subfolder out of the local WebP image
        // cache, by natural-sort index (not filename — see CachedImage.Index). No remote fallback here:
        // extrafanart has no equivalent remote-metadata field.
        images.MapGet("/image-cache/{code}/extrafanart/{index}/{variant}", async (
            HttpContext http, string code, int index, string variant, ILocalImageCacheService imageCacheService, ILocalImageCache imageCache, CancellationToken ct) =>
        {
            var path = await imageCacheService.GetOrCreateAsync(code, LocalImageCacheService.RoleExtraFanart, index, variant, ct);
            return path is null ? Results.NotFound() : ImageFile(http, path, imageCache.IsCachedFile(path) ? "private, max-age=300" : null);
        });

        // Serves an actor's image out of the local WebP actor image cache (see IActorImageCacheService),
        // converting/caching on demand on a cache miss (from local .actors/ or remote ThumbnailUrl fallback).
        // Returns 404 if no image is available, letting the UI fall back to the initials avatar — never
        // redirects to external domains or leaks client network traffic.
        // Uses "no-cache" so browsers revalidate with ETag / Last-Modified on every view — ensuring
        // newly uploaded or cropped custom portraits reflect immediately without hard reloads.
        // A URL with "?v=" names one version of the portrait (the time its cache rows were last written, see
        // ActorCardModel.ImageVersion): a changed portrait gets another URL, so the browser may keep that one for good.
        // Not "?v=0", which an actor without a portrait has every time (ActorPortraitInfo.ImageVersion).
        images.MapGet("/actor-image/{actorId:int}/{variant}", async (
            HttpContext http, int actorId, string variant, IActorImageCacheService imageCacheService, ILocalImageCache imageCache, CancellationToken ct) =>
        {
            var result = await imageCacheService.GetOrCreateAsync(actorId, variant, ct);
            var versioned = http.Request.Query["v"].ToString() is not ("" or "0")
                && result is { Kind: ImageServingResultKind.LocalFile, IsStandIn: false, FilePath: { } path } && imageCache.IsCachedFile(path);
            return ServeImage(http, result, versioned ? "private, max-age=31536000, immutable" : "no-cache");
        });

        images.MapGet("/actor-photo/{photoId:int}/{variant}", async (
            HttpContext http, int photoId, string variant, IActorPhotoService actorPhotoService, CancellationToken ct) =>
        {
            var result = await actorPhotoService.GetImageAsync(photoId, variant, ct);
            return ServeImage(http, result, "private, max-age=300");
        });
    }

    /// <summary>A movie's video file, or a 404 when there is none. Its URL stays the same when the file is rewritten in place
    /// (B-frame repair, chapter writing). "no-cache" makes the player revalidate instead of replaying cached byte ranges of
    /// the old file (choppy or unplayable video); the file's ETag (also Last-Modified) lets it tell old from new.</summary>
    internal static IResult VideoFile(HttpContext http, string? path)
    {
        var info = path is null ? null : MovieStreamService.FileOnDisk(path);
        if (info is not { Exists: true }) return Results.NotFound();

        http.Response.Headers.CacheControl = "no-cache";
        return Results.File(
            path!,
            MovieStreamService.ContentType(path!),
            lastModified: info.LastWriteTimeUtc,
            entityTag: new EntityTagHeaderValue($"\"{MovieStreamService.FileVersion(info)}\""),
            enableRangeProcessing: true);
    }

    // Every image endpoint above serves bytes straight out of the on-disk WebP cache, and those bytes
    // only change when their source does. Without an explicit Cache-Control the browser revalidates
    // each one every time it re-appears — and the Movies grid re-mounts the same cards constantly as
    // its virtualized window slides, so that showed up as thumbnails visibly re-loading while
    // scrolling even though nothing about them had changed. A short max-age keeps a whole scrolling
    // session in the browser's own cache; the ETag/Last-Modified taken from the file make the eventual
    // revalidation a 304 rather than a re-download, so a refreshed poster still shows up promptly.
    private static IResult ImageFile(HttpContext http, string path, string? cacheControl = null)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return Results.NotFound();

        http.RequestServices.GetRequiredService<ILocalImageCache>().MarkServed(info, http.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime);
        if (!string.IsNullOrWhiteSpace(cacheControl)) http.Response.Headers.CacheControl = cacheControl;
        // Range requests for the hover preview video: Safari won't play one without.
        return Results.File(
            path,
            ImageContentType(path),
            lastModified: info.LastWriteTimeUtc,
            entityTag: new EntityTagHeaderValue($"\"{info.LastWriteTimeUtc.Ticks:x}-{info.Length:x}\""),
            enableRangeProcessing: true);
    }

    // A clip's generated file, or a 404 while there is none.
    private static async Task<IResult> ClipImageAsync(HttpContext http, Task<string?> filePath) =>
        await filePath is { } path ? ImageFile(http, path, "private, max-age=86400") : Results.NotFound();

    // The same for an image in a durable object store: streamed, with the store's
    // Last-Modified/ETag. The result disposes the stream once it's sent.
    private static IResult StoredImage(HttpContext http, StoredObject stored, string? cacheControl = null)
    {
        if (!string.IsNullOrWhiteSpace(cacheControl)) http.Response.Headers.CacheControl = cacheControl;
        // Range requests for the same reason as ImageFile: an actor gallery clip or animated image served as
        // its original must seek, and Safari won't play a video without them.
        return Results.Stream(
            stored.Content,
            ImageContentType(stored.Key),
            lastModified: stored.LastModified,
            entityTag: new EntityTagHeaderValue(stored.ETag),
            enableRangeProcessing: stored.Content.CanSeek);
    }

    // Kept as long as a cached image is: without a Cache-Control the browser doesn't keep a redirect at all, so every
    // card of a movie with only a remote cover asked for it again each time it re-appeared.
    private static IResult RedirectToRemoteImage(HttpContext http, string url)
    {
        http.Response.Headers.CacheControl = "private, max-age=300";
        return Results.Redirect(url);
    }

    private static IResult ServeImage(HttpContext http, ImageServingResult result, string? cacheControl) => result.Kind switch
    {
        ImageServingResultKind.LocalFile => ImageFile(http, result.FilePath!, cacheControl),
        ImageServingResultKind.Stored => StoredImage(http, result.Object!, cacheControl),
        _ => Results.NotFound(),
    };

    private static string ImageContentType(string pathOrKey) => Path.GetExtension(pathOrKey).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".jfif" => "image/jpeg",
        ".png" => "image/png",
        ".webp" => "image/webp",
        ".gif" => "image/gif",
        ".webm" => "video/webm",
        ".mp4" => "video/mp4",
        _ => "application/octet-stream",
    };
}
