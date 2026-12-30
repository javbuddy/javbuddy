using Bunit;
using Javbuddy.Components.Pages.TorrentSortSections;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortWizard;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages.TorrentSortSections;

public sealed class SortFilesSectionTests : BunitContext
{
    private readonly SortPageFixture page = new();

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) page.Dispose();
    }

    private static FileInfoDto Video(string name, long size, string? code = "ABCD-123") =>
        new() { Name = name, Path = $"/dl/{name}", Size = size, Matched = code is not null, MovieId = code };

    /// <summary>Opens /dl with these files, without looking anything up.</summary>
    private async Task<IRenderedComponent<SortFilesSection>> RenderAsync(params FileInfoDto[] files)
    {
        page.SortService.ScanAsync(Arg.Any<int>(), "/dl", Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(new TorrentScanResult(true, [.. files.Where(f => !f.IsDir)], null));
        page.SortService.BrowseAsync("/dl", Arg.Any<CancellationToken>())
            .Returns(new JavinizerBrowseResult(true, new BrowseResponseDto { CurrentPath = "/dl", ParentPath = "/", Items = [.. files] }, null));
        await page.State.Result.LoadDefaultsAsync(new TorrentDownload());
        page.State.Files.SetDownloadPath("/dl", mapped: false);
        await page.State.Files.OpenDownloadAsync(lookUpWhenClear: false);
        return Render();
    }

    private IRenderedComponent<SortFilesSection> Render()
    {
        SortPageFixture.AllowFileBrowser(this);
        var cut = Render<SortFilesSection>(p => p.Add(x => x.Files, page.State.Files).Add(x => x.Session, page.State.Session).Add(x => x.Result, page.State.Result));
        page.State.OnChange += () => cut.InvokeAsync(() => cut.Render());
        return cut;
    }

    private static string? Check(IRenderedComponent<SortFilesSection> cut, string label) =>
        cut.Find($"[role=checkbox][aria-label='{label}']").GetAttribute("aria-checked");

    [Theory]
    [InlineData(DestinationAccessProblem.NotAllowed, true)]
    [InlineData(DestinationAccessProblem.Denied, false)]
    public async Task FolderJavinizerMayNotOpen_IsNamed_AndCanOnlyBeAllowedWhenNotDenied(DestinationAccessProblem problem, bool hasButton)
    {
        page.SortService.ScanAsync(default, default!, default, default).ReturnsForAnyArgs(new TorrentScanResult(false, null, "403",
            new DestinationAccessIssue(new DestinationAccessPath(DestinationAccessPathKind.DownloadFolder, "", "/downloads"), problem)));
        page.SortService.AllowScanFolderAsync("/downloads", Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        page.State.Files.SetDownloadPath("/downloads/x", mapped: false);
        await page.State.Files.OpenDownloadAsync(lookUpWhenClear: true);

        var cut = Render();

        Assert.Equal("/downloads", cut.Find(".sort-scan-access code").TextContent);
        var buttons = cut.FindAll(".sort-scan-access button");
        Assert.Equal(hasButton, buttons.Count == 1);
        Assert.Equal(hasButton, cut.FindAll(".sort-scan-access a[href='/settings/connections']").Count == 1);
        if (!hasButton) return;
        buttons[0].Click();
        await page.SortService.Received(1).AllowScanFolderAsync("/downloads", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SmallAndUnclearFile_SayWhy_AndCanStillBeSelected()
    {
        var cut = await RenderAsync(Video("ad.mp4", 1_900_000), Video("ABCD-123.mp4", 2_900_000_000), Video("ABCD-123-bonus.mp4", 90_000_000),
            new FileInfoDto { Name = "read.txt", Path = "/dl/read.txt", Size = 5 });

        Assert.Equal(["Check", "ABCD-123"], cut.FindAll(".sort-row .sort-badge").Select(b => b.TextContent));
        Assert.Equal(2, cut.FindAll(".sort-row-reason").Count);
        Assert.StartsWith("1 video is marked", cut.Find(".sort-scan-unclear").TextContent.Trim());
        Assert.Equal(("true", "false"), (Check(cut, "Select ABCD-123.mp4"), Check(cut, "Select ad.mp4")));
        Assert.Empty(cut.FindAll("[aria-label='Select read.txt']"));

        cut.Find("[aria-label='Grid view']").Click();
        Assert.Equal(2, cut.FindAll(".sort-tile-reason").Count);

        cut.Find("[aria-label='Select ad.mp4']").Click();
        Assert.True(page.State.Files.Selection.IsSelected("/dl/ad.mp4"));
    }

    [Fact]
    public async Task AVideoTheLibraryDoesntRecognize_IsSelected_WithAWarning()
    {
        var cut = await RenderAsync(Video("ABCD-123.flv", 2_900_000_000));

        Assert.Equal("true", Check(cut, "Select ABCD-123.flv"));
        Assert.Contains("doesn't recognize .flv files", cut.Find(".sort-row-reason").TextContent);
    }

    [Fact]
    public async Task ALargeVideoWithoutACode_AndOneInAFolder_AreMarkedAndCounted()
    {
        var cut = await RenderAsync(new FileInfoDto { Name = "Bonus", Path = "/dl/Bonus", IsDir = true }, Video("ABCD-123.mp4", 2_900_000_000),
            Video("other.mp4", 2_800_000_000, code: null), Video("Bonus/ABCD-123-bonus.mp4", 90_000_000));

        Assert.StartsWith("2 videos are marked", cut.Find(".sort-scan-unclear").TextContent.Trim());
        Assert.Contains("Large enough to be a movie, but has no movie code in its name.", cut.FindAll(".sort-row-reason").Select(r => r.TextContent));
        Assert.Contains("1 to check", cut.FindAll(".sort-badge").Select(b => b.TextContent));

        cut.Find("[aria-label='Select other.mp4']").Click();
        cut.WaitForAssertion(() => Assert.StartsWith("1 video is marked", cut.Find(".sort-scan-unclear").TextContent.Trim()));
    }

    [Fact]
    public async Task Folder_IsPartlySelected_UntilAllItsVideosAre()
    {
        page.SortService.ScanAsync(Arg.Any<int>(), "/dl/CD", true, Arg.Any<CancellationToken>()).Returns(new TorrentScanResult(true, [], null));
        var cut = await RenderAsync(new FileInfoDto { Name = "CD", Path = "/dl/CD", IsDir = true }, Video("CD/ABCD-123-A.mp4", 100), Video("CD/ABCD-123-B.mp4", 100));
        Assert.Equal("true", Check(cut, "Select CD"));

        page.State.Files.ToggleFile("/dl/CD/ABCD-123-A.mp4");
        cut.WaitForAssertion(() => Assert.Equal("mixed", Check(cut, "Select CD")));

        cut.Find("[aria-label='Select CD']").Click();
        cut.WaitForAssertion(() => Assert.Equal("true", Check(cut, "Select CD")));
    }

    [Fact]
    public async Task FilterAndGrid_ShowTheSameFiles()
    {
        var cut = await RenderAsync(Video("ABCD-123.mp4", 100), Video("EFGH-456.mp4", 100, "EFGH-456"));

        cut.Find("[aria-label='Grid view']").Click();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".sort-tile").Count));
        Assert.Equal("true", cut.Find("[aria-label='Grid view']").GetAttribute("aria-pressed"));

        cut.Find("[aria-label='Filter files']").Input("efgh");
        cut.WaitForAssertion(() => Assert.Equal("EFGH-456.mp4", Assert.Single(cut.FindAll(".sort-tile-name")).TextContent));
    }

    [Fact]
    public async Task Parts_AreMergedInOrder_UnderANameTheUserCanChange()
    {
        var cut = await RenderAsync(Video("ABCD-123-2.mp4", 100), Video("ABCD-123-1.mp4", 100));

        Assert.Equal(["1. ABCD-123-1.mp4", "2. ABCD-123-2.mp4"], cut.FindAll(".sort-selected-name").Select(n => n.TextContent));
        cut.Find("[aria-label='Move ABCD-123-2.mp4 up']").Click();
        cut.WaitForAssertion(() => Assert.Equal(["1. ABCD-123-2.mp4", "2. ABCD-123-1.mp4"], cut.FindAll(".sort-selected-name").Select(n => n.TextContent)));

        cut.Find(".sort-selected-movie input:not([type=checkbox])").Input("");
        cut.WaitForAssertion(() => Assert.True(Use(cut).HasAttribute("disabled")));
        cut.Find(".sort-selected-movie input:not([type=checkbox])").Input("DEMO-305");
        cut.WaitForAssertion(() => Assert.Contains("Chapters DEMO-305-A to DEMO-305-B", cut.Markup));
        Use(cut).Click();

        await page.PlanService.Received(1).LookUpAsync(Arg.Any<int>(), Arg.Is<IReadOnlyList<SortPlanMovie>>(m => m.Single().ChapterName == "DEMO-305"), "/media/jav", Arg.Any<CancellationToken>());
        await page.State.CloseAsync();
    }

    [Fact]
    public async Task Parts_AreNamedAfterTheDownloadedMovie_HoweverTheFilesWriteIt()
    {
        page.State.Session.Torrent = new TorrentDownload { MovieCode = "ABCD-123" };
        var cut = await RenderAsync(Video("abcd00123_1.mp4", 100, "ABCD00123"), Video("abcd00123_2.mp4", 100, "ABCD00123"));

        Assert.Equal("ABCD-123", cut.Find(".sort-selected-movie input:not([type=checkbox])").GetAttribute("value"));
        Assert.Contains("Chapters ABCD-123-A to ABCD-123-B", cut.Markup);
        await page.State.CloseAsync();
    }

    [Fact]
    public async Task UnclearParts_AskWhetherToMerge_BeforeTheyCanBeUsed()
    {
        var cut = await RenderAsync(Video("ABCD-123.mp4", 100), Video("ABCD-123-4k.mp4", 100));
        Assert.True(Use(cut).HasAttribute("disabled"));

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "Keep them separate").Click();

        cut.WaitForAssertion(() => Assert.False(Use(cut).HasAttribute("disabled")));
        Assert.Contains("2 separate files", cut.Markup);
    }

    [Fact]
    public async Task FileWithoutACode_CanBeGivenOne()
    {
        var cut = await RenderAsync(Video("movie.mp4", 100, code: null));
        Assert.Contains("No movie code", cut.Markup);

        cut.Find("[aria-label='Movie code for the files without one']").Input("efgh-456");
        cut.Find(".sort-selected-movie form").Submit();

        cut.WaitForAssertion(() => Assert.Equal("EFGH-456", cut.Find(".sort-selected-movie strong").TextContent));
    }

    private static AngleSharp.Dom.IElement Use(IRenderedComponent<SortFilesSection> cut) => cut.Find(".sort-files-actions .btn-primary");
}
