using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Models;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.VrMerge;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>TorrentSort.razor before the download is there: the wizard's frame while it loads, and a plain message
/// (not a frame that never fills) for a download that doesn't exist.</summary>
public class TorrentSortLoadingTests : BunitContext
{
    private readonly TestDbContextFactory factory = TestDbContextFactory.ForComponents();
    private readonly ITorrentSortService torrentSortService = Substitute.For<ITorrentSortService>();

    public TorrentSortLoadingTests()
    {
        var state = new TorrentSortWizardState(
            torrentSortService, Substitute.For<IPathMappingService>(), Substitute.For<ILocalLibraryClient>(), factory,
            new ConfigurationBuilder().Build(), Substitute.For<IVrMergeService>(), new VrMergeJobTracker(new JavbuddyMetrics()),
            Substitute.For<IFfmpegBinaryResolver>());
        Services.AddSingleton(state);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) factory.Dispose();
    }

    [Fact]
    public void UntilTheDownloadLoads_ShowsTheWizardsFrame()
    {
        int id;
        using (var db = factory.CreateDbContext())
        {
            var movie = new Movie { Code = "DEVR-041" };
            db.Movies.Add(movie);
            db.SaveChanges();
            var torrent = new TorrentDownload { MovieId = movie.Id, MovieCode = "DEVR-041", ReleaseTitle = "DEVR-041 release" };
            db.TorrentDownloads.Add(torrent);
            db.SaveChanges();
            id = torrent.Id;
        }
        var baseUrl = new TaskCompletionSource<string?>();
        torrentSortService.GetJavinizerBaseUrlAsync(Arg.Any<CancellationToken>()).Returns(baseUrl.Task);

        var cut = Render<TorrentSort>(p => p.Add(x => x.TorrentDownloadId, id));

        Assert.Equal("/activity/queue", cut.Find(".page-toolbar a").GetAttribute("href"));
        Assert.NotNull(cut.Find("[aria-busy] h1.sort-title .skeleton"));
        Assert.Equal(7, cut.FindAll("[aria-busy] .sort-steps li").Count);
        Assert.DoesNotContain("Loading…", cut.Markup);
        Assert.DoesNotContain("Download not found.", cut.Markup);

        baseUrl.SetResult(null);

        cut.WaitForAssertion(() => Assert.Contains("DEVR-041 release", cut.Markup));
        Assert.Empty(cut.FindAll("[aria-busy] h1.sort-title"));
    }

    [Fact]
    public void AnUnknownDownload_SaysSo()
    {
        torrentSortService.GetJavinizerBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);

        var cut = Render<TorrentSort>(p => p.Add(x => x.TorrentDownloadId, 999));

        cut.WaitForAssertion(() => Assert.Contains("Download not found.", cut.Markup));
        Assert.Empty(cut.FindAll(".skeleton"));
    }
}
