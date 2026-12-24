using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Ffmpeg;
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

        var localLibraryClient = Substitute.For<ITestLocalLibrary>();
        var vrMergeService = Substitute.For<IVrMergeService>();
        var vrMergeJobTracker = Substitute.For<IVrMergeJobTracker>();
        var ffmpegResolver = Substitute.For<IFfmpegBinaryResolver>();
        ffmpegResolver.IsAvailable.Returns(false);

        var state = TestServices.TorrentSortWizardState(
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
        await sortService.DidNotReceive().CleanupSourceAsync(Arg.Any<int>(), Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("/downloads/tv", "This will permanently delete the torrent and its 2 files in /downloads/tv (as qBittorrent sees it):")]
    [InlineData(null, "This will permanently delete the torrent and its 2 files:")]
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
        sortService.CleanupSourceAsync(torrentDownloadId, Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupResult(true, null));

        var cut = await RenderAtDoneStepAsync(torrentDownloadId);
        cut.Find("button:contains('Delete via qBittorrent')").Click();
        cut.Find("button:contains('Confirm Delete')").Click();

        Assert.Contains("Source cleaned up", cut.Markup);
        await sortService.Received(1).CleanupSourceAsync(torrentDownloadId, Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>());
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
        await sortService.DidNotReceive().CleanupSourceAsync(Arg.Any<int>(), Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>());
    }

    private static TorrentCleanupWarning Warning(bool merged, long librarySize = 7L << 30) => new(
        "ABCD-123",
        [new TorrentCleanupFile("ABCD-123/ABCD-123.PART1_8K.mp4", 4L << 30), new TorrentCleanupFile("ABCD-123/ABCD-123.PART2_8K.mp4", 3L << 30)],
        "/media/vr/ABCD-123",
        [new TorrentCleanupFile("ABCD-123.mp4", librarySize)],
        merged ? new TorrentCleanupFile("ABCD-123.mp4", librarySize) : null);

    private static string Text(AngleSharp.Dom.IElement element) => System.Text.RegularExpressions.Regex.Replace(element.TextContent, @"\s+", " ").Trim();

    [Theory]
    [InlineData(true, "look like the parts of a merged video", "may be the only copy")]
    [InlineData(false, "may be the only copy", "look like the parts of a merged video")]
    public async Task CleanupWarning_ListsBothSides_AndNeedsItsOwnConfirmation(bool merged, string expected, string notExpected)
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/downloads/ABCD-123");
        using var f = factory;
        var warning = Warning(merged);
        sortService.PreviewCleanupAsync(torrentDownloadId, Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupPreviewResult(true, "/downloads", ["ABCD-123/ABCD-123.PART1_8K.mp4", "ABCD-123/ABCD-123.PART2_8K.mp4"], null, warning));
        sortService.CleanupSourceAsync(torrentDownloadId, Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>()).Returns(new TorrentCleanupResult(true));

        var cut = await RenderAtDoneStepAsync(torrentDownloadId);
        cut.Find("button:contains('Delete via qBittorrent')").Click();

        cut.WaitForAssertion(() => Assert.Contains(expected, Text(cut.Find(".cleanup-warning"))));
        var text = Text(cut.Find(".cleanup-warning"));
        Assert.DoesNotContain(notExpected, text);
        Assert.Contains("ABCD-123/ABCD-123.PART1_8K.mp4 4 GB", text);
        Assert.Contains("ABCD-123/ABCD-123.PART2_8K.mp4 3 GB", text);
        Assert.Contains("/media/vr/ABCD-123: ABCD-123.mp4 7 GB", text);
        Assert.True(cut.Find("button:contains('Confirm Delete')").HasAttribute("disabled"));

        cut.Find(".cleanup-warning input").Change(true);
        cut.WaitForAssertion(() => Assert.False(cut.Find("button:contains('Confirm Delete')").HasAttribute("disabled")));
        cut.Find("button:contains('Confirm Delete')").Click();

        cut.WaitForAssertion(() => Assert.Contains("Source cleaned up", cut.Markup));
        await sortService.Received(1).CleanupSourceAsync(torrentDownloadId, warning, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(5L << 30, "ABCD-123.mp4 (5 GB). No video in your library has its size, so it may not be sorted yet.")]
    [InlineData(0, "ABCD-123.mp4. Javbuddy can't read its size, so it can't tell whether it is in your library.")]
    public async Task CleanupWarning_NamesAMergedVideoStillInTheTorrentFolder(long size, string expected)
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/downloads/ABCD-123");
        using var f = factory;
        var warning = Warning(merged: false) with { LeftoverMerge = new TorrentCleanupFile("/downloads/ABCD-123/ABCD-123.mp4", size) };
        sortService.PreviewCleanupAsync(torrentDownloadId, Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupPreviewResult(true, "/downloads", ["x.mp4"], null, warning));

        var cut = await RenderAtDoneStepAsync(torrentDownloadId);
        cut.Find("button:contains('Delete via qBittorrent')").Click();

        cut.WaitForAssertion(() => Assert.Contains($"looks like a merged one: /downloads/ABCD-123/{expected}", Text(cut.Find(".cleanup-leftover"))));
    }

    [Fact]
    public async Task CleanupWarning_ChangedMeanwhile_ShowsTheNewOneAndAsksAgain()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/downloads/ABCD-123");
        using var f = factory;
        sortService.PreviewCleanupAsync(torrentDownloadId, Arg.Any<CancellationToken>()).Returns(
            new TorrentCleanupPreviewResult(true, "/downloads", ["x.mp4"], null, Warning(merged: true)),
            new TorrentCleanupPreviewResult(true, "/downloads", ["x.mp4"], null, Warning(merged: false, librarySize: 2L << 30)));
        sortService.CleanupSourceAsync(torrentDownloadId, Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupResult(false, "The files changed.", NeedsAcknowledgement: true));

        var cut = await RenderAtDoneStepAsync(torrentDownloadId);
        cut.Find("button:contains('Delete via qBittorrent')").Click();
        cut.WaitForElement(".cleanup-warning input").Change(true);
        cut.WaitForAssertion(() => Assert.False(cut.Find("button:contains('Confirm Delete')").HasAttribute("disabled")));
        cut.Find("button:contains('Confirm Delete')").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("The files changed.", cut.Markup);
            Assert.Contains("ABCD-123.mp4 2 GB", Text(cut.Find(".cleanup-warning")));
            Assert.False(cut.Find(".cleanup-warning input").HasAttribute("checked"));
            Assert.True(cut.Find("button:contains('Confirm Delete')").HasAttribute("disabled"));
        });
    }

    [Fact]
    public async Task CleanupWarning_CancelForgetsTheConfirmation()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/downloads/ABCD-123");
        using var f = factory;
        sortService.PreviewCleanupAsync(torrentDownloadId, Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupPreviewResult(true, "/downloads", ["x.mp4"], null, Warning(merged: true)));

        var cut = await RenderAtDoneStepAsync(torrentDownloadId);
        cut.Find("button:contains('Delete via qBittorrent')").Click();
        cut.WaitForElement(".cleanup-warning input").Change(true);
        cut.Find("button:contains('Cancel')").Click();
        cut.WaitForElement("button:contains('Delete via qBittorrent')").Click();

        cut.WaitForAssertion(() => Assert.True(cut.Find("button:contains('Confirm Delete')").HasAttribute("disabled")));
    }
}
