using System.Net;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.ClipExport;
using Javbuddy.Services.Images;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Javbuddy.Tests.Startup;

/// <summary>The media routes against the real app (in-memory TestServer): a missing image is a bare 404, not a
/// re-execution of the HTML not-found page, which would render the whole app shell for every broken thumbnail.</summary>
public sealed class MediaEndpointsTests(ApiAppFactory factory) : IClassFixture<ApiAppFactory>
{
    [Theory]
    [InlineData("/actor-photo/999999/thumb")]
    [InlineData("/actor-image/999999/thumb")]
    [InlineData("/scene-image/999999/thumb")]
    [InlineData("/highlight-image/999999/thumb")]
    [InlineData("/apex-image/999999/thumb")]
    [InlineData("/image-cache/NOPE-001/extrafanart/0/thumb")]
    [InlineData("/trickplay/999999/no-such-file/0.webp")]
    public async Task MissingImage_IsABare404_NotTheNotFoundPage(string url)
    {
        var response = await factory.CreateClient().GetAsync(url);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    [Theory]
    [InlineData("?v=639000000000000000", true)]
    [InlineData("", false)]
    // What an actor without a portrait has every time, so not one version of anything.
    [InlineData("?v=0", false)]
    public async Task ActorImage_IsKeptForGoodByTheBrowser_OnlyUnderAVersionedUrl(string query, bool keptForGood)
    {
        int actorId;
        using (var scope = factory.Services.CreateScope())
        {
            await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
            var actor = new Actor { FirstName = "Noa", LastName = Guid.NewGuid().ToString("N") };
            db.Actors.Add(actor);
            await db.SaveChangesAsync();
            actorId = actor.Id;

            using var bitmap = new SKBitmap(300, 300);
            bitmap.Erase(SKColors.LimeGreen);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            await scope.ServiceProvider.GetRequiredService<IActorImageCacheService>().SaveCustomImageAsync(actorId, png.ToArray());
        }

        var response = await factory.CreateClient().GetAsync($"/actor-image/{actorId}/thumb{query}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cacheControl = response.Headers.CacheControl!;
        Assert.Equal(keptForGood ? TimeSpan.FromDays(365) : null, cacheControl.MaxAge);
        Assert.Equal(keptForGood, cacheControl.Extensions.Any(e => e.Name == "immutable"));
        Assert.Equal(!keptForGood, cacheControl.NoCache);
    }

    [Fact]
    public async Task HighlightImage_IsServed_AndKeptForADay()
    {
        int highlightId;
        byte[] image = [1, 2, 3];
        using (var scope = factory.Services.CreateScope())
        {
            await using var db = await scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
            var highlight = new MovieHighlight { StartSeconds = 600, EndSeconds = 640, Movie = new Movie { Code = "HLIMG-001" } };
            db.MovieHighlights.Add(highlight);
            await db.SaveChangesAsync();
            highlightId = highlight.Id;
            var row = new CachedImage
            {
                Code = "HLIMG-001",
                Role = HighlightMediaService.Role,
                Index = highlightId,
                Variant = "thumb",
                StorageId = Guid.NewGuid(),
                SceneStartMs = 600_000,
                SceneEndMs = 640_000,
            };
            db.CachedImages.Add(row);
            await db.SaveChangesAsync();
            var path = scope.ServiceProvider.GetRequiredService<ILocalImageCache>().GetStoragePath(row);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, image);
        }

        var response = await factory.CreateClient().GetAsync($"/highlight-image/{highlightId}/thumb");

        await AssertImageAsync(response, "image/webp", TimeSpan.FromDays(1));
        Assert.Equal(image, await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task ExtraFanart_IsServedFromTheImageCache_AndKeptForFiveMinutes()
    {
        using var library = new TempDirectory();
        var folder = Directory.CreateDirectory(Path.Combine(library.AddMovieFolder("EXFAN-001"), "extrafanart"));
        await File.WriteAllBytesAsync(Path.Combine(folder.FullName, "fanart1.png"), TestImages.Png(300, 200));
        using var app = factory.WithWebHostBuilder(builder => builder.UseSetting("LocalLibrary:RootPaths:0", library.Path));

        var response = await app.CreateClient().GetAsync("/image-cache/EXFAN-001/extrafanart/0/thumb");

        await AssertImageAsync(response, "image/webp", TimeSpan.FromMinutes(5));
    }

    [Theory]
    [MemberData(nameof(TestImages.Unconvertible), MemberType = typeof(TestImages))]
    public async Task ALibraryImageThatCantBeConverted_IsA404_OrTheRemoteCover(byte[] image)
    {
        using var library = new TempDirectory();
        var code = $"BADIMG-{image.Length}";
        var folder = library.AddMovieFolder(code);
        await File.WriteAllBytesAsync(Path.Combine(folder, "poster.jpg"), image);
        await File.WriteAllBytesAsync(Path.Combine(folder, "fanart.jpg"), image);
        await File.WriteAllBytesAsync(Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "extrafanart")).FullName, "fanart1.png"), image);
        using var app = factory.WithWebHostBuilder(builder => builder.UseSetting("LocalLibrary:RootPaths:0", library.Path));
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
        {
            db.Movies.Add(new Movie { Code = code, Status = MovieStatus.Got, MetaCoverUrl = "https://example.com/cover.jpg" });
            await db.SaveChangesAsync();
        }
        using var client = app.CreateClient(new() { AllowAutoRedirect = false });

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/image-cache/{code}/extrafanart/0/thumb")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/image-cache/{code}/fanart/thumb")).StatusCode);
        var poster = await client.GetAsync($"/image-cache/{code}/poster/thumb");
        Assert.Equal((HttpStatusCode.Redirect, "https://example.com/cover.jpg"), (poster.StatusCode, poster.Headers.Location?.ToString()));
    }

    public static TheoryData<byte[]> UnusablePortraits
    {
        get
        {
            var data = TestImages.Unconvertible;
            // A GIF under another name: it can be converted, but not stored as a portrait's original.
            data.Add(Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7"));
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(UnusablePortraits))]
    public async Task ALibraryPortraitThatCantBeUsed_IsA404(byte[] image)
    {
        using var library = new TempDirectory();
        var code = $"BADACT-{image.Length}";
        var actors = Directory.CreateDirectory(Path.Combine(library.AddMovieFolder(code), ".actors"));
        await File.WriteAllBytesAsync(Path.Combine(actors.FullName, $"Noa {code}.jpg"), image);
        using var logs = new ListLoggerProvider();
        using var app = factory.WithWebHostBuilder(builder => builder.UseSetting("LocalLibrary:RootPaths:0", library.Path).ConfigureServices(services => services.AddSingleton<ILoggerProvider>(logs)));
        var actor = new Actor { FirstName = code, LastName = "Noa" };
        await using (var db = await app.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync())
        {
            db.MovieActors.Add(new MovieActor { Movie = new Movie { Code = code, Status = MovieStatus.Got }, Actor = actor });
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().GetAsync($"/actor-image/{actor.Id}/thumb")).StatusCode);
        // Not just missing: the file was found.
        Assert.Contains(logs.Messages, message => message.StartsWith("Can't convert the portrait of actor", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AThumbnailInPlaceOfAFullPortrait_IsNotKeptByTheBrowser()
    {
        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        await using var db = await services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync();
        var actor = new Actor { FirstName = "Noa", LastName = Guid.NewGuid().ToString("N") };
        db.Actors.Add(actor);
        await db.SaveChangesAsync();
        var (_, fullPath) = await services.GetRequiredService<IActorImageCacheService>().SaveCustomImageAsync(actor.Id, TestImages.Png(900, 900));
        // The full image is gone from the cache, and the original is damaged.
        File.Delete(fullPath!);
        var sourceId = (await db.ActorImages.FirstAsync(row => row.ActorId == actor.Id)).SourceStorageId!.Value;
        var store = services.GetRequiredService<IActorImageDataStore>();
        await store.StageAsync(sourceId, new MemoryStream([1, 2, 3, 4]), ".png");
        await store.CommitAsync(sourceId);
        var client = factory.CreateClient();

        var full = await client.GetAsync($"/actor-image/{actor.Id}/full?v=1");
        var thumb = await client.GetAsync($"/actor-image/{actor.Id}/thumb?v=1");

        Assert.Equal((HttpStatusCode.OK, true, null), (full.StatusCode, full.Headers.CacheControl!.NoCache, full.Headers.CacheControl.MaxAge));
        Assert.Equal((HttpStatusCode.OK, TimeSpan.FromDays(365)), (thumb.StatusCode, thumb.Headers.CacheControl!.MaxAge));
    }

    private sealed class ListLoggerProvider : ILoggerProvider
    {
        private readonly ListLogger<MediaEndpointsTests> logger = new();

        public IEnumerable<string> Messages => logger.Entries.Select(entry => entry.Message);

        public ILogger CreateLogger(string categoryName) => logger;

        public void Dispose() { }
    }

    private static async Task AssertImageAsync(HttpResponseMessage response, string contentType, TimeSpan maxAge)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(contentType, response.Content.Headers.ContentType?.MediaType);
        Assert.NotEmpty(await response.Content.ReadAsByteArrayAsync());
        Assert.Equal((true, maxAge), (response.Headers.CacheControl?.Private, response.Headers.CacheControl?.MaxAge));
        Assert.NotNull(response.Headers.ETag);
    }

    [Fact]
    public async Task ClipDownload_IsAnAttachment_ThatCanBeFetchedOnce()
    {
        var downloads = factory.Services.GetRequiredService<ClipExportDownloads>();
        var path = downloads.NewTempPath();
        await File.WriteAllBytesAsync(path, [4, 5, 6]);
        var url = $"/downloads/clips/{downloads.Add(path, "CLIP-001 Opening.mp4", "video/mp4")}";

        var response = await factory.CreateClient().GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("video/mp4", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("CLIP-001 Opening.mp4", response.Content.Headers.ContentDisposition?.FileNameStar);
        // No cache header to check: the address works once.
        Assert.Null(response.Headers.CacheControl);
        Assert.Equal([4, 5, 6], await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await factory.CreateClient().GetAsync(url)).StatusCode);
    }

    [Theory]
    [InlineData("/no-such-page")]
    [InlineData("/stream/movies/999999")]
    public async Task OtherMissingRoutes_StillGetTheHtmlNotFoundPage(string url)
    {
        var response = await factory.CreateClient().GetAsync(url);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
    }
}
