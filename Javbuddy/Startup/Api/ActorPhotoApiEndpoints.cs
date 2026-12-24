using System.Globalization;
using System.Text.Json;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace Javbuddy.Startup.Api;

/// <summary>The <c>/api/v1/actors/{id}</c> picture routes: the photo gallery (<c>photos</c>), its albums
/// (<c>albums</c>) and the portrait (<c>portrait</c>), through the same services as the actor's page and the shared
/// <see cref="ApiActorPhotoOperations"/> the MCP tools use. An unknown actor, or a photo or album of another actor, is
/// a 404; an album name the actor already has a 409 naming that album; a request or a file over its size limit a 413;
/// an upload refused for another reason (not an image, too many files) or a URL that can't be fetched a 422 with the
/// reason. Nothing in the media library is touched: these pictures live in
/// Javbuddy's own data and image cache.</summary>
public static class ActorPhotoApiEndpoints
{
    private const string Multipart = "multipart/form-data";
    private const string Json = "application/json";

    /// <summary>The most a JSON body of POST /photos (a URL and an album id) may hold: the route's own size limit is
    /// raised for uploaded clips, which shouldn't let a JSON body grow that far.</summary>
    public const long MaxPhotoJsonBytes = 64 * 1024;

    /// <summary>How many form fields a photo upload may have besides a full batch of files (it uses one, albumId). The
    /// form's count limit covers files and fields together.</summary>
    private const int ExtraFormFields = 10;

