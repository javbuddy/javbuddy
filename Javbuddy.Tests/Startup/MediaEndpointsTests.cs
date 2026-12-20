using System.Net;
using Javbuddy.Tests.TestSupport;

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
    [InlineData("/no-such-page")]
    [InlineData("/stream/movies/999999")]
    public async Task OtherMissingRoutes_StillGetTheHtmlNotFoundPage(string url)
    {
        var response = await factory.CreateClient().GetAsync(url);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
    }
}
