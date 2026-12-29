using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Javbuddy.Models;
using Javbuddy.Services.DeoVr;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Startup;

/// <summary>The /deovr routes on the real app: all of them 404 while the integration is off, including the one that
/// streams a library file. The services that would read files are substitutes that answer for anything, so a 404
/// comes from the gate and not from there being nothing to serve.</summary>
public sealed class DeoVrEndpointsTests
{
    private const string Identity = "0123456789abcdef";

    private sealed class DeoVrAppFactory : ApiAppFactory
    {
        private readonly string videoPath = Path.Combine(Path.GetTempPath(), $"javbuddy-deovr-{Guid.NewGuid():N}.mp4");

        public string VideoPath => videoPath;

        private string LinkPath => videoPath + ".link.mp4";

        public IMovieStreamService Streams { get; } = Substitute.For<IMovieStreamService>();

        public IDeoVrThumbnailService Thumbnails { get; } = Substitute.For<IDeoVrThumbnailService>();

        public IDeoVrTimelineService Timelines { get; } = Substitute.For<IDeoVrTimelineService>();

        public IMovieSubtitleService Subtitles { get; } = Substitute.For<IMovieSubtitleService>();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            File.WriteAllText(videoPath, "video");
            File.CreateSymbolicLink(LinkPath, videoPath);
            Streams.GetFilePathAsync(1, 2, Arg.Any<CancellationToken>()).Returns(videoPath);
            Streams.GetFilePathAsync(1, 3, Arg.Any<CancellationToken>()).Returns(LinkPath);
            Thumbnails.GetAsync(1, Arg.Any<CancellationToken>()).Returns(_ => new DeoVrThumbnail(Jpeg(), null));
            Timelines.OpenAsync(1, Identity, Arg.Any<CancellationToken>()).Returns(_ => Jpeg());
            Subtitles.GetWebVttAsync(1, null, 0, Arg.Any<CancellationToken>()).Returns("WEBVTT");
            builder.ConfigureTestServices(services =>
            {
                services.AddScoped(_ => Streams);
                services.AddScoped(_ => Thumbnails);
                services.AddScoped(_ => Timelines);
                services.AddScoped(_ => Subtitles);
            });
        }

        private static StoredObject Jpeg() => new("k", new MemoryStream("jpeg"u8.ToArray()), 4, DateTimeOffset.UnixEpoch, "\"e\"");

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            File.Delete(LinkPath);
            File.Delete(videoPath);
        }
    }

    private static readonly string[] Routes =
    [
        "/deovr",
        "/deovr/movies/{0}",
        "/deovr/stream/1/2/movie.mp4",
        $"/deovr/timeline/1/{Identity}/{DeoVrTimeline.FileName}",
        "/deovr/subtitles/1/0",
        "/deovr/thumb/1",
    ];

    [Fact]
    public async Task EveryRoute_WhileDisabled_Is404_AndReadsNothing()
    {
        using var app = new DeoVrAppFactory();
        using var client = app.CreateClient();

        foreach (var route in Routes)
        {
            var url = string.Format(route, 1);
            Assert.True((await client.GetAsync(url)).StatusCode == HttpStatusCode.NotFound, url);
        }
        var post = await client.PostAsync("/deovr", null);
        Assert.True(post.StatusCode == HttpStatusCode.NotFound, await post.Content.ReadAsStringAsync());
        Assert.Empty(app.Streams.ReceivedCalls());
        Assert.Empty(app.Thumbnails.ReceivedCalls());
        Assert.Empty(app.Timelines.ReceivedCalls());
        Assert.Empty(app.Subtitles.ReceivedCalls());
    }

    [Fact]
    public async Task Routes_WhenEnabled_Serve()
    {
        using var app = new DeoVrAppFactory();
        using var client = app.CreateClient();
        using (var scope = app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IDeoVrSettingsService>().SaveAsync(new DeoVrSettings { Enabled = true });
        }

        var list = await client.GetAsync("/deovr");

        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal("application/json", list.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("{", await list.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/deovr/movies/987654")).StatusCode);
        Assert.Equal("video", await client.GetStringAsync("/deovr/stream/1/2/movie.mp4"));
        Assert.Equal("jpeg", await client.GetStringAsync($"/deovr/timeline/1/{Identity}/{DeoVrTimeline.FileName}"));
        Assert.Equal("WEBVTT", await client.GetStringAsync("/deovr/subtitles/1/0"));
        Assert.Equal("jpeg", Encoding.UTF8.GetString(await client.GetByteArrayAsync("/deovr/thumb/1")));
    }

    // File 3 is a symbolic link to file 2. The player's own route has the same headers.
    [Theory]
    [InlineData("/deovr/stream/1/2/movie.mp4")]
    [InlineData("/deovr/stream/1/3/movie.mp4")]
    [InlineData("/stream/movies/1?fileId=2")]
    [InlineData("/stream/movies/1?fileId=3")]
    public async Task TheStream_IsRevalidated_AndNeverMixesRangesOfAFileRewrittenInPlace(string url)
    {
        using var app = new DeoVrAppFactory();
        using var client = app.CreateClient();
        using (var scope = app.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IDeoVrSettingsService>().SaveAsync(new DeoVrSettings { Enabled = true });
        }

        var first = await client.GetAsync(url);
        Assert.True(first.Headers.CacheControl?.NoCache);
        Assert.NotNull(first.Content.Headers.LastModified);
        var etag = Assert.IsType<EntityTagHeaderValue>(first.Headers.ETag);

        async Task<HttpResponseMessage> SendAsync(Action<HttpRequestHeaders> headers)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            headers(request.Headers);
            return await client.SendAsync(request);
        }
        Task<HttpResponseMessage> RevalidateAsync() => SendAsync(h => h.IfNoneMatch.Add(etag));
        Task<HttpResponseMessage> RangeAsync() => SendAsync(h =>
        {
            h.Range = new RangeHeaderValue(1, 2);
            h.IfRange = new RangeConditionHeaderValue(etag);
        });
        Assert.Equal(HttpStatusCode.NotModified, (await RevalidateAsync()).StatusCode);
        var range = await RangeAsync();
        Assert.Equal((HttpStatusCode.PartialContent, "id"), (range.StatusCode, await range.Content.ReadAsStringAsync()));

        await File.WriteAllTextAsync(app.VideoPath, "rewritten");

        Assert.Equal("rewritten", await (await RevalidateAsync()).Content.ReadAsStringAsync());
        // The whole new file, not two bytes of it to put next to the old ones.
        range = await RangeAsync();
        Assert.Equal((HttpStatusCode.OK, "rewritten"), (range.StatusCode, await range.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task SwitchingItOnAndOff_TakesEffectOnTheNextRequest()
    {
        const string url = "/deovr/stream/1/2/movie.mp4";
        using var app = new DeoVrAppFactory();
        using var client = app.CreateClient();
        async Task SwitchAsync(bool enabled)
        {
            using var scope = app.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IDeoVrSettingsService>().SaveAsync(new DeoVrSettings { Enabled = enabled });
        }

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
        await SwitchAsync(true);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
        await SwitchAsync(false);
        var off = await client.GetAsync(url);
        Assert.Equal((HttpStatusCode.NotFound, ""), (off.StatusCode, await off.Content.ReadAsStringAsync()));
    }
}