    public static void MapActorPhotoApiEndpoints(this RouteGroupBuilder api)
    {
        var actors = api.MapGroup("/actors/{id:int}").WithTags("Actors");
        var uploadSettings = ((IEndpointRouteBuilder)api).ServiceProvider.GetRequiredService<ImageUploadSettings>();

        actors.MapGet("/photos", GetPhotosAsync)
            .WithSummary("The actor's photo albums and photos")
            .WithDescription("Albums by name, with how many photos each holds; photos newest first, each with its album (null for none), aspect ratio, kind (still, animated or video) and links to its images.")
            .Produces<ActorGallery>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        actors.MapPost("/photos", AddPhotosAsync)
            .WithSummary("Add photos to the actor's gallery: uploaded files, or one image fetched from a URL")
            .WithDescription($"As multipart/form-data: one or more files (any field name) and an optional albumId field. Images (JPEG, PNG, WebP or GIF; animated GIFs and WebPs stay animated) are held to the upload size limit, {uploadSettings.MaxSizeMb} MB each; MP4 and WebM clips aren't; at most {uploadSettings.MaxBatchFiles} files (ImageUpload__MaxSizeMb and ImageUpload__MaxBatchFiles) and {ApiActorPhotoOperations.PhotosRequestLimit(uploadSettings) / (1024 * 1024)} MB in all a request. A request or an image over its size limit, or a request over the server's free temporary space, is a 413; too many files, or a file that isn't an image or clip, a 422. One refused file refuses them all. As JSON: url, a JPEG, PNG or WebP fetched as the portrait dialog's \"from URL\" does, and an optional albumId (a JSON body over {MaxPhotoJsonBytes / 1024} KB is a 413). Answers the photos added. Another actor's album is a 404; a URL that can't be fetched a 422 with the reason.")
            // One Accepts for both: routing matches the content type against only the last one.
            .Accepts<ActorPhotoUrlRequest>(Json, Multipart)
            .AddOpenApiOperationTransformer(MultipartBody(MultipartPhotosSchema))
            .Produces<ActorPhotosAdded>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            // A clip has no size limit of its own, so the request's is large, but not endless: the form is buffered to
            // disk whole. The form's limit is a little higher, so going over is always the request limit's 413. Far more
            // files than the batch limit stop the reading rather than being buffered first; the service refuses the few
            // over it that still fit.
            .WithMetadata(new RequestSizeLimitAttribute(ApiActorPhotoOperations.PhotosRequestLimit(uploadSettings)))
            .WithFormOptions(
                multipartBodyLengthLimit: ApiActorPhotoOperations.PhotosRequestLimit(uploadSettings) + ApiActorPhotoOperations.FormOverheadBytes,
                valueCountLimit: (int)Math.Min((long)uploadSettings.MaxBatchFiles + ExtraFormFields, int.MaxValue));

        actors.MapPatch("/photos/{photoId:int}", MovePhotoAsync)
            .WithSummary("Move a photo into one of the actor's albums, or out of any album with albumId null")
            .WithDescription("albumId is required. A photo or album of another actor is a 404.")
            .Accepts<ActorPhotoMoveRequest>(Json)
            .Produces<ActorPhotoItem>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        actors.MapDelete("/photos/{photoId:int}", DeletePhotoAsync)
            .WithSummary("Delete a photo from the actor's gallery")
            .WithDescription("Its stored files go with it. A photo of another actor is a 404.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        actors.MapPost("/albums", CreateAlbumAsync)
            .WithSummary("Add an empty photo album")
            .WithDescription("The name is at most 100 characters. A name another of the actor's albums has is a 409 whose albumId names that album.")
            .Accepts<ActorAlbumRequest>(Json)
            .Produces<ActorAlbumItem>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        actors.MapPatch("/albums/{albumId:int}", RenameAlbumAsync)
            .WithSummary("Rename a photo album")
            .WithDescription("A name another of the actor's albums has is a 409 whose albumId names that album; an album of another actor a 404.")
            .Accepts<ActorAlbumRequest>(Json)
            .Produces<ActorAlbumItem>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        actors.MapDelete("/albums/{albumId:int}", DeleteAlbumAsync)
            .WithSummary("Delete a photo album and the photos in it")
            .WithDescription("As the gallery's Delete Album does: the photos in the album are deleted with it, stored files and all; they don't move out of it first. Move any to keep with PATCH /photos/{photoId} before. An album of another actor is a 404.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        actors.MapPut("/portrait", SetPortraitAsync)
            .WithSummary("Set the actor's portrait from an uploaded file, a URL or one of their gallery photos")
            .WithDescription($"The whole image, not cropped (cropping stays in the web UI); it replaces any portrait uploaded before. As multipart/form-data: one file, a JPEG, PNG or WebP of at most {uploadSettings.MaxSizeMb} MB (ImageUpload__MaxSizeMb). As JSON: url, fetched as the portrait dialog's \"from URL\" does, or photoId, one of the actor's gallery photos (an animation or a clip gives its still). Answers the actor. A photo of another actor is a 404; a file over the size limit a 413; one that isn't a JPEG, PNG or WebP, or a URL that can't be fetched a 422 with the reason.")
            .Accepts<ActorPortraitRequest>(Json, Multipart)
            .AddOpenApiOperationTransformer(MultipartBody(MultipartPortraitSchema))
            .Produces<ActorDetail>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithMetadata(new RequestSizeLimitAttribute(PortraitRequestLimit(uploadSettings)))
            // The form's own limit (128 MB by default) would otherwise refuse a portrait a larger ImageUpload__MaxSizeMb
            // allows. A little above the request's, so going over is always the request limit's 413.
            .WithFormOptions(multipartBodyLengthLimit: PortraitRequestLimit(uploadSettings) + ApiActorPhotoOperations.FormOverheadBytes);

        actors.MapDelete("/portrait", ResetPortraitAsync)
            .WithSummary("Remove the actor's uploaded portrait")
            .WithDescription("As the portrait dialog's Revert to Library Photo: the picture from their movies' library folders or their metadata shows again. Without an uploaded portrait, nothing changes.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <summary>The most a portrait upload's request may hold: the image size limit and the form framing around it.</summary>
    public static long PortraitRequestLimit(ImageUploadSettings settings) => settings.MaxSizeBytes + ApiActorPhotoOperations.FormOverheadBytes;

    private static OpenApiSchema MultipartPhotosSchema() => new()
    {
        Type = JsonSchemaType.Object,
        Properties = new Dictionary<string, IOpenApiSchema>
        {
            ["files"] = new OpenApiSchema { Type = JsonSchemaType.Array, Items = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" } },
            ["albumId"] = new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int32" },
        },
        Required = new HashSet<string> { "files" },
    };

    private static OpenApiSchema MultipartPortraitSchema() => new()
    {
        Type = JsonSchemaType.Object,
        Properties = new Dictionary<string, IOpenApiSchema>
        {
            ["file"] = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" },
        },
        Required = new HashSet<string> { "file" },
    };

    /// <summary>Documents the multipart/form-data body as its files and fields: the route reads the form itself, so the
    /// generator only knows the JSON body's type.</summary>
    private static Func<OpenApiOperation, OpenApiOperationTransformerContext, CancellationToken, Task> MultipartBody(Func<OpenApiSchema> schema) =>
        (operation, _, _) =>
        {
            if (operation.RequestBody?.Content is { } content && content.ContainsKey(Multipart))
            {
                content[Multipart] = new OpenApiMediaType { Schema = schema() };
            }
            return Task.CompletedTask;
        };

    private static string GalleryLocation(HttpContext http, int id) => $"{http.ApiPathBase()}{ApiEndpoints.Root}/actors/{id}/photos";

    /// <summary>A JSON body as <typeparamref name="T"/>, or null when it isn't JSON. An unknown field is thrown as a
    /// binding failure, so <see cref="ApiBindingErrors"/> names it as it does for a bound body.</summary>
    private static async Task<(bool Read, T? Value)> ReadJsonAsync<T>(HttpContext http, CancellationToken ct)
    {
        if (!http.Request.HasJsonContentType())
        {
            return (false, default);
        }
        try
        {
            return (true, await http.Request.ReadFromJsonAsync<T>(ct));
        }
        catch (JsonException ex) when (ApiBindingErrors.IsUnknownField(ex))
        {
            throw new BadHttpRequestException("The body has an unknown field.", ex);
        }
        catch (JsonException)
        {
            return (false, default);
        }
    }

    private static IResult JsonTooLarge() =>
        ApiError.TooLarge($"The JSON body is too large: send a url and an optional albumId, at most {MaxPhotoJsonBytes / 1024} KB.").ToProblem();

    private static IResult NotFormOrJson() =>
        ApiError.Invalid("", "Send the image as multipart/form-data, or a JSON object.").ToProblem();

    /// <summary>The form, or the problem reading it: a 400 for a malformed form, or <paramref name="tooLarge"/> when the
    /// body is over the route's size limit.</summary>
    private static async Task<(IFormCollection? Form, IResult? Problem)> ReadFormAsync(HttpContext http, Func<IResult> tooLarge, CancellationToken ct, Func<IResult>? tooMany = null)
    {
        try
        {
            return (await http.Request.ReadFormAsync(ct), null);
        }
        catch (InvalidDataException ex) when (tooMany is not null && ex.Message.Contains("value count limit", StringComparison.OrdinalIgnoreCase))
        {
            return (null, tooMany());
        }
        catch (InvalidDataException ex)
        {
            return (null, ApiError.Invalid("", $"The form couldn't be read: {ex.Message}").ToProblem());
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return (null, tooLarge());
        }
    }

    /// <summary>Where ASP.NET buffers a form's files while reading it (its own rule: this variable, else the temp
    /// folder).</summary>
    private static string AspNetCoreTempDirectory() =>
        Environment.GetEnvironmentVariable("ASPNETCORE_TEMP") is { Length: > 0 } configured ? configured : Path.GetTempPath();

    public static Task<IResult> GetPhotosAsync(HttpContext http, int id, IActorService actors, IActorPhotoService photos, CancellationToken ct) =>
        ApiActorPhotoOperations.GetGalleryAsync(id, actors, photos, http.ApiPathBase(), ct).ToResultAsync(TypedResults.Ok);

    public static async Task<IResult> AddPhotosAsync(HttpContext http, int id, IActorService actors, IActorPhotoService photos, IActorImageCacheService images, ImageUploadSettings settings, CancellationToken ct)
    {
        IResult Created(ActorPhotosAdded added) => TypedResults.Created(GalleryLocation(http, id), added);

        if (http.Request.HasFormContentType)
        {
            var freeBytes = DiskSpaceGuard.VolumeOf(Path.GetFullPath(AspNetCoreTempDirectory())).Available;
            if (ApiActorPhotoOperations.CheckUploadSize(http.Request.ContentLength, freeBytes, settings) is { } refused)
            {
                return refused.ToProblem();
            }
            if (http.Request.ContentLength is null && http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } unknownLength)
            {
                unknownLength.MaxRequestBodySize = ApiActorPhotoOperations.UnknownLengthLimit(freeBytes, settings);
            }
            var (form, problem) = await ReadFormAsync(
                http,
                () => ApiActorPhotoOperations.UploadCutOff(http.Request.ContentLength, freeBytes, settings).ToProblem(),
                ct,
                () => ApiActorPhotoOperations.TooManyPhotos(settings).ToProblem());
            if (form is null)
            {
                return problem!;
            }
            int? albumId = null;
            var albumField = form["albumId"].ToString();
            if (!string.IsNullOrWhiteSpace(albumField))
            {
                if (!int.TryParse(albumField, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    return ApiError.Invalid("albumId", "albumId must be an album id.").ToProblem();
                }
                albumId = parsed;
            }
            var items = form.Files.Select(file => new ActorPhotoUploadItem(file.OpenReadStream, file.Length, file.FileName)).ToList();
            return await ApiActorPhotoOperations.AddPhotosAsync(id, items, albumId, actors, photos, http.ApiPathBase(), ct).ToResultAsync(Created);
        }

        if (http.Request.ContentLength > MaxPhotoJsonBytes)
        {
            return JsonTooLarge();
        }
        // A body without a length (chunked) is held to the same limit by the server while it's read.
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } sizeLimit)
        {
            sizeLimit.MaxRequestBodySize = MaxPhotoJsonBytes;
        }
        (bool Read, ActorPhotoUrlRequest? Value) json;
        try
        {
            json = await ReadJsonAsync<ActorPhotoUrlRequest>(http, ct);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return JsonTooLarge();
        }
        var (read, request) = json;
        return read && request is not null
            ? await ApiActorPhotoOperations.AddPhotoFromUrlAsync(id, request.Url, request.AlbumId, actors, photos, images, http.ApiPathBase(), ct).ToResultAsync(Created)
            : NotFormOrJson();
    }

    public static async Task<IResult> MovePhotoAsync(HttpContext http, int id, int photoId, IActorService actors, IActorPhotoService photos, CancellationToken ct)
    {
        if (await MovieWriteApiEndpoints.ReadJsonBodyAsync(http, ct) is not { } body)
        {
            return MovieWriteApiEndpoints.NotJson();
        }
        var albumId = ApiActorPhotoOperations.ReadMoveBody(body);
        return albumId.IsSuccess
            ? await ApiActorPhotoOperations.MovePhotoAsync(id, photoId, albumId.Value, actors, photos, http.ApiPathBase(), ct).ToResultAsync(TypedResults.Ok)
            : albumId.Error.ToProblem();
    }

    public static Task<IResult> DeletePhotoAsync(int id, int photoId, IActorService actors, IActorPhotoService photos, CancellationToken ct) =>
        ApiActorPhotoOperations.DeletePhotoAsync(id, photoId, actors, photos, ct).ToResultAsync(_ => TypedResults.NoContent());

    public static Task<IResult> CreateAlbumAsync(HttpContext http, int id, ActorAlbumRequest? request, IActorService actors, IActorPhotoService photos, CancellationToken ct) =>
        ApiActorPhotoOperations.CreateAlbumAsync(id, request?.Name, actors, photos, ct)
            .ToResultAsync(album => TypedResults.Created(GalleryLocation(http, id), album));

    public static Task<IResult> RenameAlbumAsync(int id, int albumId, ActorAlbumRequest? request, IActorService actors, IActorPhotoService photos, CancellationToken ct) =>
        ApiActorPhotoOperations.RenameAlbumAsync(id, albumId, request?.Name, actors, photos, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> DeleteAlbumAsync(int id, int albumId, IActorService actors, IActorPhotoService photos, CancellationToken ct) =>
        ApiActorPhotoOperations.DeleteAlbumAsync(id, albumId, actors, photos, ct).ToResultAsync(_ => TypedResults.NoContent());

    public static async Task<IResult> SetPortraitAsync(
        HttpContext http,
        int id,
        IActorService actors,
        IActorPhotoService photos,
        IActorImageCacheService images,
        ImageUploadSettings settings,
        CancellationToken ct)
    {
        if (http.Request.HasFormContentType)
        {
            // Refused before reading when the length says so; a body without one is stopped by the request limit.
            if (http.Request.ContentLength > PortraitRequestLimit(settings))
            {
                return ApiActorPhotoOperations.PortraitTooLarge(settings).ToProblem();
            }
            var (form, problem) = await ReadFormAsync(http, () => ApiActorPhotoOperations.PortraitTooLarge(settings).ToProblem(), ct);
            if (form is null)
            {
                return problem!;
            }
            if (form.Files.Count != 1)
            {
                return ApiError.Invalid("file", "Send one image file.").ToProblem();
            }
            var file = form.Files[0];
            if (file.Length > settings.MaxSizeBytes)
            {
                return ApiActorPhotoOperations.PortraitTooLarge(settings).ToProblem();
            }
            if (file.Length > Array.MaxLength)
            {
                // Only with an ImageUpload__MaxSizeMb of 2 GB or more.
                return ApiError.TooLarge("The image is too large to read.").ToProblem();
            }
            var imageBytes = new byte[file.Length];
            await using (var stream = file.OpenReadStream())
            {
                await stream.ReadExactlyAsync(imageBytes, ct);
            }
            return await ApiActorPhotoOperations.SetPortraitAsync(id, imageBytes, actors, images, settings, http.ApiPathBase(), ct).ToResultAsync(TypedResults.Ok);
        }

        var (read, request) = await ReadJsonAsync<ActorPortraitRequest>(http, ct);
        return read && request is not null
            ? await ApiActorPhotoOperations.SetPortraitAsync(id, request.Url, request.PhotoId, actors, photos, images, http.ApiPathBase(), ct).ToResultAsync(TypedResults.Ok)
            : NotFormOrJson();
    }

    public static Task<IResult> ResetPortraitAsync(HttpContext http, int id, IActorService actors, IActorImageCacheService images, CancellationToken ct) =>
        ApiActorPhotoOperations.ResetPortraitAsync(id, actors, images, http.ApiPathBase(), ct).ToResultAsync(_ => TypedResults.NoContent());
}
