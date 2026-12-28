using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Services.Torrents.SortWizard;
using Javbuddy.Services.VrMerge;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace Javbuddy.Tests.TestSupport;

/// <summary>A download of ABCD-123 and everything its sort page needs, with a substituted javinizer-go. Without a job the
/// page finds an empty folder.</summary>
public sealed class SortPageFixture : IDisposable
{
    private BatchJobResponseDto? job;

    public SortPageFixture(Action<TorrentDownload>? configure = null)
    {
        var torrent = new TorrentDownload { Movie = new Movie { Code = "ABCD-123" }, MovieCode = "ABCD-123", ContentPath = "/dl/ABCD-123" };
        configure?.Invoke(torrent);
        using (var db = Factory.CreateDbContext())
        {
            db.TorrentDownloads.Add(torrent);
            db.SaveChanges();
        }

        TorrentId = torrent.Id;
        SortService.PollJobAsync(TorrentId, Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Returns(_ => job is null ? new JavinizerBatchJobResult(false, null, "404", NotFound: true) : new JavinizerBatchJobResult(true, job, null));
        SortService.PreviewAsync(TorrentId, Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new JavinizerOrganizePreviewResult(true, new OrganizePreviewResponseDto { FolderName = "ABCD-123" }, null));
        SortService.CheckCleanupAllowedAsync(TorrentId, Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        State = TestServices.TorrentSortWizardState(SortService, Factory, Destinations, planService: PlanService, sortQueue: SortQueue,
            vrMergeJobTracker: MergeJobs, sortEditorLookup: Lookup);
    }

    public TestDbContextFactory Factory { get; } = TestDbContextFactory.ForComponents();
    public int TorrentId { get; }
    public ITorrentSortService SortService { get; } = CreateSortService();
    public ISortPlanService PlanService { get; } = CreatePlanService();
    public ISortQueueService SortQueue { get; } = Substitute.For<ISortQueueService>();
    public IVrMergeJobTracker MergeJobs { get; } = Substitute.For<IVrMergeJobTracker>();
    public ISortEditorLookupService Lookup { get; } = Substitute.For<ISortEditorLookupService>();
    public TorrentSortWizardState State { get; }

    public static IConfiguration Destinations { get; } = TestConfig.Of(
        ("Javinizer:DestinationAliases:0:Name", "jav"),
        ("Javinizer:DestinationAliases:0:Path", "/media/jav"),
        ("Javinizer:DestinationAliases:1:Name", "vr"),
        ("Javinizer:DestinationAliases:1:Path", "/media/vr"));

    /// <summary>Every folder is empty and every change works.</summary>
    public static ITorrentSortService CreateSortService()
    {
        var service = Substitute.For<ITorrentSortService>();
        service.GetJavinizerBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);
        service.ScanAsync(default, default!, default, default).ReturnsForAnyArgs(new TorrentScanResult(true, [], null));
        service.BrowseAsync(default!, default).ReturnsForAnyArgs(call =>
            new JavinizerBrowseResult(true, new BrowseResponseDto { CurrentPath = call.Arg<string>(), ParentPath = "/" }, null));
        return service;
    }

    public static ISortPlanService CreatePlanService()
    {
        var service = Substitute.For<ISortPlanService>();
        service.GetMergeUnavailableReasonAsync(default!, default).ReturnsForAnyArgs((string?)null);
        service.GetPlannedMergesAsync(default, default!, default).ReturnsForAnyArgs(new Dictionary<string, TorrentMerge>());
        service.LookUpAsync(default, default!, default!, default).ReturnsForAnyArgs(OperationResult.Ok());
        service.PutBackAsync(default, default!, default).ReturnsForAnyArgs(OperationResult.Ok());
        service.CheckDestinationSpaceAsync(default!, default!, default, default, default).ReturnsForAnyArgs((string?)null);
        service.FindTrackedAsync(default!, default).ReturnsForAnyArgs(call => Tracked([.. call.Arg<IReadOnlyCollection<string>>() ?? []]));
        service.CheckMergeAsync(default!, default!, default!, default).ReturnsForAnyArgs(new SortMergeCheck([], []));
        return service;
    }

    /// <summary>These are all the movies Javbuddy has.</summary>
    public static IReadOnlyDictionary<string, TrackedMovieRef> Tracked(params string[] codes) =>
        codes.ToDictionary(c => c, c => new TrackedMovieRef(1, c, MovieStatus.Missing), StringComparer.OrdinalIgnoreCase);

    public static IPathMappingService CreatePathMapping()
    {
        var service = Substitute.For<IPathMappingService>();
        service.TranslateAsync(default!, default).ReturnsForAnyArgs(call => call.Arg<string>());
        service.TranslateFromJavinizerAsync(default!, default).ReturnsForAnyArgs(call => call.Arg<string>());
        return service;
    }

    public static BatchFileResultDto Result(string id, MovieViewDto? movie, string? path = null) => new()
    {
        ResultId = id,
        FilePath = path ?? $"/dl/ABCD-123/{id}.mp4",
        Status = movie is null ? JavinizerJobStatus.Failed : JavinizerJobStatus.Completed,
        Movie = movie
    };

    /// <summary>What javinizer-go says about the download from now on.</summary>
    public void SetJob(string status, params BatchFileResultDto[] results) => SetJob("job-123", status, results);

    public void SetJob(string id, string status, params BatchFileResultDto[] results)
    {
        job = new BatchJobResponseDto { Id = id, Status = status, Results = results.ToDictionary(r => r.FilePath!) };
        using var db = Factory.CreateDbContext();
        db.TorrentDownloads.Single(t => t.Id == TorrentId).JavinizerBatchJobId = id;
        db.SaveChanges();
    }

    public void SetQueued(SortStage? stage, Action<QueuedSort>? configure = null)
    {
        var sort = stage is null ? null : new QueuedSort { TorrentDownloadId = TorrentId, Destination = "/media/jav", Stage = stage.Value };
        if (sort is not null) configure?.Invoke(sort);
        SortQueue.FindAsync(TorrentId, Arg.Any<CancellationToken>()).Returns(sort);
    }

    public void Register(IServiceCollection services)
    {
        services.AddSingleton(State);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(TestServices.TorrentChangeNotifier());
        var destinationAccess = Substitute.For<IJavinizerDestinationAccessService>();
        destinationAccess.CheckAsync(Arg.Any<CancellationToken>()).Returns(DestinationAccessReport.None);
        services.AddSingleton(destinationAccess);
    }

    /// <summary>Opens the page, which goes on where the download is.</summary>
    public IRenderedComponent<TorrentSort> Render(BunitContext context, string query = "")
    {
        Register(context.Services);
        AllowFileBrowser(context);
        context.JSInterop.AllowKeepFocus();
        context.Services.GetRequiredService<NavigationManager>().NavigateTo($"/activity/sort/{TorrentId}{query}");
        return context.Render<TorrentSort>(p => p.Add(x => x.TorrentDownloadId, TorrentId));
    }

    public static void AllowFileBrowser(BunitContext context) =>
        context.JSInterop.SetupModule("./Components/Pages/TorrentSortSections/SortFileBrowser.razor.js").Mode = JSRuntimeMode.Loose;

    public void Dispose() => Factory.Dispose();
}
