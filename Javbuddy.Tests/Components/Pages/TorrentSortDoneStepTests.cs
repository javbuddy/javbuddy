using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Torrents;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>Covers TorrentSort.razor's cleanup UI once the movie is sorted:
/// the cleanup button only appears when the torrent's qBittorrent hash is known (deleting via
/// qBittorrent is the only mechanism offered — a direct filesystem delete was deliberately left
/// out, since a torrent without its own dedicated subfolder can have ContentPath == SavePath, a
/// directory shared with other torrents, making a blind recursive delete unsafe), and the preview
/// → confirm/cancel flow driving the substituted ITorrentSortService.</summary>
public class TorrentSortDoneStepTests : BunitContext
{
    private SortPageFixture page = null!;

    private (SortPageFixture Page, int TorrentDownloadId, ITorrentSortService TorrentSortService) SetUpServices(string? hash, string? contentPath)
    {
        page = new SortPageFixture(t => (t.Hash, t.ContentPath) = (hash, contentPath));
        page.SetJob(JavinizerJobStatus.Organized);
        return (page, page.TorrentId, page.SortService);
    }

    private IRenderedComponent<TorrentSort> RenderWhenSorted(string query = "")
    {
        var cut = page.Render(this, query);
        cut.WaitForAssertion(() => Assert.True(page.State.Cleanup.EligibilityChecked));
        return cut;
    }

    [Fact]
    public void Sorted_HashKnown_ShowsCleanupButton()
    {
        var (factory, torrentDownloadId, _) = SetUpServices(hash: "abc123", contentPath: "/media/x");
        using var f = factory;

        var cut = RenderWhenSorted();

        Assert.Contains("Delete download…", cut.Markup);
    }

    [Theory]
    [InlineData("?from=torrents", "Back to Torrents", "/activity/torrents")]
    [InlineData("", "Back to Queue", "/activity/queue")]
    [InlineData("?from=elsewhere", "Back to Queue", "/activity/queue")]
    public void BothBackControls_LeadWhereThePageWasOpenedFrom(string query, string label, string href)
    {
        var (factory, _, _) = SetUpServices(hash: "abc123", contentPath: "/media/x");
        using var f = factory;
        var cut = RenderWhenSorted(query);

        var back = cut.FindAll("a").Where(a => a.TextContent.Trim().StartsWith("Back to", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, back.Count);
        Assert.All(back, a =>
        {
            Assert.Equal(label, a.TextContent.Trim());
            Assert.Equal(href, a.GetAttribute("href"));
        });
    }

    [Fact]
    public void Sorted_CleanupNotSafe_HidesDeleteButtonAndExplainsWhy()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/media/x");
        using var f = factory;
        sortService.CheckCleanupAllowedAsync(torrentDownloadId, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(false, "No video file for ABC-123 was found in your library folder."));

        var cut = RenderWhenSorted();

        cut.WaitForAssertion(() => Assert.Contains("No video file for ABC-123 was found", cut.Markup));
        Assert.DoesNotContain("Delete download…", cut.Markup);
    }

    [Fact]
    public void Sorted_CleanupNotSafe_CheckAgain_OffersDeleteOnceItIs()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/media/x");
        using var f = factory;
        sortService.CheckCleanupAllowedAsync(torrentDownloadId, Arg.Any<CancellationToken>())
            .Returns(new OperationResult(false, "Not there yet."), new OperationResult(true, null));

        var cut = RenderWhenSorted();
        cut.WaitForAssertion(() => Assert.Contains("Not there yet.", cut.Markup));

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Check again").Click();

