using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.VrMerge;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>Covers TorrentSort.razor's Done step cleanup UI:
/// the cleanup button only appears when the torrent's qBittorrent hash is known (deleting via
/// qBittorrent is the only mechanism offered — a direct filesystem delete was deliberately left
/// out, since a torrent without its own dedicated subfolder can have ContentPath == SavePath, a
/// directory shared with other torrents, making a blind recursive delete unsafe), and the preview
/// → confirm/cancel flow driving the substituted ITorrentSortService.</summary>
public class TorrentSortDoneStepTests : BunitContext
{
    private (TestDbContextFactory Factory, int TorrentDownloadId, ITorrentSortService TorrentSortService)
        SetUpServices(string? hash, string? contentPath)
    {
        var factory = TestDbContextFactory.ForComponents();
        int torrentDownloadId;
        using (var db = factory.CreateDbContext())
        {
            var movie = new Movie { Code = "ABC-123" };
            db.Movies.Add(movie);
            db.SaveChanges();

            var torrent = new TorrentDownload { MovieId = movie.Id, MovieCode = "ABC-123", Hash = hash, ContentPath = contentPath };
            db.TorrentDownloads.Add(torrent);
            db.SaveChanges();
            torrentDownloadId = torrent.Id;
        }

        var torrentSortService = Substitute.For<ITorrentSortService>();
        torrentSortService.GetJavinizerBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);
        torrentSortService.CheckCleanupAllowedAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new OperationResult(true, null));

        var pathMappingService = Substitute.For<IPathMappingService>();
        pathMappingService.TranslateAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(callInfo => callInfo.Arg<string>());

        var localLibraryClient = Substitute.For<ILocalLibraryClient>();
        var vrMergeService = Substitute.For<IVrMergeService>();
        var vrMergeJobTracker = Substitute.For<IVrMergeJobTracker>();
        var ffmpegResolver = Substitute.For<IFfmpegBinaryResolver>();
        ffmpegResolver.IsAvailable.Returns(false);

        var state = new TorrentSortWizardState(
            torrentSortService, pathMappingService, localLibraryClient, factory,
            new ConfigurationBuilder().Build(), vrMergeService, vrMergeJobTracker, ffmpegResolver);
        Services.AddSingleton(state);

        return (factory, torrentDownloadId, torrentSortService);
    }

    private async Task<IRenderedComponent<TorrentSort>> RenderAtDoneStepAsync(int torrentDownloadId)
    {
        var state = Services.GetRequiredService<TorrentSortWizardState>();
        await state.InitializeAsync(torrentDownloadId);
        state.Step = WizardStep.Done;

        var cut = Render<TorrentSort>(p => p.Add(x => x.TorrentDownloadId, torrentDownloadId));
        cut.WaitForAssertion(() => Assert.True(state.Cleanup.EligibilityChecked));
        return cut;
    }

    [Fact]
    public async Task DoneStep_HashKnown_ShowsCleanupButton()
    {
        var (factory, torrentDownloadId, _) = SetUpServices(hash: "abc123", contentPath: "/media/x");
        using var f = factory;

        var cut = await RenderAtDoneStepAsync(torrentDownloadId);

        Assert.Contains("Delete via qBittorrent", cut.Markup);
    }

    [Theory]
    [InlineData("?from=torrents", "Back to Torrents", "/activity/torrents")]
    [InlineData("", "Back to Queue", "/activity/queue")]
    [InlineData("?from=elsewhere", "Back to Queue", "/activity/queue")]
    public async Task BothBackControls_LeadWhereTheWizardWasOpenedFrom(string query, string label, string href)
    {
        var (factory, torrentDownloadId, _) = SetUpServices(hash: "abc123", contentPath: "/media/x");
        using var f = factory;
        Services.GetRequiredService<NavigationManager>().NavigateTo($"/activity/sort/{torrentDownloadId}{query}");

        var cut = await RenderAtDoneStepAsync(torrentDownloadId);

        var back = cut.FindAll("a").Where(a => a.TextContent.Trim().StartsWith("Back to", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, back.Count);
        Assert.All(back, a =>
        {
            Assert.Equal(label, a.TextContent.Trim());
            Assert.Equal(href, a.GetAttribute("href"));
        });
    }

    [Fact]
    public async Task DoneStep_CleanupNotSafe_HidesDeleteButtonAndExplainsWhy()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/media/x");
        using var f = factory;
        sortService.CheckCleanupAllowedAsync(torrentDownloadId, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(false, "No video file for ABC-123 was found in your library folder."));

        var cut = await RenderAtDoneStepAsync(torrentDownloadId);

        cut.WaitForAssertion(() => Assert.Contains("No video file for ABC-123 was found", cut.Markup));
        Assert.DoesNotContain("Delete via qBittorrent", cut.Markup);
    }

    [Fact]
    public async Task DoneStep_CleanupNotSafe_CheckAgain_OffersDeleteOnceItIs()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/media/x");
        using var f = factory;
        sortService.CheckCleanupAllowedAsync(torrentDownloadId, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(false, "Not there yet."), new OperationResult(true, null));

        var cut = await RenderAtDoneStepAsync(torrentDownloadId);
        cut.WaitForAssertion(() => Assert.Contains("Not there yet.", cut.Markup));

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Check again").Click();

        cut.WaitForAssertion(() => Assert.Contains("Delete via qBittorrent", cut.Markup));
        Assert.DoesNotContain("Not there yet.", cut.Markup);
    }

    [Fact]
    public async Task DoneStep_NoHash_HidesCleanupSection()
    {
        var (factory, torrentDownloadId, _) = SetUpServices(hash: null, contentPath: "/media/x");
        using var f = factory;

        var cut = await RenderAtDoneStepAsync(torrentDownloadId);

        Assert.DoesNotContain("Delete via qBittorrent", cut.Markup);
    }

    [Fact]
    public async Task ClickingCleanupButton_ShowsPreviewList_BeforeDeleting()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/media/x");
        using var f = factory;

        sortService.PreviewCleanupAsync(torrentDownloadId, Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupPreviewResult(true, "/media/x", ["movie.mp4", "ad.txt"], null));

        var cut = await RenderAtDoneStepAsync(torrentDownloadId);
        cut.Find("button:contains('Delete via qBittorrent')").Click();

        Assert.Contains("movie.mp4", cut.Markup);
        Assert.Contains("ad.txt", cut.Markup);
        Assert.Contains("Confirm Delete", cut.Markup);
        await sortService.DidNotReceive().CleanupSourceAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("/downloads/tv", "This will permanently delete the torrent and its 2 file(s) in /downloads/tv (as qBittorrent sees it):")]
    [InlineData(null, "This will permanently delete the torrent and its 2 file(s):")]
    public async Task CleanupPreview_NamesTheSavePath_OnlyWhenKnown(string? savePath, string expected)
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/media/x");
        using var f = factory;

        sortService.PreviewCleanupAsync(torrentDownloadId, Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupPreviewResult(true, savePath, ["X/movie.mp4", "X/ad.txt"], null));

        var cut = await RenderAtDoneStepAsync(torrentDownloadId);
        cut.Find("button:contains('Delete via qBittorrent')").Click();

        var text = System.Text.RegularExpressions.Regex.Replace(cut.Find("p:contains('permanently delete')").TextContent, @"\s+", " ").Trim();
        Assert.Equal(expected, text);
    }

    [Fact]
    public async Task ConfirmingCleanup_CallsCleanupSourceAsync_AndShowsSuccess()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/media/x");
        using var f = factory;

        sortService.PreviewCleanupAsync(torrentDownloadId, Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupPreviewResult(true, "/media/x", ["movie.mp4"], null));
        sortService.CleanupSourceAsync(torrentDownloadId, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));

        var cut = await RenderAtDoneStepAsync(torrentDownloadId);
        cut.Find("button:contains('Delete via qBittorrent')").Click();
        cut.Find("button:contains('Confirm Delete')").Click();

        Assert.Contains("Source cleaned up", cut.Markup);
        await sortService.Received(1).CleanupSourceAsync(torrentDownloadId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CancellingPreview_ReturnsToStartingButton_WithoutDeleting()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/media/x");
        using var f = factory;

        sortService.PreviewCleanupAsync(torrentDownloadId, Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupPreviewResult(true, "/media/x", ["movie.mp4"], null));

        var cut = await RenderAtDoneStepAsync(torrentDownloadId);
        cut.Find("button:contains('Delete via qBittorrent')").Click();
        cut.Find("button:contains('Cancel')").Click();

        Assert.Contains("Delete via qBittorrent", cut.Markup);
        Assert.DoesNotContain("Confirm Delete", cut.Markup);
        await sortService.DidNotReceive().CleanupSourceAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }
}
