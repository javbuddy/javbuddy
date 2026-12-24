using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.VrMerge;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>Covers TorrentSort.razor's Preview step step-indicator/organize UI: while
/// State.Organize.Organizing is true, "6. Preview" should show as done and "7. Organize" as active instead of
/// the reverse, and "Back to Review" should be disabled so users can't navigate away mid-move.</summary>
public class TorrentSortPreviewStepTests : BunitContext
{
    private (TestDbContextFactory Factory, int TorrentDownloadId, ITorrentSortService TorrentSortService)
        SetUpServices()
    {
        var factory = TestDbContextFactory.ForComponents();
        int torrentDownloadId;
        using (var db = factory.CreateDbContext())
        {
            var movie = new Movie { Code = "ABC-123" };
            db.Movies.Add(movie);
            db.SaveChanges();

            var torrent = new TorrentDownload { MovieId = movie.Id, MovieCode = "ABC-123", ContentPath = "/media/x" };
            db.TorrentDownloads.Add(torrent);
            db.SaveChanges();
            torrentDownloadId = torrent.Id;
        }

        var torrentSortService = Substitute.For<ITorrentSortService>();
        torrentSortService.GetJavinizerBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);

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

    private async Task<IRenderedComponent<TorrentSort>> RenderAtPreviewStepAsync(int torrentDownloadId)
    {
        var state = Services.GetRequiredService<TorrentSortWizardState>();
        await state.InitializeAsync(torrentDownloadId);
        state.Step = WizardStep.Preview;

        // TorrentSort's own OnInitializedAsync calls State.InitializeAsync again on render, which
        // resets Destination to "" (no destination aliases configured in these tests) — so this must
        // be set after Render, not before, or OrganizeAsync would be invoked with an empty destination.
        var cut = Render<TorrentSort>(p => p.Add(x => x.TorrentDownloadId, torrentDownloadId));
        state.Destination = "/media/jav";
        return cut;
    }

    [Fact]
    public async Task WhileOrganizing_StepIndicatorMarksPreviewDoneAndOrganizeActive()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices();
        using var f = factory;
        var state = Services.GetRequiredService<TorrentSortWizardState>();

        var gate = new TaskCompletionSource<OperationResult>();
        sortService.OrganizeAsync(torrentDownloadId, "/media/jav", Arg.Any<CancellationToken>()).Returns(gate.Task);

        var cut = await RenderAtPreviewStepAsync(torrentDownloadId);
        cut.Find("button:contains('Organize')").Click();
        cut.WaitForState(() => state.Organize.Organizing);

        var steps = cut.FindAll("ol.sort-steps li");
        Assert.Equal("sort-step-done", steps[5].ClassName);
        Assert.Equal("sort-step-active", steps[6].ClassName);

