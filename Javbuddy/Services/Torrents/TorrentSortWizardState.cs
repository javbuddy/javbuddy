using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Services.Torrents.SortWizard;
using Javbuddy.Services.VrMerge;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Torrents;

/// <summary>Thin coordinator for the sort page (TorrentSort.razor): owns one part per section (see
/// <c>Services/Torrents/SortWizard/</c>) and the <see cref="WizardSession"/> they share, does the
/// initial load, and connects the parts: a finished lookup or a changed match works out the result again.
/// The page binds to the parts (<c>State.Files</c>, <c>State.Review</c>, …) and to the shared session data forwarded here.
/// <para>Deliberately not <see cref="IAsyncDisposable"/>: it's a transient resolved from the circuit's scope, and the
/// container keeps every disposable transient it creates until that scope (the whole tab) ends — so each visit,
/// with its batch-job data and previews, would stay alive. The page that owns it calls <see cref="CloseAsync"/>.</para></summary>
public sealed class TorrentSortWizardState
{
    private readonly ITorrentSortService torrentSortService;
    private readonly IPathMappingService pathMappingService;
    private readonly ILibraryFolderResolver folderResolver;
    private readonly IDbContextFactory<AppDbContext> dbFactory;
    private readonly SortReadinessTracker readiness;
    private bool started;

    public TorrentSortWizardState(
        ITorrentSortService torrentSortService,
        ISortPlanService planService,
        ISortQueueService sortQueue,
        IPathMappingService pathMappingService,
        ILibraryFolderResolver folderResolver,
        IDbContextFactory<AppDbContext> dbFactory,
        IConfiguration configuration,
        IVrMergeJobTracker vrMergeJobTracker,
        TaskActivityTracker activities,
        TimeProvider timeProvider,
        ISortEditorLookupService sortEditorLookup,
        SortReadinessTracker readiness,
        IAutomaticSortSettingsService automaticSort,
        ILogger<TorrentSortWizardState> logger)
    {
        this.torrentSortService = torrentSortService;
        this.pathMappingService = pathMappingService;
        this.folderResolver = folderResolver;
        this.dbFactory = dbFactory;
        this.readiness = readiness;

        Session = new WizardSession(activities, readiness);
        Result = new ResultStep(Session, torrentSortService, planService, sortQueue, configuration, automaticSort, RefreshAsync);
        Lookup = new LookupStep(Session, torrentSortService, timeProvider, Result.ReloadAsync);
        Files = new FilesStep(Session, torrentSortService, planService, Lookup.StartPolling);
        Review = new ReviewStep(Session, torrentSortService, Result.ReloadAsync);
        EditModal = new MovieEditModalState(Session, torrentSortService, dbFactory, sortEditorLookup, timeProvider, Review.RefreshJobDataAsync, logger);
        Queued = new QueuedSortStep(Session, sortQueue, vrMergeJobTracker, ReloadJobAsync);
        Cleanup = new CleanupStep(Session, torrentSortService, logger);
    }

    public WizardSession Session { get; }
    public FilesStep Files { get; }
    public LookupStep Lookup { get; }
    public ReviewStep Review { get; }
    public MovieEditModalState EditModal { get; }
    public ResultStep Result { get; }
    public QueuedSortStep Queued { get; }
    public CleanupStep Cleanup { get; }

    public event Action? OnChange
    {
        add => Session.Changed += value;
        remove => Session.Changed -= value;
    }

    public int TorrentDownloadId => Session.TorrentDownloadId;
    public TorrentDownload? Torrent => Session.Torrent;
    public BatchJobResponseDto? JobData => Session.JobData;
    public string? LocalRootHint { get; private set; }
    public string? JavinizerBaseUrl { get; private set; }

    /// <summary>Reads the download. Runs for the prerendered page as well, so it neither contacts javinizer-go nor changes
    /// anything.</summary>
    public async Task InitializeAsync(int torrentDownloadId, CancellationToken ct = default)
    {
        Session.TorrentDownloadId = torrentDownloadId;
        JavinizerBaseUrl = await torrentSortService.GetJavinizerBaseUrlAsync(ct);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        Session.Torrent = await db.TorrentDownloads.AsNoTracking().FirstOrDefaultAsync(t => t.Id == torrentDownloadId, ct);
        if (Session.Torrent is { } torrent)
        {
            await LoadMoviesAsync(db, ct);
            await Result.LoadDefaultsAsync(torrent, ct);
            if (!string.IsNullOrWhiteSpace(torrent.MovieCode))
            {
                LocalRootHint = await folderResolver.ResolveRootForCodeAsync(torrent.MovieCode, ct);
            }
        }

        Session.NotifyStateChanged();
    }

