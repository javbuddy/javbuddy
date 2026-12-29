using Bunit;
using Javbuddy.Components.Shared;
using Javbuddy.Services.Movies;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Shared;

public class MovieDeleteDownloadsWarningTests : BunitContext
{
    private readonly IMovieService movieService = Substitute.For<IMovieService>();

    public MovieDeleteDownloadsWarningTests() => Services.AddSingleton(movieService);

    private IRenderedComponent<MovieDeleteDownloadsWarning> RenderWarning(int total, int inClient, bool sortRunning = false)
    {
        movieService.CountDownloadsAsync(7, Arg.Any<CancellationToken>()).Returns(new MovieDownloadCount(total, inClient, sortRunning));
        return Render<MovieDeleteDownloadsWarning>(p => p.Add(x => x.MovieId, 7));
    }

    [Fact]
    public void NoDownloads_ShowsNothing() => Assert.Empty(RenderWarning(0, 0).Markup.Trim());

    [Fact]
    public void FinishedDownloadsOnly_DoesNotMentionQBittorrent()
    {
        var text = RenderWarning(1, 0).Find("[role=alert]").TextContent;

        Assert.Contains("Javbuddy's record of its download is deleted too, from Activity > Queue or History", text);
        Assert.DoesNotContain("qBittorrent", text);
        Assert.DoesNotContain("being sorted", text);
    }

    [Theory]
    [InlineData(1, "One torrent stays in qBittorrent, but Javbuddy no longer tracks, sorts or deletes it.")]
    [InlineData(2, "2 torrents stay in qBittorrent, but Javbuddy no longer tracks, sorts or deletes them.")]
    public void TorrentsStillInQBittorrent_SaysTheyStayThereUntracked(int inClient, string expected)
    {
        var text = RenderWarning(3, inClient).Find("[role=alert]").TextContent;

        Assert.Contains("Javbuddy's records of its 3 downloads are deleted too", text);
        Assert.Contains(expected, text);
    }

    [Fact]
    public void ARunningSort_SaysItsFilesMayStillBeMoved() =>
        Assert.Contains("it. One download is being sorted right now: its files may still be moved into the library.",
            string.Join(' ', RenderWarning(1, 1, sortRunning: true).Find("[role=alert]").TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));

    [Fact]
    public void AFailedCount_StillSaysDownloadsAreDeleted()
    {
        movieService.CountDownloadsAsync(7, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));

        var cut = Render<MovieDeleteDownloadsWarning>(p => p.Add(x => x.MovieId, 7));

        Assert.Equal("Could not check whether the movie has downloads, whose records are deleted with it: database is locked", cut.Find("[role=alert]").TextContent);
    }
}