        gate.SetResult(new OperationResult(true, null));
        cut.WaitForState(() => !state.Organize.Organizing);
    }

    [Fact]
    public async Task WhileOrganizing_BackToReviewButtonIsDisabled()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices();
        using var f = factory;
        var state = Services.GetRequiredService<TorrentSortWizardState>();

        var gate = new TaskCompletionSource<OperationResult>();
        sortService.OrganizeAsync(torrentDownloadId, "/media/jav", Arg.Any<CancellationToken>()).Returns(gate.Task);

        var cut = await RenderAtPreviewStepAsync(torrentDownloadId);
        cut.Find("button:contains('Organize')").Click();
        cut.WaitForState(() => state.Organize.Organizing);

        var backButton = cut.Find("button:contains('Back to Review')");
        Assert.True(backButton.HasAttribute("disabled"));

        gate.SetResult(new OperationResult(true, null));
        cut.WaitForState(() => !state.Organize.Organizing);
    }

    [Fact]
    public async Task AfterOrganizeSucceeds_OrganizeStepStaysActive()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices();
        using var f = factory;
        var state = Services.GetRequiredService<TorrentSortWizardState>();

        sortService.OrganizeAsync(torrentDownloadId, "/media/jav", Arg.Any<CancellationToken>())
            .Returns(new OperationResult(true, null));

        var cut = await RenderAtPreviewStepAsync(torrentDownloadId);
        cut.Find("button:contains('Organize')").Click();
        cut.WaitForState(() => state.Step == WizardStep.Done);

        var steps = cut.FindAll("ol.sort-steps li");
        Assert.Equal("sort-step-active", steps[6].ClassName);
    }

    [Fact]
    public async Task PreviewStep_UsesAStepHeadingWithTheMovieHeadingsUnderIt()
    {
        var (factory, torrentDownloadId, _) = SetUpServices();
        using var f = factory;
        var state = Services.GetRequiredService<TorrentSortWizardState>();

        var cut = await RenderAtPreviewStepAsync(torrentDownloadId);
        await cut.InvokeAsync(() =>
        {
            state.Preview.Previews["res-1"] = new OrganizePreviewResponseDto { FolderName = "ABC-123" };
            state.Step = WizardStep.Preview;
        });
        cut.Render();

        Assert.Equal("Organize Preview", cut.Find("h2").TextContent);
        Assert.Equal("ABC-123", cut.Find(".sort-preview-card h3").TextContent);
        Assert.Empty(cut.FindAll("h4, h5"));
    }

    private async Task<IRenderedComponent<TorrentSort>> RenderPreviewAsync(TorrentSortWizardState state, int torrentDownloadId, params OrganizePreviewResponseDto[] previews)
    {
        var cut = await RenderAtPreviewStepAsync(torrentDownloadId);
        await cut.InvokeAsync(() =>
        {
            state.Session.JobData = new BatchJobResponseDto { Results = [] };
            foreach (var (i, preview) in previews.Index())
            {
                state.Session.JobData.Results[$"file-{i}"] = new BatchFileResultDto { ResultId = $"res-{i}", Movie = new MovieViewDto { Id = "ABC-123" } };
                state.Preview.Previews[$"res-{i}"] = preview;
            }
            state.Step = WizardStep.Preview;
        });
        cut.Render();
        return cut;
    }

    [Fact]
    public async Task UnreadableLayout_WarnsOnceWithTheSettingsAndDocs_AndStillOrganizes()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices();
        using var f = factory;
        var state = Services.GetRequiredService<TorrentSortWizardState>();
        sortService.OrganizeAsync(torrentDownloadId, "/media/jav", Arg.Any<CancellationToken>()).Returns(new OperationResult(true, null));
        const string dir = "/media/jav/ABC-123/ABC-123";
        static OrganizePreviewResponseDto Part() => new()
        {
            SubfolderPath = "ABC-123",
            FolderName = "ABC-123",
            VideoFiles = [$"{dir}/ABC-123-pt1.mp4", $"{dir}/ABC-123-pt2.mp4"],
            PosterPath = $"{dir}/ABC-123-pt1-poster.jpg",
            FanartPath = $"{dir}/fanart.jpg"
        };

        var cut = await RenderPreviewAsync(state, torrentDownloadId, Part(), Part());

        var warning = cut.Find(".sort-layout-warning");
        Assert.Equal(["subfolder_format: []", "poster_format: poster.jpg"], warning.QuerySelectorAll("li > code:first-child").Select(c => c.TextContent));
        Assert.Contains("ABC-123/ABC-123/", warning.TextContent);
        Assert.Equal(SortLayoutCheck.DocsUrl, warning.QuerySelector("a")!.GetAttribute("href"));

        var organize = cut.Find("button:contains('Organize')");
        Assert.False(organize.HasAttribute("disabled"));
        organize.Click();
        cut.WaitForState(() => state.Step == WizardStep.Done);
    }

    [Fact]
    public async Task ReadableLayout_HasNoWarning()
    {
        var (factory, torrentDownloadId, _) = SetUpServices();
        using var f = factory;
        var state = Services.GetRequiredService<TorrentSortWizardState>();

        var cut = await RenderPreviewAsync(state, torrentDownloadId, new OrganizePreviewResponseDto
        {
            FolderName = "ABC-123",
            VideoFiles = ["/media/jav/ABC-123/ABC-123-pt1.mp4", "/media/jav/ABC-123/ABC-123-pt2.mp4"],
            PosterPath = "/media/jav/ABC-123/poster.jpg",
            FanartPath = "/media/jav/ABC-123/fanart.jpg"
        });

        Assert.Single(cut.FindAll(".sort-preview-card"));
        Assert.Empty(cut.FindAll(".sort-layout-warning"));
    }

    [Fact]
    public async Task FixThis_FixesTheReportedSettings_AndShowsTheNewPreview()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices();
        using var f = factory;
        var state = Services.GetRequiredService<TorrentSortWizardState>();
        sortService.FixLayoutAsync(torrentDownloadId, Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Fail("409"), OperationResult.Ok());
        sortService.PreviewAsync(torrentDownloadId, "res-0", Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new JavinizerOrganizePreviewResult(true, new OrganizePreviewResponseDto { FolderName = "ABC-123", PosterPath = "/media/jav/ABC-123/poster.jpg" }, null));
        var cut = await RenderPreviewAsync(state, torrentDownloadId, new OrganizePreviewResponseDto { FolderName = "ABC-123", PosterPath = "/media/jav/ABC-123/ABC-123-poster.jpg" });

        cut.Find("button:contains('Fix this')").Click();
        cut.WaitForAssertion(() => Assert.Contains("409", cut.Find(".alert-danger").TextContent));

        cut.Find("button:contains('Fix this')").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".alert")));
        await sortService.Received(2).FixLayoutAsync(torrentDownloadId, Arg.Is<IReadOnlyCollection<string>>(s => s.SequenceEqual(new[] { "poster_format" })), Arg.Any<CancellationToken>());
        Assert.Contains("poster.jpg", cut.Find(".sort-preview-tree").TextContent);
    }

    [Fact]
    public async Task DeletedProfile_IsShownEvenWhenTheLayoutFits()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices();
        using var f = factory;
        var state = Services.GetRequiredService<TorrentSortWizardState>();
        var fits = new OrganizePreviewResponseDto { FolderName = "ABC-123" };
        sortService.PreviewAsync(torrentDownloadId, "res-0", Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new JavinizerOrganizePreviewResult(true, fits, null));
        sortService.PollJobAsync(torrentDownloadId, false, Arg.Any<CancellationToken>()).Returns(new JavinizerBatchJobResult(true, new BatchJobResponseDto { ProfileMissing = true }, null));
        var cut = await RenderPreviewAsync(state, torrentDownloadId, fits);

        await cut.InvokeAsync(() => state.Preview.GoToPreviewAsync());

        Assert.Contains("has been deleted", cut.Find(".sort-layout-warning").TextContent);
        Assert.Empty(cut.FindAll(".sort-layout-warning button"));
    }

    [Fact]
    public async Task PreviewFailsAfterTheFix_CannotOrganize()
    {
        var (factory, torrentDownloadId, sortService) = SetUpServices();
        using var f = factory;
        var state = Services.GetRequiredService<TorrentSortWizardState>();
        sortService.FixLayoutAsync(torrentDownloadId, Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        sortService.PreviewAsync(torrentDownloadId, "res-0", Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(new JavinizerOrganizePreviewResult(false, null, "gone"));
        var cut = await RenderPreviewAsync(state, torrentDownloadId, new OrganizePreviewResponseDto { FolderName = "ABC-123", PosterPath = "/media/jav/ABC-123/ABC-123-poster.jpg" });

        cut.Find("button:contains('Fix this')").Click();

        cut.WaitForAssertion(() => Assert.Contains("gone", cut.Find(".alert-danger").TextContent));
        Assert.True(cut.Find("button:contains('Organize')").HasAttribute("disabled"));
        Assert.False(cut.Find("button:contains('Back to Review')").HasAttribute("disabled"));
    }
}
