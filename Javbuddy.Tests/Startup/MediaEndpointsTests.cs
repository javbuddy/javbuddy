using System.Net;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Images;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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