        cut.WaitForAssertion(() => Assert.Contains("Delete download…", cut.Markup));
        Assert.DoesNotContain("Not there yet.", cut.Markup);
    }

    [Fact]
    public void Sorted_NoHash_HidesCleanupSection()
    {
        var (factory, torrentDownloadId, _) = SetUpServices(hash: null, contentPath: "/media/x");
        using var f = factory;

        var cut = RenderWhenSorted();

        Assert.DoesNotContain("Delete download…", cut.Markup);
    }

    [Fact]
    public async Task ClickingCleanupButton_ShowsPreviewList_BeforeDeleting()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/media/x");
        using var f = factory;

        sortService.PreviewCleanupAsync(torrentDownloadId, Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupPreviewResult(true, "/media/x", ["movie.mp4", "ad.txt"], null));

        var cut = RenderWhenSorted();
        cut.Find("button:contains('Delete download…')").Click();

        Assert.Contains("movie.mp4", cut.Markup);
        Assert.Contains("ad.txt", cut.Markup);
        Assert.Contains("Confirm Delete", cut.Markup);
        await sortService.DidNotReceive().CleanupSourceAsync(Arg.Any<int>(), Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("/downloads/tv", "This will permanently delete the torrent and its 2 files in /downloads/tv (as qBittorrent sees it):")]
    [InlineData(null, "This will permanently delete the torrent and its 2 files:")]
    public void CleanupPreview_NamesTheSavePath_OnlyWhenKnown(string? savePath, string expected)
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/media/x");
        using var f = factory;

        sortService.PreviewCleanupAsync(torrentDownloadId, Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupPreviewResult(true, savePath, ["X/movie.mp4", "X/ad.txt"], null));

        var cut = RenderWhenSorted();
        cut.Find("button:contains('Delete download…')").Click();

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

        var cut = RenderWhenSorted();
        cut.Find("button:contains('Delete download…')").Click();
        cut.Find("button:contains('Confirm Delete')").Click();

        Assert.Contains("Download deleted", cut.Markup);
        await sortService.Received(1).CleanupSourceAsync(torrentDownloadId, Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task CancellingPreview_ReturnsToStartingButton_WithoutDeleting()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/media/x");
        using var f = factory;

        sortService.PreviewCleanupAsync(torrentDownloadId, Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupPreviewResult(true, "/media/x", ["movie.mp4"], null));

        var cut = RenderWhenSorted();
        cut.Find("button:contains('Delete download…')").Click();
        cut.Find("button:contains('Cancel')").Click();

        Assert.Contains("Delete download…", cut.Markup);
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

        var cut = RenderWhenSorted();
        cut.Find("button:contains('Delete download…')").Click();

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

        cut.WaitForAssertion(() => Assert.Contains("Download deleted", cut.Markup));
        await sortService.Received(1).CleanupSourceAsync(torrentDownloadId, warning, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(5L << 30, "ABCD-123.mp4 (5 GB). No video in your library has its size, so it may not be sorted yet.")]
    [InlineData(0, "ABCD-123.mp4. Javbuddy can't read its size, so it can't tell whether it is in your library.")]
    public void CleanupWarning_NamesAMergedVideoStillInTheTorrentFolder(long size, string expected)
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/downloads/ABCD-123");
        using var f = factory;
        var warning = Warning(merged: false) with { LeftoverMerge = new TorrentCleanupFile("/downloads/ABCD-123/ABCD-123.mp4", size) };
        sortService.PreviewCleanupAsync(torrentDownloadId, Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupPreviewResult(true, "/downloads", ["x.mp4"], null, warning));

        var cut = RenderWhenSorted();
        cut.Find("button:contains('Delete download…')").Click();

        cut.WaitForAssertion(() => Assert.Contains($"looks like a merged one: /downloads/ABCD-123/{expected}", Text(cut.Find(".cleanup-leftover"))));
    }

    [Fact]
    public void CleanupWarning_ChangedMeanwhile_ShowsTheNewOneAndAsksAgain()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/downloads/ABCD-123");
        using var f = factory;
        sortService.PreviewCleanupAsync(torrentDownloadId, Arg.Any<CancellationToken>()).Returns(
            new TorrentCleanupPreviewResult(true, "/downloads", ["x.mp4"], null, Warning(merged: true)),
            new TorrentCleanupPreviewResult(true, "/downloads", ["x.mp4"], null, Warning(merged: false, librarySize: 2L << 30)));
        sortService.CleanupSourceAsync(torrentDownloadId, Arg.Any<TorrentCleanupWarning?>(), Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupResult(false, "The files changed.", NeedsAcknowledgement: true));

        var cut = RenderWhenSorted();
        cut.Find("button:contains('Delete download…')").Click();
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
    public void CleanupWarning_CancelForgetsTheConfirmation()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices(hash: "abc123", contentPath: "/downloads/ABCD-123");
        using var f = factory;
        sortService.PreviewCleanupAsync(torrentDownloadId, Arg.Any<CancellationToken>())
            .Returns(new TorrentCleanupPreviewResult(true, "/downloads", ["x.mp4"], null, Warning(merged: true)));

        var cut = RenderWhenSorted();
        cut.Find("button:contains('Delete download…')").Click();
        cut.WaitForElement(".cleanup-warning input").Change(true);
        cut.Find("button:contains('Cancel')").Click();
        cut.WaitForElement("button:contains('Delete download…')").Click();

        cut.WaitForAssertion(() => Assert.True(cut.Find("button:contains('Confirm Delete')").HasAttribute("disabled")));
    }

    [Fact]
    public void KeptByTheQueue_SaysWhy_AndOffersTheCleanup()
    {
        var (fixture, _, _) = SetUpServices(hash: "abc123", contentPath: "/media/x");
        using var f = fixture;
        fixture.SetQueued(SortStage.Sorted, s => (s.DeleteAfterwards, s.KeptReason) = (true, "it could be the only copy."));

        var cut = RenderWhenSorted();

        Assert.Contains("The download wasn't deleted: it could be the only copy.", cut.Markup);
        Assert.Contains("Delete download…", cut.Markup);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AskedToDeleteTheDownload_SaysSoOnlyOnceItIsDeleted(bool deleted, bool offersDelete)
    {
        // One that keeps seeding is sorted, and stays in qBittorrent until its goal is reached.
        page = new SortPageFixture(t => (t.Hash, t.SeedDays, t.DeleteWhenSeeded, t.SortedAt, t.RemovedFromClientAt) =
            ("abc123", 30, !deleted, DateTime.UtcNow, deleted ? DateTime.UtcNow : null));
        using var f = page;
        page.SetJob(JavinizerJobStatus.Organized);
        page.SetQueued(SortStage.Sorted, s => s.DeleteAfterwards = true);

        var cut = page.Render(this);

        cut.WaitForAssertion(() => Assert.Equal(offersDelete, cut.Markup.Contains("Delete download…")));
        Assert.Equal(deleted, cut.Markup.Contains("The download was deleted."));
    }

    [Fact]
    public void ASortedPack_IsNamedByItsNumberOfMovies_AndLinksEachOne()
    {
        page = new SortPageFixture();
        using var f = page;
        using (var db = page.Factory.CreateDbContext())
        {
            foreach (var movie in new[] { db.Movies.Single(), new Movie { Code = "WXYZ-001" }, new Movie { Code = "SMPL-001" } })
            {
                db.TorrentDownloadMovies.Add(new TorrentDownloadMovie { TorrentDownloadId = page.TorrentId, MovieCode = movie.Code, Movie = movie, SortedAt = DateTime.UtcNow });
            }
            // Organized in javinizer-go, and Javbuddy doesn't have it: there is no page to link to.
            db.TorrentDownloadMovies.Add(new TorrentDownloadMovie { TorrentDownloadId = page.TorrentId, MovieCode = "ZZZZ-001", SortedAt = DateTime.UtcNow });
            db.SaveChanges();
        }
        // One of them was sorted before, with an earlier job.
        page.SetJob(JavinizerJobStatus.Organized,
            SortPageFixture.Result("a", new MovieViewDto { Id = "ABCD-123", Code = "abcd-123" }), SortPageFixture.Result("b", new MovieViewDto { Id = "WXYZ-001", Code = "wxyz-001" }));

        var cut = RenderWhenSorted();
        page.State.Result.Previews["b"] = new OrganizePreviewResponseDto { FullPath = "/media/jav/WXYZ-001/WXYZ-001.mp4" };
        cut.Render();

        Assert.Equal("Sort 4 movies", cut.Find("h1").TextContent);
        Assert.Equal("4 movies sorted into your library.", cut.Find(".alert-success").TextContent);
        Assert.Equal(["ABCD-123", "SMPL-001", "WXYZ-001"], cut.FindAll(".sorted-movies a").Select(a => a.TextContent));
        Assert.Equal("ZZZZ-001", Assert.Single(cut.FindAll(".sorted-movies li:not(:has(a))")).TextContent.Trim());
        Assert.Equal("/media/jav/WXYZ-001/WXYZ-001.mp4", Assert.Single(cut.FindAll(".sorted-movies code")).TextContent);
        Assert.Equal("WXYZ-001", cut.Find(".sorted-movies li:has(code) a").TextContent);
        Assert.Equal(["/movies/ABCD-123", "/movies/SMPL-001", "/movies/WXYZ-001"], cut.FindAll(".sorted-movies a").Select(a => a.GetAttribute("href")));
        Assert.DoesNotContain("Go to Movie", cut.Markup);
    }

    [Fact]
    public void ASingleMovie_KeepsItsCodeInTheHeading()
    {
        var (fixture, _, _) = SetUpServices(hash: "abc123", contentPath: "/media/x");
        using var f = fixture;

        var cut = RenderWhenSorted();

        Assert.Equal("Sort ABCD-123", cut.Find("h1").TextContent);
        Assert.Equal("/movies/ABCD-123", cut.Find("a:contains('Go to Movie')").GetAttribute("href"));
    }
}
