using System.Net;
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

        public IMovieStreamService Streams { get; } = Substitute.For<IMovieStreamService>();

        public IDeoVrThumbnailService Thumbnails { get; } = Substitute.For<IDeoVrThumbnailService>();

        public IDeoVrTimelineService Timelines { get; } = Substitute.For<IDeoVrTimelineService>();

        public IMovieSubtitleService Subtitles { get; } = Substitute.For<IMovieSubtitleService>();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            File.WriteAllText(videoPath, "video");
            Streams.GetFilePathAsync(1, 2, Arg.Any<CancellationToken>()).Returns(videoPath);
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
}
