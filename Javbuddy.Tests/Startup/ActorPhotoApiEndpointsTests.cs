using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Images;
using Javbuddy.Startup.Api;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Javbuddy.Tests.Startup;

/// <summary>The /api/v1/actors/{id} picture routes (photos, albums, portrait) against the real app (in-memory
/// TestServer, its own database and image cache): each route's success shape, and its 400s, 404s (another actor's photo
/// or album), 409s, 413s and 422s. A URL fetch can only reach a local address here, which the downloader refuses; the success
/// path is in ApiOperationsTests. Each test seeds its own actor, since the class shares one app and database.</summary>
public sealed class ActorPhotoApiEndpointsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    private static HttpContent Body(string json) => new StringContent(json, Encoding.UTF8, "application/json");

    private static MultipartFormDataContent Form(params (string Field, string FileName, byte[] Bytes)[] files)
    {
        var form = new MultipartFormDataContent();
        foreach (var (field, fileName, bytes) in files)
        {
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            form.Add(content, field, fileName);
        }
        return form;
    }

    private async Task<Actor> SeedActorAsync(string lastName)
    {
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Pic", LastName = lastName };
        db.Add(actor);
        await db.SaveChangesAsync();
        return actor;
    }

    private async Task<T> WithServiceAsync<TService, T>(Func<TService, Task<T>> use) where TService : notnull
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await use(scope.ServiceProvider.GetRequiredService<TService>());
    }

    private Task<ActorPhotoGalleryData> GalleryAsync(int actorId) =>
        WithServiceAsync<IActorPhotoService, ActorPhotoGalleryData>(photos => photos.GetGalleryAsync(actorId));

    private async Task<int> SeedPhotoAsync(int actorId, int? albumId = null)
    {
        var result = await WithServiceAsync<IActorPhotoService, ActorPhotoUploadResult>(photos => photos.UploadAsync(actorId, [TestImages.Png()], albumId));
        Assert.True(result.Success, result.ErrorMessage);
        return Assert.Single(result.PhotoIds);
    }

    private async Task<int> SeedAlbumAsync(int actorId, string name)
    {
        var (result, album) = await WithServiceAsync<IActorPhotoService, (Javbuddy.Services.Common.OperationResult, ActorPhotoAlbumSummary?)>(photos => photos.CreateAlbumAsync(actorId, name));
        Assert.True(result.Success, result.ErrorMessage);
        return album!.Id;
    }

    // ---- GET /photos ----

    [Fact]
    public async Task GetPhotos_ListsTheAlbumsAndPhotos_WithImageLinks()
    {
        var actor = await SeedActorAsync("Galleryget");
        var albumId = await SeedAlbumAsync(actor.Id, "Set A");
        var photoId = await SeedPhotoAsync(actor.Id, albumId);

        var gallery = await (await factory.CreateApiClient().GetAsync($"/api/v1/actors/{actor.Id}/photos")).JsonAsync();

        Assert.Equal(actor.Id, gallery.GetProperty("actorId").GetInt32());
        var album = Assert.Single(gallery.GetProperty("albums").EnumerateArray());
        Assert.Equal("Set A", album.GetProperty("name").GetString());
        Assert.Equal(1, album.GetProperty("photoCount").GetInt32());
        var photo = Assert.Single(gallery.GetProperty("photos").EnumerateArray());
        Assert.Equal(photoId, photo.GetProperty("id").GetInt32());
        Assert.Equal(albumId, photo.GetProperty("albumId").GetInt32());
        Assert.Equal("still", photo.GetProperty("kind").GetString());
        Assert.Equal($"/actor-photo/{photoId}/thumb", photo.GetProperty("thumbUrl").GetString());
        Assert.Equal($"/actor-photo/{photoId}/full", photo.GetProperty("fullUrl").GetString());
        Assert.Equal(HttpStatusCode.OK, (await factory.CreateApiClient().GetAsync(photo.GetProperty("thumbUrl").GetString())).StatusCode);
    }

    [Fact]
    public async Task GetPhotos_UnknownActor_Is404()
    {
        await (await factory.CreateApiClient().GetAsync("/api/v1/actors/999999/photos")).ProblemAsync(HttpStatusCode.NotFound);
    }

    // ---- POST /photos ----

    [Fact]
    public async Task AddPhotos_Multipart_Is201_WithThePhotosAdded_IntoTheAlbum()
    {
        var actor = await SeedActorAsync("Galleryadd");
        var existing = await SeedPhotoAsync(actor.Id);
        var albumId = await SeedAlbumAsync(actor.Id, "Uploads");
        using var form = Form(("files", "a.png", TestImages.Png()), ("files", "b.png", TestImages.Png(6, 6)));
        form.Add(new StringContent(albumId.ToString(System.Globalization.CultureInfo.InvariantCulture)), "albumId");

        var response = await factory.CreateApiClient().PostAsync($"/api/v1/actors/{actor.Id}/photos", form);

        var added = (await response.JsonAsync(HttpStatusCode.Created)).GetProperty("photos").EnumerateArray().ToList();
        Assert.Equal($"/api/v1/actors/{actor.Id}/photos", response.Headers.Location?.OriginalString);
        Assert.Equal(2, added.Count);
        Assert.All(added, p => Assert.Equal(albumId, p.GetProperty("albumId").GetInt32()));
        Assert.DoesNotContain(existing, added.Select(p => p.GetProperty("id").GetInt32()));
        Assert.Equal(3, (await GalleryAsync(actor.Id)).Photos.Count);
    }

    [Fact]
    public async Task AddPhotos_NotAnImage_Is422_AndAddsNothing()
    {
        var actor = await SeedActorAsync("Galleryjunk");
        using var form = Form(("files", "a.png", TestImages.Png()), ("files", "junk.png", Encoding.UTF8.GetBytes("not an image")));

        await (await factory.CreateApiClient().PostAsync($"/api/v1/actors/{actor.Id}/photos", form)).ProblemAsync(HttpStatusCode.UnprocessableEntity);

        Assert.Empty((await GalleryAsync(actor.Id)).Photos);
    }

    [Fact]
    public async Task AddPhotos_OverTheSizeLimit_Is413_AndAddsNothing()
    {
        var actor = await SeedActorAsync("Gallerybig");
        var tooBig = new byte[ImageUploadSettings.Default.MaxSizeBytes + 1];
        using var form = Form(("files", "fine.png", TestImages.Png()), ("files", "big.png", tooBig));

        var problem = await (await factory.CreateApiClient().PostAsync($"/api/v1/actors/{actor.Id}/photos", form)).ProblemAsync(HttpStatusCode.RequestEntityTooLarge);

        Assert.Contains($"{ImageUploadSettings.Default.MaxSizeMb} MB", problem.GetProperty("detail").GetString());
        Assert.Empty((await GalleryAsync(actor.Id)).Photos);
    }

    [Fact]
    public async Task AddPhotos_AnEmptyFile_Is422()
    {
        var actor = await SeedActorAsync("Galleryempty");
        using var form = Form(("files", "empty.png", []));

        await (await factory.CreateApiClient().PostAsync($"/api/v1/actors/{actor.Id}/photos", form)).ProblemAsync(HttpStatusCode.UnprocessableEntity);
    }

    // API-6 (#293): the upload used to have no request limit at all, though the form is buffered to disk whole.
    [Fact]
    public void AddPhotos_HasAFiniteRequestLimit_BelowTheFormsOwn()
    {
        var endpoint = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText == "/api/v1/actors/{id:int}/photos"
                && e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("POST") == true);

        var requestLimit = endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize;
        var formLimit = endpoint.Metadata.GetMetadata<IFormOptionsMetadata>()?.MultipartBodyLengthLimit;

        Assert.Equal(ApiActorPhotoOperations.PhotosRequestLimit(ImageUploadSettings.Default), requestLimit);
        Assert.True(formLimit > requestLimit, $"form limit {formLimit}, request limit {requestLimit}");
    }

    [Fact]
    public async Task AddPhotos_AFullBatchIntoAnAlbumFits_AndMoreFilesAre422_AddingNothing()
    {
        const int max = 3;
        using var smallBatches = factory.WithWebHostBuilder(builder => builder.UseSetting("ImageUpload:MaxBatchFiles", $"{max}"));
        var client = smallBatches.CreateApiClient();
        var actor = await SeedActorAsync("Gallerybatch");
        var albumId = await SeedAlbumAsync(actor.Id, "Batch");
        var url = $"/api/v1/actors/{actor.Id}/photos";
        MultipartFormDataContent Batch(int count)
        {
            var form = Form([.. Enumerable.Range(0, count).Select(i => ("files", $"{i}.png", TestImages.Png()))]);
            form.Add(new StringContent(albumId.ToString(System.Globalization.CultureInfo.InvariantCulture)), "albumId");
            return form;
        }

        // One over is refused by the service, many over already while the form is read.
        foreach (var count in new[] { max + 1, max + 50 })
        {
            using var tooMany = Batch(count);
            var problem = await (await client.PostAsync(url, tooMany)).ProblemAsync(HttpStatusCode.UnprocessableEntity);
            Assert.Equal($"You can upload at most {max} photos at a time.", problem.GetProperty("detail").GetString());
        }
        Assert.Empty((await GalleryAsync(actor.Id)).Photos);

        using var full = Batch(max);
        var added = await (await client.PostAsync(url, full)).JsonAsync(HttpStatusCode.Created);
        Assert.Equal(max, added.GetProperty("photos").GetArrayLength());
    }

    [Fact]
    public async Task AddPhotos_NoFile_Is400_AndABadAlbumIdIs400()
    {
        var actor = await SeedActorAsync("Gallerynofile");
        using var empty = new MultipartFormDataContent { { new StringContent("x"), "note" } };
        await (await factory.CreateApiClient().PostAsync($"/api/v1/actors/{actor.Id}/photos", empty)).ProblemAsync(HttpStatusCode.BadRequest);

        using var badAlbum = Form(("files", "a.png", TestImages.Png()));
        badAlbum.Add(new StringContent("one"), "albumId");
        await (await factory.CreateApiClient().PostAsync($"/api/v1/actors/{actor.Id}/photos", badAlbum)).ProblemAsync(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("Noboundary", "multipart/form-data", "--x\r\n")]
    [InlineData("Cutoff", "multipart/form-data; boundary=x", "--x\r\nContent-Disposition: form-data; name=\"files\"; filename=\"a.png\"\r\n\r\ncut off")]
    [InlineData("Cutoffboundary", "multipart/form-data; boundary=x", "--x\r\nContent-Disposition: form-data; name=\"files\"; filename=\"a.png\"\r\n\r\ncut off\r\n--x-")]
    public async Task AddPhotos_AMalformedForm_Is400_AndAddsNothing(string kind, string contentType, string body)
    {
        var actor = await SeedActorAsync($"Gallery{kind}");
        using var content = new ByteArrayContent(Encoding.ASCII.GetBytes(body));
        content.Headers.TryAddWithoutValidation("Content-Type", contentType);

        var problem = await (await factory.CreateApiClient().PostAsync($"/api/v1/actors/{actor.Id}/photos", content)).ProblemAsync(HttpStatusCode.BadRequest);

        Assert.StartsWith("The form couldn't be read", problem.GetProperty("errors").GetProperty("")[0].GetString(), StringComparison.Ordinal);
        Assert.Empty((await GalleryAsync(actor.Id)).Photos);
    }

    private static MultipartFormDataContent WithText(MultipartFormDataContent form, params (string Field, string Value)[] fields)
    {
        foreach (var (field, value) in fields)
        {
            form.Add(new StringContent(value), field);
        }
        return form;
    }

    // Each used to be ignored, and the photos landed outside the album.
    [Fact]
    public async Task AddPhotos_WithAPartItWouldNotUse_Is400_NamingAll_AndAddsNothing()
    {
        var actor = await SeedActorAsync("Galleryunknown");
        var albumId = $"{await SeedAlbumAsync(actor.Id, "Meant")}";
        var url = $"/api/v1/actors/{actor.Id}/photos";
        async Task<List<string>> RefusedAsync(MultipartFormDataContent form)
        {
            using (form)
            {
                var problem = await (await factory.CreateApiClient().PostAsync(url, form)).ProblemAsync(HttpStatusCode.BadRequest);
                return [.. problem.GetProperty("errors").EnumerateObject().Select(e => e.Name).Order(StringComparer.Ordinal)];
            }
        }

        // The field comes after the files, the second of them large enough to be buffered on disk.
        var misspelled = Form(("files", "a.png", TestImages.Png()), ("files", "b.png", new byte[200_000]));
        Assert.Equal(["AlbumID ", "album_id"], await RefusedAsync(WithText(misspelled, ("album_id", albumId), ("AlbumID ", albumId))));
        Assert.Equal(["albumId"], await RefusedAsync(Form(("files", "a.png", TestImages.Png()), ("albumId", "album.txt", Encoding.UTF8.GetBytes(albumId)))));
        Assert.Equal(["Files"], await RefusedAsync(WithText(Form(("photo", "a.png", TestImages.Png())), ("Files", "b.png"))));
        // A name can be as long as a part's headers may be; the answer doesn't repeat all of it.
        Assert.Equal([$"{new string('n', 100)}…"], await RefusedAsync(WithText(Form(("files", "a.png", TestImages.Png())), (new string('n', 10_000), "1"))));

        var gallery = await GalleryAsync(actor.Id);
        Assert.Empty(gallery.Photos);
        Assert.Single(gallery.Albums);
    }

    [Fact]
    public async Task AddPhotos_TakesFieldNamesInAnyCase_FilesUnderAnyName_AndAnEmptyFileInput()
    {
        var actor = await SeedActorAsync("Galleryanyname");
        var albumId = await SeedAlbumAsync(actor.Id, "Any name");
        using var form = WithText(Form(("photo", "a.png", TestImages.Png()), ("files[]", "b.png", TestImages.Png(6, 6))), ("ALBUMID", $"{albumId}"), ("files", ""));

        var added = await (await factory.CreateApiClient().PostAsync($"/api/v1/actors/{actor.Id}/photos", form)).JsonAsync(HttpStatusCode.Created);

        Assert.Equal([albumId, albumId], added.GetProperty("photos").EnumerateArray().Select(p => p.GetProperty("albumId").GetInt32()));
    }

    [Fact]
    public async Task AddPhotos_IntoAnotherActorsAlbum_Is404_AndUnknownActorIs404()
    {
        var actor = await SeedActorAsync("Galleryown");
        var other = await SeedActorAsync("Galleryother");
        var othersAlbum = await SeedAlbumAsync(other.Id, "Theirs");
        using var form = Form(("files", "a.png", TestImages.Png()));
        form.Add(new StringContent(othersAlbum.ToString(System.Globalization.CultureInfo.InvariantCulture)), "albumId");

        await (await factory.CreateApiClient().PostAsync($"/api/v1/actors/{actor.Id}/photos", form)).ProblemAsync(HttpStatusCode.NotFound);
        Assert.Empty((await GalleryAsync(actor.Id)).Photos);

        using var unknown = Form(("files", "a.png", TestImages.Png()));
        await (await factory.CreateApiClient().PostAsync("/api/v1/actors/999999/photos", unknown)).ProblemAsync(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("""{"url":"http://127.0.0.1/photo.png"}""", HttpStatusCode.UnprocessableEntity)]
    [InlineData("""{"url":"ftp://example.com/photo.png"}""", HttpStatusCode.UnprocessableEntity)]
    [InlineData("""{"url":"  "}""", HttpStatusCode.BadRequest)]
    [InlineData("{}", HttpStatusCode.BadRequest)]
    [InlineData("not json", HttpStatusCode.BadRequest)]
    public async Task AddPhotos_FromAUrlItCantFetch_Is422_AndNoUrlIs400(string json, HttpStatusCode status)
    {
        var actor = await SeedActorAsync($"Galleryurl{Guid.NewGuid():N}");

        var problem = await (await factory.CreateApiClient().PostAsync($"/api/v1/actors/{actor.Id}/photos", Body(json))).ProblemAsync(status);

        if (json.Contains("127.0.0.1", StringComparison.Ordinal))
        {
            Assert.Equal(RemoteImageDownloadMessages.BlockedAddress, problem.GetProperty("detail").GetString());
        }
        Assert.Empty((await GalleryAsync(actor.Id)).Photos);
    }

    // API-8 (#625): each answered "send the image as multipart/form-data, or a JSON object", naming no field.
    [Theory]
    [InlineData("photos", "POST", """{"url":5}""", "url", "url has a value of the wrong type.")]
    [InlineData("photos", "POST", """{"url":"http://127.0.0.1/a.png","albumId":"x"}""", "albumId", "albumId has a value of the wrong type.")]
    [InlineData("photos", "POST", """{"url":""", "", "The body isn't valid JSON.")]
    [InlineData("portrait", "PUT", """{"photoId":"x"}""", "photoId", "photoId has a value of the wrong type.")]
    [InlineData("portrait", "PUT", "not json", "", "The body isn't valid JSON.")]
    public async Task AWrongJsonBody_Is400_SayingWhatIsWrong(string route, string method, string json, string field, string message)
    {
        var actor = await SeedActorAsync($"Badjson{Guid.NewGuid():N}");
        using var request = new HttpRequestMessage(new HttpMethod(method), $"/api/v1/actors/{actor.Id}/{route}") { Content = Body(json) };

        var problem = await (await factory.CreateApiClient().SendAsync(request)).ProblemAsync(HttpStatusCode.BadRequest);

        Assert.Equal(message, problem.GetProperty("errors").GetProperty(field)[0].GetString());
    }

    // ---- PATCH /photos/{photoId} ----

    [Fact]
    public async Task MovePhoto_IntoAnAlbum_ThenOutWithNull()
    {
        var actor = await SeedActorAsync("Gallerymove");
        var albumId = await SeedAlbumAsync(actor.Id, "Move here");
        var photoId = await SeedPhotoAsync(actor.Id);

        var moved = await (await factory.CreateApiClient().PatchAsync($"/api/v1/actors/{actor.Id}/photos/{photoId}", Body($$"""{"albumId":{{albumId}}}"""))).JsonAsync();
        Assert.Equal(albumId, moved.GetProperty("albumId").GetInt32());

        var out_ = await (await factory.CreateApiClient().PatchAsync($"/api/v1/actors/{actor.Id}/photos/{photoId}", Body("""{"albumId":null}"""))).JsonAsync();
        Assert.Equal(JsonValueKind.Null, out_.GetProperty("albumId").ValueKind);
        Assert.Null(Assert.Single((await GalleryAsync(actor.Id)).Photos).AlbumId);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"albumId":"x"}""")]
    [InlineData("""{"albumId":null,"other":1}""")]
    [InlineData("[]")]
    public async Task MovePhoto_WithoutAlbumId_OrAnUnknownField_Is400(string json)
    {
        var actor = await SeedActorAsync($"Gallerymovebad{Guid.NewGuid():N}");
        var albumId = await SeedAlbumAsync(actor.Id, "Kept");
        var photoId = await SeedPhotoAsync(actor.Id, albumId);

        await (await factory.CreateApiClient().PatchAsync($"/api/v1/actors/{actor.Id}/photos/{photoId}", Body(json))).ProblemAsync(HttpStatusCode.BadRequest);

        Assert.Equal(albumId, Assert.Single((await GalleryAsync(actor.Id)).Photos).AlbumId);
    }

    [Fact]
    public async Task MovePhoto_AnotherActorsPhotoOrAlbum_Is404()
    {
        var actor = await SeedActorAsync("Gallerymoveown");
        var other = await SeedActorAsync("Gallerymoveother");
        var photoId = await SeedPhotoAsync(actor.Id);
        var othersPhoto = await SeedPhotoAsync(other.Id);
        var othersAlbum = await SeedAlbumAsync(other.Id, "Theirs");

        await (await factory.CreateApiClient().PatchAsync($"/api/v1/actors/{actor.Id}/photos/{othersPhoto}", Body("""{"albumId":null}"""))).ProblemAsync(HttpStatusCode.NotFound);
        await (await factory.CreateApiClient().PatchAsync($"/api/v1/actors/{actor.Id}/photos/{photoId}", Body($$"""{"albumId":{{othersAlbum}}}"""))).ProblemAsync(HttpStatusCode.NotFound);
    }

    // ---- DELETE /photos/{photoId} ----

    [Fact]
    public async Task DeletePhoto_Is204_AndAnotherActorsPhotoIs404()
    {
        var actor = await SeedActorAsync("Gallerydel");
        var other = await SeedActorAsync("Gallerydelother");
        var photoId = await SeedPhotoAsync(actor.Id);
        var othersPhoto = await SeedPhotoAsync(other.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await factory.CreateApiClient().DeleteAsync($"/api/v1/actors/{actor.Id}/photos/{photoId}")).StatusCode);
        await (await factory.CreateApiClient().DeleteAsync($"/api/v1/actors/{actor.Id}/photos/{othersPhoto}")).ProblemAsync(HttpStatusCode.NotFound);

        Assert.Empty((await GalleryAsync(actor.Id)).Photos);
        Assert.Single((await GalleryAsync(other.Id)).Photos);
    }

    // ---- albums ----

    [Fact]
    public async Task CreateAlbum_Is201_ADuplicateNameIs409NamingIt_AndABadNameIs400()
    {
        var actor = await SeedActorAsync("Galleryalbum");

        var album = await (await factory.CreateApiClient().PostAsync($"/api/v1/actors/{actor.Id}/albums", Body("""{"name":" Beach "}"""))).JsonAsync(HttpStatusCode.Created);
        Assert.Equal("Beach", album.GetProperty("name").GetString());
        Assert.Equal(0, album.GetProperty("photoCount").GetInt32());

        var conflict = await (await factory.CreateApiClient().PostAsync($"/api/v1/actors/{actor.Id}/albums", Body("""{"name":"Beach"}"""))).ProblemAsync(HttpStatusCode.Conflict);
        Assert.Equal(album.GetProperty("id").GetInt32(), conflict.GetProperty("albumId").GetInt32());
        var otherCasing = await (await factory.CreateApiClient().PostAsync($"/api/v1/actors/{actor.Id}/albums", Body("""{"name":"beach"}"""))).ProblemAsync(HttpStatusCode.Conflict);
        Assert.Equal(album.GetProperty("id").GetInt32(), otherCasing.GetProperty("albumId").GetInt32());

        await (await factory.CreateApiClient().PostAsync($"/api/v1/actors/{actor.Id}/albums", Body("{}"))).ProblemAsync(HttpStatusCode.BadRequest);
        await (await factory.CreateApiClient().PostAsync($"/api/v1/actors/{actor.Id}/albums", Body($$"""{"name":"{{new string('x', 101)}}"}"""))).ProblemAsync(HttpStatusCode.BadRequest);
        await (await factory.CreateApiClient().PostAsync("/api/v1/actors/999999/albums", Body("""{"name":"Beach"}"""))).ProblemAsync(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task RenameAlbum_AnswersTheAlbum_KeepsItsCount_AndAnotherActorsAlbumIs404()
    {
        var actor = await SeedActorAsync("Galleryrename");
        var other = await SeedActorAsync("Galleryrenameother");
        var albumId = await SeedAlbumAsync(actor.Id, "Old");
        var takenId = await SeedAlbumAsync(actor.Id, "Taken");
        await SeedPhotoAsync(actor.Id, albumId);
        var othersAlbum = await SeedAlbumAsync(other.Id, "Theirs");

        var renamed = await (await factory.CreateApiClient().PatchAsync($"/api/v1/actors/{actor.Id}/albums/{albumId}", Body("""{"name":"New"}"""))).JsonAsync();
        Assert.Equal("New", renamed.GetProperty("name").GetString());
        Assert.Equal(1, renamed.GetProperty("photoCount").GetInt32());

        var conflict = await (await factory.CreateApiClient().PatchAsync($"/api/v1/actors/{actor.Id}/albums/{albumId}", Body("""{"name":"TAKEN"}"""))).ProblemAsync(HttpStatusCode.Conflict);
        Assert.Equal(takenId, conflict.GetProperty("albumId").GetInt32());
        var recased = await (await factory.CreateApiClient().PatchAsync($"/api/v1/actors/{actor.Id}/albums/{albumId}", Body("""{"name":"NEW"}"""))).JsonAsync();
        Assert.Equal("NEW", recased.GetProperty("name").GetString());
        await (await factory.CreateApiClient().PatchAsync($"/api/v1/actors/{actor.Id}/albums/{othersAlbum}", Body("""{"name":"Mine"}"""))).ProblemAsync(HttpStatusCode.NotFound);
        Assert.Equal("Theirs", Assert.Single((await GalleryAsync(other.Id)).Albums).Name);
    }

    [Fact]
    public async Task DeleteAlbum_Is204_AndDeletesThePhotosInIt()
    {
        var actor = await SeedActorAsync("Galleryalbumdel");
        var albumId = await SeedAlbumAsync(actor.Id, "Gone");
        await SeedPhotoAsync(actor.Id, albumId);
        var kept = await SeedPhotoAsync(actor.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await factory.CreateApiClient().DeleteAsync($"/api/v1/actors/{actor.Id}/albums/{albumId}")).StatusCode);

        var gallery = await GalleryAsync(actor.Id);
        Assert.Empty(gallery.Albums);
        Assert.Equal(kept, Assert.Single(gallery.Photos).Id);
        await (await factory.CreateApiClient().DeleteAsync($"/api/v1/actors/{actor.Id}/albums/{albumId}")).ProblemAsync(HttpStatusCode.NotFound);
    }

    // ---- portrait ----

    private Task<bool> HasCustomPortraitAsync(int actorId) =>
        WithServiceAsync<IActorImageCacheService, bool>(images => images.HasCustomImageAsync(actorId));

    [Fact]
    public async Task SetPortrait_FromAFile_AnswersTheActorWithItsImage_ThenDeleteRemovesIt()
    {
        var actor = await SeedActorAsync("Portraitfile");
        using var form = Form(("file", "p.png", TestImages.Png()));
        var client = factory.CreateApiClient();

        var detail = await (await client.PutAsync($"/api/v1/actors/{actor.Id}/portrait", form)).JsonAsync();

        Assert.Equal($"/actor-image/{actor.Id}/thumb", detail.GetProperty("imageUrl").GetString());
        Assert.True(detail.GetProperty("hasUploadedPortrait").GetBoolean());
        Assert.True(await HasCustomPortraitAsync(actor.Id));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/actor-image/{actor.Id}/thumb")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/actors/{actor.Id}/portrait")).StatusCode);
        Assert.False(await HasCustomPortraitAsync(actor.Id));
        Assert.False((await (await client.GetAsync($"/api/v1/actors/{actor.Id}")).JsonAsync()).GetProperty("hasUploadedPortrait").GetBoolean());
        // Without an uploaded portrait it's still a 204.
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/v1/actors/{actor.Id}/portrait")).StatusCode);
    }

    [Fact]
    public async Task SetPortrait_FromAGalleryPhoto_AndAnotherActorsPhotoIs404()
    {
        var actor = await SeedActorAsync("Portraitphoto");
        var other = await SeedActorAsync("Portraitphotoother");
        var photoId = await SeedPhotoAsync(actor.Id);
        var othersPhoto = await SeedPhotoAsync(other.Id);

        await (await factory.CreateApiClient().PutAsync($"/api/v1/actors/{actor.Id}/portrait", Body($$"""{"photoId":{{othersPhoto}}}"""))).ProblemAsync(HttpStatusCode.NotFound);
        Assert.False(await HasCustomPortraitAsync(actor.Id));

        await (await factory.CreateApiClient().PutAsync($"/api/v1/actors/{actor.Id}/portrait", Body($$"""{"photoId":{{photoId}}}"""))).JsonAsync();
        Assert.True(await HasCustomPortraitAsync(actor.Id));
    }

    [Fact]
    public async Task SetPortrait_WithATextField_Is400_NamingIt_AndSetsNothing()
    {
        var actor = await SeedActorAsync("Portraitunknown");
        using var form = WithText(Form(("file", "p.png", TestImages.Png())), ("photoId", "1"));

        var problem = await (await factory.CreateApiClient().PutAsync($"/api/v1/actors/{actor.Id}/portrait", form)).ProblemAsync(HttpStatusCode.BadRequest);

        Assert.Equal("Unknown field. The only field is file.", problem.GetProperty("errors").GetProperty("photoId")[0].GetString());
        Assert.False(await HasCustomPortraitAsync(actor.Id));
    }

    [Fact]
    public async Task SetPortrait_NotAnImage_Is422_AndTooBig_Is413()
    {
        var actor = await SeedActorAsync("Portraitbad");

        using var junk = Form(("file", "p.png", Encoding.UTF8.GetBytes("not an image")));
        await (await factory.CreateApiClient().PutAsync($"/api/v1/actors/{actor.Id}/portrait", junk)).ProblemAsync(HttpStatusCode.UnprocessableEntity);

        using var gif = Form(("file", "p.gif", Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7")));
        await (await factory.CreateApiClient().PutAsync($"/api/v1/actors/{actor.Id}/portrait", gif)).ProblemAsync(HttpStatusCode.UnprocessableEntity);

        using var big = Form(("file", "p.png", new byte[ImageUploadSettings.Default.MaxSizeBytes + 1]));
        var problem = await (await factory.CreateApiClient().PutAsync($"/api/v1/actors/{actor.Id}/portrait", big)).ProblemAsync(HttpStatusCode.RequestEntityTooLarge);
        Assert.Contains($"{ImageUploadSettings.Default.MaxSizeMb} MB", problem.GetProperty("detail").GetString());

        Assert.False(await HasCustomPortraitAsync(actor.Id));
    }

    [Fact]
    public async Task SetPortrait_ARequestOverItsLimit_Is413_WithoutReadingTheForm()
    {
        var actor = await SeedActorAsync("Portraithuge");
        var limit = ActorPhotoApiEndpoints.PortraitRequestLimit(ImageUploadSettings.Default);

        using var huge = Form(("file", "p.png", new byte[limit + 1]));
        var problem = await (await factory.CreateApiClient().PutAsync($"/api/v1/actors/{actor.Id}/portrait", huge)).ProblemAsync(HttpStatusCode.RequestEntityTooLarge);

        Assert.Contains($"{ImageUploadSettings.Default.MaxSizeMb} MB", problem.GetProperty("detail").GetString());
        Assert.False(await HasCustomPortraitAsync(actor.Id));
    }

    [Fact]
    public void SetPortrait_TheFormLimitIsAboveTheRequestLimit_SoALargerConfiguredSizeStillFits()
    {
        var endpoint = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Single(e => e.RoutePattern.RawText?.EndsWith("/portrait", StringComparison.Ordinal) == true
                && e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods.Contains("PUT") == true);

        var requestLimit = endpoint.Metadata.GetMetadata<IRequestSizeLimitMetadata>()?.MaxRequestBodySize;
        var formLimit = endpoint.Metadata.GetMetadata<IFormOptionsMetadata>()?.MultipartBodyLengthLimit;

        Assert.Equal(ActorPhotoApiEndpoints.PortraitRequestLimit(ImageUploadSettings.Default), requestLimit);
        Assert.True(formLimit > requestLimit, $"form limit {formLimit}, request limit {requestLimit}");
    }

    [Fact]
    public async Task AddPhotos_AJsonBodyOverItsLimit_Is413_AndAddsNothing()
    {
        var actor = await SeedActorAsync("Photojsonhuge");
        var padding = new string(' ', (int)ActorPhotoApiEndpoints.MaxPhotoJsonBytes);
        var json = "{\"url\":\"https://example.com/p.png\"" + padding + "}";

        var problem = await (await factory.CreateApiClient().PostAsync($"/api/v1/actors/{actor.Id}/photos", Body(json))).ProblemAsync(HttpStatusCode.RequestEntityTooLarge);

        Assert.Contains("too large", problem.GetProperty("detail").GetString());
        var gallery = await (await factory.CreateApiClient().GetAsync($"/api/v1/actors/{actor.Id}/photos")).JsonAsync();
        Assert.Equal(0, gallery.GetProperty("photos").GetArrayLength());
    }

    [Theory]
    [InlineData("{}", HttpStatusCode.BadRequest)]
    [InlineData("""{"url":"https://example.com/p.png","photoId":1}""", HttpStatusCode.BadRequest)]
    [InlineData("""{"url":"http://localhost/p.png"}""", HttpStatusCode.UnprocessableEntity)]
    public async Task SetPortrait_NeedsExactlyOneOfUrlAndPhotoId_AndAnUnreachableUrlIs422(string json, HttpStatusCode status)
    {
        var actor = await SeedActorAsync($"Portraitjson{Guid.NewGuid():N}");

        await (await factory.CreateApiClient().PutAsync($"/api/v1/actors/{actor.Id}/portrait", Body(json))).ProblemAsync(status);

        Assert.False(await HasCustomPortraitAsync(actor.Id));
    }

    [Fact]
    public async Task Portrait_UnknownActor_Is404()
    {
        using var form = Form(("file", "p.png", TestImages.Png()));
        await (await factory.CreateApiClient().PutAsync("/api/v1/actors/999999/portrait", form)).ProblemAsync(HttpStatusCode.NotFound);
        await (await factory.CreateApiClient().DeleteAsync("/api/v1/actors/999999/portrait")).ProblemAsync(HttpStatusCode.NotFound);
    }
}