    /// <summary>Goes on where the download is: follows its sort, picks up a movie that was looked up before, or finds the
    /// movies in a finished download and looks them up, which moves nothing.</summary>
    public async Task StartAsync(CancellationToken ct = default)
    {
        if (Session.Torrent is not { } torrent) return;
        started = true;
        readiness.Open(TorrentDownloadId);

        var rawPath = TorrentSourcePath.Resolve(torrent.ContentPath, torrent.SavePath);
        var path = await pathMappingService.TranslateAsync(rawPath, ct);
        Files.SetDownloadPath(path, !string.IsNullOrWhiteSpace(rawPath) && path != rawPath);

        await Queued.RefreshAsync(ct);
        Result.TakeOverChoices();
        if (!string.IsNullOrWhiteSpace(torrent.JavinizerBatchJobId) && await Lookup.ResumeAsync(ct)) return;

        await Files.OpenDownloadAsync(lookUpWhenClear: torrent is { CompletedAt: not null, SortedAt: null }, ct);
    }

    /// <summary>Catches up with what happened to the download elsewhere: the sort queue got on with it, or another tab looked it
    /// up again or finished it.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        await Queued.RefreshAsync(ct);
        // Files that are being chosen replace the job anyway.
        if (Session is not { Phase: SortPhase.Matched, IsLocked: false, ChoosingFiles: false, JobData.Id: { } shown }) return;

        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var current = await db.TorrentDownloads.Where(t => t.Id == TorrentDownloadId).Select(t => new { t.JavinizerBatchJobId, t.SortedAt }).FirstOrDefaultAsync(ct);
            var finished = Session.IsNothingLeft && current?.SortedAt is not null;
            if (current?.JavinizerBatchJobId == shown && !finished) return;
        }

        await ReloadJobAsync(ct);
    }

    /// <summary>The sort ended or was taken out of the queue, or the download has another job.</summary>
    private async Task ReloadJobAsync(CancellationToken ct)
    {
        Result.OnSortEnded();
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            Session.Torrent = await db.TorrentDownloads.AsNoTracking().FirstOrDefaultAsync(t => t.Id == TorrentDownloadId, ct) ?? Session.Torrent;
            await LoadMoviesAsync(db, ct);
        }

        // Without a job, looking up the movies that are left failed.
        if (string.IsNullOrWhiteSpace(Session.Torrent?.JavinizerBatchJobId) || !await Lookup.ResumeAsync(ct))
        {
            Session.JobData = null;
            Session.Phase = SortPhase.Files;
            await Files.OpenDownloadAsync(lookUpWhenClear: false, ct);
        }
    }

    private async Task LoadMoviesAsync(AppDbContext db, CancellationToken ct)
    {
        var movies = await db.TorrentDownloadMovies.AsNoTracking()
            .Where(m => m.TorrentDownloadId == TorrentDownloadId && !m.LeftOut)
            .OrderBy(m => m.MovieCode)
            .ToListAsync(ct);
        Session.SortedMovies = [.. movies.Where(m => m.SortedAt is not null)];
        Session.QueuedCodes = [.. movies.Where(m => m.SortedAt is null).Select(m => m.MovieCode)];
    }

    public string GetJavinizerJobUrl(string jobId) =>
        $"{JavinizerBaseUrl?.TrimEnd('/')}/review/{Uri.EscapeDataString(jobId)}?view=detail";

    /// <summary>Stops the page's background work and cancels any preview. Called by the page when it goes away. A queued sort
    /// goes on.</summary>
    public async ValueTask CloseAsync()
    {
        await Lookup.DisposeAsync();
        EditModal.CancelPreview();
        if (!started) return;
        started = false;
        readiness.Close(TorrentDownloadId);
    }
}
