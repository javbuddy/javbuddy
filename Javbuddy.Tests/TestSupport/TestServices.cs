using Javbuddy.Data;
using Javbuddy.Services.ActorEnrichment;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Backups;
using Javbuddy.Services.ClipExport;
using Javbuddy.Services.DeoVr;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.MediaInfo;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.MinnanoAv;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Settings;
using Javbuddy.Services.Statistics;
using Javbuddy.Services.Tags;
using Javbuddy.Services.Tasks;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;
using Javbuddy.Services.Torrents.SortWizard;
using Javbuddy.Services.Trickplay;
using Javbuddy.Services.VideoRepair;
using Javbuddy.Services.VrMerge;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Builds the app's services for a test that only cares about some of their dependencies. A parameter left out
/// gets the real thing when that has no side effects (a notifier, a cache, the system clock), otherwise a stand-in that
/// does nothing (<see cref="StandIns"/> where a bare substitute's answers would be misleading). The services themselves
/// require every dependency, so the app can't start with one missing.</summary>
public static class TestServices
{
    private static readonly Lazy<string> SharedDirectory = new(() =>
    {
        var directory = Directory.CreateTempSubdirectory("javbuddy-tests-").FullName;
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Directory.Delete(directory, recursive: true);
        return directory;
    });

    public static ActorDetailQueryService ActorDetailQueryService(IDbContextFactory<AppDbContext> dbFactory, IMovieGridQueryService? grid = null) =>
        new(dbFactory, grid ?? MovieGridQueryService(dbFactory));

    public static ActorDiscoveryService ActorDiscoveryService(
        IDbContextFactory<AppDbContext> dbFactory,
        ILocalLibraryClient localLibraryClient,
        ILocalNfoStore nfoStore,
        IActorImageCacheService imageCacheService,
        ILogger<ActorDiscoveryService>? logger = null) =>
        new(
            dbFactory,
            localLibraryClient,
            nfoStore,
            imageCacheService,
            logger ?? NullLogger<ActorDiscoveryService>.Instance);

    public static ActorEnrichmentService ActorEnrichmentService(
        IEnumerable<IActorMetadataSource> sources,
        IDbContextFactory<AppDbContext> dbFactory,
        IActorImageCacheService? imageCacheService = null,
        ILogger<ActorEnrichmentService>? logger = null) =>
        new(
            sources,
            dbFactory,
            imageCacheService ?? Substitute.For<IActorImageCacheService>(),
            logger ?? NullLogger<ActorEnrichmentService>.Instance,
            TimeProvider.System);

    public static ActorImageCacheService ActorImageCacheService(
        ILocalLibraryClient localLibraryClient,
        ILocalImageCache imageCache,
        IDbContextFactory<AppDbContext> dbFactory,
        IImageCacheMaintenanceService cacheMaintenance,
        IHttpClientFactory? httpClientFactory = null,
        ILogger<ActorImageCacheService>? logger = null,
        IActorImageDataStore? dataStore = null,
        ImageUploadSettings? uploadSettings = null,
        InFlightImageConversions? inFlightConversions = null,
        DatabaseMaintenanceGate? maintenanceGate = null,
        MissingActorPortraits? missingPortraits = null,
        ActorEditLock? actorLock = null) =>
        new(
            localLibraryClient,
            imageCache,
            dbFactory,
            cacheMaintenance,
            httpClientFactory ?? StandIns.NoNetwork(),
            logger ?? NullLogger<ActorImageCacheService>.Instance,
            dataStore ?? ActorImageDataStore(),
            uploadSettings ?? ImageUploadSettings.Default,
            inFlightConversions ?? new InFlightImageConversions(),
            missingPortraits ?? new MissingActorPortraits(TimeProvider.System),
            maintenanceGate ?? new DatabaseMaintenanceGate(),
            actorLock ?? new ActorEditLock(),
            TimeProvider.System);

    public static ActorImportService ActorImportService(IDbContextFactory<AppDbContext> dbFactory, IActorImageCacheService? imageCacheService = null, ActorEditLock? actorLock = null) =>
        new(dbFactory, imageCacheService ?? Substitute.For<IActorImageCacheService>(), actorLock ?? new ActorEditLock(), TimeProvider.System, NullLogger<ActorImportService>.Instance);

    public static ActorMergeService ActorMergeService(
        IDbContextFactory<AppDbContext> dbFactory,
        IActorImageCacheService? imageCacheService = null,
        INfoSyncService? nfoSyncService = null,
        MovieChangeNotifier? movieChangeNotifier = null,
        DatabaseMaintenanceGate? maintenanceGate = null,
        ActorEditLock? actorLock = null) =>
        new(
            dbFactory,
            imageCacheService ?? Substitute.For<IActorImageCacheService>(),
            nfoSyncService ?? StandIns.NfoSync(),
            movieChangeNotifier ?? MovieChangeNotifier(),
            maintenanceGate ?? new DatabaseMaintenanceGate(),
            actorLock ?? new ActorEditLock(),
            TimeProvider.System);

    public static ActorPhotoService ActorPhotoService(
        IDbContextFactory<AppDbContext> dbFactory,
        ILocalImageCache imageCache,
        IActorImageDataStore? dataStore = null,
        ImageUploadSettings? uploadSettings = null,
        IImageCacheMaintenanceService? cacheMaintenance = null,
        IFfmpegClient? ffmpeg = null,
        ILogger<ActorPhotoService>? logger = null,
        InFlightImageConversions? inFlightConversions = null,
        ActorEditLock? actorLock = null) =>
        new(
            dbFactory,
            imageCache,
            dataStore ?? ActorImageDataStore(),
            uploadSettings ?? ImageUploadSettings.Default,
            cacheMaintenance ?? Substitute.For<IImageCacheMaintenanceService>(),
            ffmpeg ?? StandIns.NoFfmpeg(),
            inFlightConversions ?? new InFlightImageConversions(),
            logger ?? NullLogger<ActorPhotoService>.Instance,
            actorLock ?? new ActorEditLock(),
            TimeProvider.System);

    public static ActorService ActorService(
        IDbContextFactory<AppDbContext> dbFactory,
        IActorImageCacheService? imageCacheService = null,
        IActorEnrichmentService? actorEnrichmentService = null,
        IActorPhotoService? actorPhotoService = null,
        IActorImageDataStore? dataStore = null,
        IJellyfinClient? jellyfinClient = null,
        MovieChangeNotifier? movieChangeNotifier = null,
        ActorEditLock? actorLock = null) =>
        new(
            dbFactory,
            imageCacheService ?? Substitute.For<IActorImageCacheService>(),
            actorEnrichmentService ?? StandIns.NoEnrichment(),
            actorPhotoService ?? Substitute.For<IActorPhotoService>(),
            dataStore ?? ActorImageDataStore(),
            jellyfinClient ?? Substitute.For<IJellyfinClient>(),
            movieChangeNotifier ?? MovieChangeNotifier(),
            actorLock ?? new ActorEditLock(),
            TimeProvider.System);

    public static ActorTagService ActorTagService(
        IDbContextFactory<AppDbContext> dbFactory,
        IClipTagSyncService? clipTags = null,
        INfoDriftCheckQueue? driftChecks = null) =>
        new(
            dbFactory,
            clipTags ?? Substitute.For<IClipTagSyncService>(),
            driftChecks ?? Substitute.For<INfoDriftCheckQueue>(),
            TimeProvider.System);

    public static BackgroundJobRunner BackgroundJobRunner(
        IServiceScopeFactory? scopeFactory = null,
        ILogger<BackgroundJobRunner>? logger = null,
        DatabaseMaintenanceGate? maintenanceGate = null) =>
        new(
            scopeFactory ?? new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            logger ?? NullLogger<BackgroundJobRunner>.Instance,
            maintenanceGate ?? new DatabaseMaintenanceGate());

    /// <summary>A runner whose jobs resolve <typeparamref name="TService"/> to what <paramref name="service"/> returns, for
    /// a service that starts a job on itself in the job's own scope.</summary>
    public static BackgroundJobRunner BackgroundJobRunnerFor<TService>(Func<TService> service) where TService : class =>
        BackgroundJobRunner(new ServiceCollection().AddScoped(_ => service()).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());

    public static BackupService BackupService(
        BackupLocation location,
        IBackupSettingsService settingsService,
        TimeProvider time,
        ILogger<BackupService> logger,
        JavbuddyMetrics? metrics = null,
        DatabaseMaintenanceGate? maintenanceGate = null,
        long? maxImportBytes = null,
        Func<string, (string Root, long Available)>? volumeOf = null) =>
        new(
            location,
            settingsService,
            time,
            logger,
            metrics ?? JavbuddyMetrics(),
            maintenanceGate ?? new DatabaseMaintenanceGate())
        {
            MaxImportBytes = maxImportBytes ?? Javbuddy.Services.Backups.BackupService.DefaultMaxImportBytes,
            VolumeOf = volumeOf ?? DiskSpaceGuard.VolumeOf,
        };

    public static ClipExportDownloads ClipExportDownloads(ILocalImageCache imageCache, TimeProvider? timeProvider = null) =>
        new(imageCache, timeProvider ?? TimeProvider.System);

    public static ConnectionSettingsSaveService ConnectionSettingsSaveService(
        IDbContextFactory<AppDbContext> dbFactory,
        LocalLibraryRootPathsCache? rootPathsCache = null,
        LibraryFolderIndexCache? folderIndexes = null,
        WantedReleaseOptionsCache? wantedReleaseOptions = null) =>
        new(
            dbFactory,
            rootPathsCache ?? new LocalLibraryRootPathsCache(),
            folderIndexes ?? LibraryFolderIndexCache(),
            wantedReleaseOptions ?? new WantedReleaseOptionsCache(dbFactory, TestConfig.Empty),
            WantedReleaseNotifier());

    public static WantedReleaseNotifier WantedReleaseNotifier() => new(NullLogger<WantedReleaseNotifier>.Instance);

    /// <summary>With the search for wanted movies on unless <paramref name="enabled"/> is false, and <paramref name="settings"/>
    /// (e.g. "MinimumSeeders") set by the environment.</summary>
    public static WantedReleaseOptionsCache WantedReleaseOptionsCache(IDbContextFactory<AppDbContext> dbFactory, bool enabled = true, params (string Name, string Value)[] settings) =>
        new(dbFactory, TestConfig.Of([
            ("Prowlarr:BaseUrl", "http://prowlarr.test"), ("Prowlarr:ApiKey", "key"), ("Prowlarr:SearchWantedMovies", enabled ? "true" : "false"),
            .. settings.Select(s => ($"Prowlarr:{s.Name}", s.Value))]));

    /// <summary>With the search for wanted movies on unless <paramref name="enabled"/> is false.</summary>
    public static WantedReleaseService WantedReleaseService(IDbContextFactory<AppDbContext> dbFactory, TimeProvider? timeProvider = null, bool enabled = true, WantedReleaseNotifier? notifier = null, WantedReleaseOptionsCache? options = null) =>
        new(
            dbFactory,
            options ?? WantedReleaseOptionsCache(dbFactory, enabled),
            notifier ?? WantedReleaseNotifier(),
            timeProvider ?? TimeProvider.System);

    public static ReleaseSearchService ReleaseSearchService(IProwlarrClient prowlarr, IWantedReleaseService? wantedReleases = null) =>
        new(prowlarr, wantedReleases ?? Substitute.For<IWantedReleaseService>(), NullLogger<ReleaseSearchService>.Instance);

    public static DatabaseMaintenanceTask DatabaseMaintenanceTask(IDbContextFactory<AppDbContext> dbFactory, DatabaseMaintenanceGate? maintenanceGate = null) =>
        new(dbFactory, maintenanceGate ?? new DatabaseMaintenanceGate());

    public static DiscoverySettingsService DiscoverySettingsService(
        IEnumerable<IStudioDiscoverySource> sources,
        IDbContextFactory<AppDbContext> dbFactory,
        DiscoveryEnabledCache? enabledCache = null) =>
        new(
            sources,
            dbFactory,
            enabledCache ?? new DiscoveryEnabledCache());

    public static FfmpegClient FfmpegClient(
        IFfmpegBinaryResolver binaryResolver,
        FfmpegGate? longGate = null,
        FfmpegGate? shortGate = null,
        JavbuddyMetrics? metrics = null,
        FfmpegTimeouts? timeouts = null,
        ILogger<FfmpegClient>? logger = null) =>
        new(
            binaryResolver,
            metrics ?? JavbuddyMetrics(),
            logger ?? NullLogger<FfmpegClient>.Instance,
            longGate,
            shortGate,
            timeouts);

    public static HighlightMediaService HighlightMediaService(
        IDbContextFactory<AppDbContext> dbFactory,
        ILibraryFolderResolver folderResolver,
        IFfmpegClient ffmpegClient,
        ILocalImageCache imageCache,
        IImageCacheMaintenanceService cacheMaintenance,
        SceneMediaQueue queue,
        IHighlightTrickplayService? highlightTrickplay = null) =>
        new(
            dbFactory,
            folderResolver,
            ffmpegClient,
            imageCache,
            cacheMaintenance,
            queue,
            highlightTrickplay ?? Substitute.For<IHighlightTrickplayService>(),
            TimeProvider.System);

    public static ImageCacheTask ImageCacheTask(
        ILibraryFolderResolver folderResolver,
        ILocalLibraryClient localLibraryClient,
        ILocalImageCacheService movieImageCacheService,
        IActorImageCacheService actorImageCacheService,
        ILocalImageCache imageCache,
        IDbContextFactory<AppDbContext> dbFactory,
        IActorImageDataStore? dataStore = null,
        ILogger<ImageCacheTask>? logger = null,
        IActorPhotoService? actorPhotoService = null,
        IDeoVrSettingsService? deoVrSettingsService = null,
        IDeoVrThumbnailService? deoVrThumbnailService = null,
        IDeoVrTimelineService? deoVrTimelineService = null,
        ICacheOnlyImageCopier? cacheOnlyImages = null) =>
        new(
            folderResolver,
            localLibraryClient,
            movieImageCacheService,
            actorImageCacheService,
            imageCache,
            dbFactory,
            dataStore ?? ActorImageDataStore(),
            logger ?? NullLogger<ImageCacheTask>.Instance,
            actorPhotoService ?? Substitute.For<IActorPhotoService>(),
            deoVrSettingsService ?? StandIns.DeoVrOff(),
            deoVrThumbnailService ?? Substitute.For<IDeoVrThumbnailService>(),
            deoVrTimelineService ?? Substitute.For<IDeoVrTimelineService>(),
            cacheOnlyImages ?? CacheOnlyImageCopier(dbFactory, imageCache),
            TimeProvider.System);

    public static CacheOnlyImageCopier CacheOnlyImageCopier(IDbContextFactory<AppDbContext> dbFactory, ILocalImageCache imageCache, IObjectStoreProvider? stores = null)
    {
        stores ??= new InMemoryObjectStoreProvider();
        return new(dbFactory, imageCache, ActorImageDataStore(stores), new MovieCoverStore(stores, TimeProvider.System), NullLogger<CacheOnlyImageCopier>.Instance);
    }

    public static ImageCacheMaintenanceService ImageCacheMaintenanceService(
        ILocalImageCache imageCache,
        IDbContextFactory<AppDbContext> dbFactory,
        ImageCacheSizeTracker sizeTracker,
        IObjectStoreProvider? stores = null) =>
        new(imageCache, dbFactory, sizeTracker, CacheOnlyImageCopier(dbFactory, imageCache, stores), TimeProvider.System);

    public static MovieCoverCropCache MovieCoverCropCache(IDbContextFactory<AppDbContext> dbFactory, ILocalImageCache imageCache, IObjectStoreProvider? stores = null) =>
        new(
            new MovieCoverStore(stores ?? new InMemoryObjectStoreProvider(), TimeProvider.System),
            imageCache,
            dbFactory,
            Substitute.For<IImageCacheMaintenanceService>(),
            new InFlightImageConversions(),
            NullLogger<MovieCoverCropCache>.Instance,
            TimeProvider.System);

    public static JavbuddyMetrics JavbuddyMetrics(TimeProvider? time = null) =>
        new(time ?? TimeProvider.System);

    public static JellyfinLinkService JellyfinLinkService(
        IDbContextFactory<AppDbContext> dbFactory,
        MovieChangeNotifier? movieChangeNotifier = null,
        ActorEditLock? actorLock = null,
        JellyfinLinkRemovals? linkRemovals = null) =>
        new(dbFactory, movieChangeNotifier ?? MovieChangeNotifier(), actorLock ?? new ActorEditLock(), linkRemovals ?? new JellyfinLinkRemovals());

    public static JellyfinLinkSyncTask JellyfinLinkSyncTask(
        IJellyfinClient jellyfinClient,
        IDbContextFactory<AppDbContext> dbFactory,
        IConfiguration configuration,
        MovieChangeNotifier? movieChangeNotifier = null,
        JellyfinLinkRemovals? linkRemovals = null) =>
        new(
            jellyfinClient,
            dbFactory,
            configuration,
            linkRemovals ?? new JellyfinLinkRemovals(),
            movieChangeNotifier ?? MovieChangeNotifier(),
            TimeProvider.System);

    public static LibraryFolderIndexCache LibraryFolderIndexCache(TimeProvider? timeProvider = null) =>
        new(timeProvider ?? TimeProvider.System);

    public static LibraryRescanTask LibraryRescanTask(
        IDbContextFactory<AppDbContext> dbFactory,
        ILibraryFolderResolver folderResolver,
        ILocalLibraryClient localLibraryClient,
        IMovieLocalRefreshService localRefresh,
        ILogger<LibraryRescanTask> logger,
        INfoSyncService? nfoSyncService = null,
        MovieChangeNotifier? movieChangeNotifier = null,
        TimeSpan? movieChangeNotifyInterval = null,
        NewMovieArtworkSignal? newMovieArtworkSignal = null) =>
        new(
            dbFactory,
            folderResolver,
            localLibraryClient,
            localRefresh,
            logger,
            nfoSyncService ?? StandIns.NfoSync(),
            movieChangeNotifier ?? MovieChangeNotifier(),
            newMovieArtworkSignal ?? new NewMovieArtworkSignal(),
            TimeProvider.System,
            movieChangeNotifyInterval);

    /// <summary>Keeps originals in memory; uploads are staged in a folder of its own.</summary>
    public static ActorImageDataStore ActorImageDataStore(IObjectStoreProvider? stores = null) =>
        new(stores ?? new InMemoryObjectStoreProvider(), Path.Combine(SharedDirectory.Value, $"staging-{Guid.NewGuid():N}"));

    /// <summary>Without a directory, one the whole test run shares: entries have unique names and only a recovery reads
    /// them back.</summary>
    public static LibraryStagingJournal LibraryStagingJournal(string? directory = null, ILogger<LibraryStagingJournal>? logger = null) =>
        new(directory ?? Path.Combine(SharedDirectory.Value, "journal"), logger ?? NullLogger<LibraryStagingJournal>.Instance, TimeProvider.System);

    public static MediaProbeGate MediaProbeGate(int maxOutstanding = Javbuddy.Services.MediaInfo.MediaProbeGate.DefaultMaxOutstanding, ILogger<MediaProbeGate>? logger = null) =>
        new(logger ?? NullLogger<MediaProbeGate>.Instance, maxOutstanding);

    public static MetricsGaugeRefreshService MetricsGaugeRefreshService(
        IServiceScopeFactory scopeFactory,
        JavbuddyMetrics metrics,
        ILogger<MetricsGaugeRefreshService> logger,
        TimeProvider? timeProvider = null) =>
        new(
            scopeFactory,
            metrics,
            logger,
            timeProvider ?? TimeProvider.System);

    public static MinnanoAvClient MinnanoAvClient(
        IHttpClientFactory httpClientFactory,
        IDbContextFactory<AppDbContext> dbFactory,
        ILogger<MinnanoAvClient>? logger = null,
        IChallengeSolverClient? challengeSolver = null,
        IConfiguration? configuration = null,
        ScrapeThrottle? throttle = null) =>
        new(
            httpClientFactory,
            dbFactory,
            logger ?? NullLogger<MinnanoAvClient>.Instance,
            challengeSolver ?? Substitute.For<IChallengeSolverClient>(),
            configuration ?? TestConfig.Empty,
            throttle ?? new ScrapeThrottle(TimeProvider.System),
            TimeProvider.System);

    public static MovieApexService MovieApexService(
        IDbContextFactory<AppDbContext> dbFactory,
        IApexMediaService? apexMedia = null,
        IClipTagSyncService? clipTags = null,
        IApexPlaybackSettingsService? playbackSettings = null,
        ClipActorRefreshSignal? clipActors = null) =>
        new(
            dbFactory,
            apexMedia ?? Substitute.For<IApexMediaService>(),
            clipTags ?? Substitute.For<IClipTagSyncService>(),
            playbackSettings ?? StandIns.DefaultApexWindow(),
            clipActors ?? new ClipActorRefreshSignal(),
            TimeProvider.System);

    public static MovieBulkEditService MovieBulkEditService(
        IDbContextFactory<AppDbContext> dbFactory,
        ITagService tags,
        MovieChangeNotifier? movieChangeNotifier = null,
        TimeProvider? timeProvider = null) =>
        new(
            dbFactory,
            tags,
            movieChangeNotifier ?? MovieChangeNotifier(),
            timeProvider ?? TimeProvider.System);

    public static MovieChangeNotifier MovieChangeNotifier(ILogger<MovieChangeNotifier>? logger = null) =>
        new(logger ?? NullLogger<MovieChangeNotifier>.Instance);

    public static MovieCleanupService MovieCleanupService(
        IDbContextFactory<AppDbContext> dbFactory,
        ILibraryFolderResolver folderResolver,
        MovieChangeNotifier? movieChangeNotifier = null,
        IMovieCleanupSessionTracker? sessionTracker = null,
        IActorImageCacheService? actorImageCache = null,
        IActorPhotoService? actorPhotos = null,
        IMovieCoverCropCache? coverCrops = null,
        DatabaseMaintenanceGate? maintenanceGate = null,
        IVideoRepairJobTracker? videoJobs = null) =>
        new(
            dbFactory,
            folderResolver,
            movieChangeNotifier ?? MovieChangeNotifier(),
            sessionTracker ?? new MovieCleanupSessionTracker(TimeProvider.System),
            actorImageCache ?? Substitute.For<IActorImageCacheService>(),
            actorPhotos ?? Substitute.For<IActorPhotoService>(),
            coverCrops ?? Substitute.For<IMovieCoverCropCache>(),
            maintenanceGate ?? new DatabaseMaintenanceGate(),
            videoJobs ?? Substitute.For<IVideoRepairJobTracker>(),
            TimeProvider.System);

    public static MovieCleanupSessionTracker MovieCleanupSessionTracker(TimeProvider? timeProvider = null) =>
        new(timeProvider ?? TimeProvider.System);

    public static MovieCoverCropService MovieCoverCropService(
        IDbContextFactory<AppDbContext> dbFactory,
        ILibraryFolderResolver folderResolver,
        ILocalLibraryClient localLibraryClient,
        IMovieLocalRefreshService localRefresh,
        ILocalImageCache imageCache,
        IImageCacheMaintenanceService cacheMaintenance,
        IHttpClientFactory httpClientFactory,
        ImageUploadSettings? uploadSettings = null,
        MovieChangeNotifier? movieChangeNotifier = null,
        ILogger<MovieCoverCropService>? logger = null,
        IObjectStoreProvider? stores = null,
        DatabaseMaintenanceGate? maintenanceGate = null) =>
        new(
            dbFactory,
            folderResolver,
            localLibraryClient,
            localRefresh,
            imageCache,
            MovieCoverCropCache(dbFactory, imageCache, stores),
            cacheMaintenance,
            httpClientFactory,
            uploadSettings ?? ImageUploadSettings.Default,
            movieChangeNotifier ?? MovieChangeNotifier(),
            logger ?? NullLogger<MovieCoverCropService>.Instance,
            maintenanceGate ?? new DatabaseMaintenanceGate(),
            TimeProvider.System);

    public static MovieDetailQueryService MovieDetailQueryService(IDbContextFactory<AppDbContext> dbFactory, IMediaServerClient? mediaServer = null) =>
        new(dbFactory, mediaServer ?? StandIns.NoMediaServer(), TimeProvider.System);

    public static MovieDiscoveryService MovieDiscoveryService(
        IEnumerable<IStudioDiscoverySource> sources,
        IDbContextFactory<AppDbContext> dbFactory,
        IMovieAddService movieAddService,
        TimeProvider timeProvider,
        ILogger<MovieDiscoveryService>? logger = null) =>
        new(
            sources,
            dbFactory,
            movieAddService,
            timeProvider,
            logger ?? NullLogger<MovieDiscoveryService>.Instance);

    public static MovieExtraFanartService MovieExtraFanartService(
        IDbContextFactory<AppDbContext> dbFactory,
        ILibraryFolderResolver folderResolver,
        ILocalLibraryClient localLibraryClient,
        IMovieLocalRefreshService localRefresh,
        ILocalImageCache imageCache,
        IHttpClientFactory httpClientFactory,
        ImageUploadSettings? uploadSettings = null,
        ILogger<MovieExtraFanartService>? logger = null,
        DatabaseMaintenanceGate? maintenanceGate = null) =>
        new(
            dbFactory,
            folderResolver,
            localLibraryClient,
            localRefresh,
            imageCache,
            httpClientFactory,
            uploadSettings ?? ImageUploadSettings.Default,
            logger ?? NullLogger<MovieExtraFanartService>.Instance,
            maintenanceGate ?? new DatabaseMaintenanceGate());

    public static MovieExtraFanartStillsService MovieExtraFanartStillsService(
        IDbContextFactory<AppDbContext> dbFactory,
        ILibraryFolderResolver folderResolver,
        ILocalLibraryClient localLibraryClient,
        IFfmpegClient ffmpegClient,
        IMovieExtraFanartService extraFanartService,
        ILogger<MovieExtraFanartStillsService> logger,
        ImageUploadSettings? uploadSettings = null,
        DatabaseMaintenanceGate? maintenanceGate = null) =>
        new(
            dbFactory,
            folderResolver,
            localLibraryClient,
            ffmpegClient,
            extraFanartService,
            logger,
            uploadSettings ?? ImageUploadSettings.Default,
            maintenanceGate ?? new DatabaseMaintenanceGate());

    public static MovieFilterNavigationState MovieFilterNavigationState(TimeProvider? timeProvider = null) =>
        new(timeProvider ?? TimeProvider.System);

    public static MovieGridQueryService MovieGridQueryService(IDbContextFactory<AppDbContext> dbFactory, MovieLibraryOptionsCache? optionsCache = null) =>
        new(dbFactory, optionsCache ?? new MovieLibraryOptionsCache(TimeProvider.System, MovieChangeNotifier()), LibraryCodeMatcher(dbFactory), TimeProvider.System);

    public static LibraryCodeMatcher LibraryCodeMatcher(IDbContextFactory<AppDbContext> dbFactory) =>
        new(new R18DevLibrarySnapshotCache(dbFactory, TimeProvider.System, MovieChangeNotifier()));

    public static SearchService SearchService(IDbContextFactory<AppDbContext> dbFactory) => new(dbFactory, LibraryCodeMatcher(dbFactory));

    public static MovieHighlightService MovieHighlightService(
        IDbContextFactory<AppDbContext> dbFactory,
        IHighlightMediaService? highlightMedia = null,
        IClipTagSyncService? clipTags = null,
        ClipActorRefreshSignal? clipActors = null) =>
        new(
            dbFactory,
            highlightMedia ?? StandIns.HighlightMedia(),
            clipTags ?? Substitute.For<IClipTagSyncService>(),
            clipActors ?? new ClipActorRefreshSignal(),
            TimeProvider.System);

    public static LibraryStatisticsService LibraryStatisticsService(
        IDbContextFactory<AppDbContext> dbFactory,
        ILibraryFolderResolver folders,
        TimeProvider? time = null,
        LibraryStatisticsCache? cache = null) =>
        new(
            dbFactory,
            folders,
            MovieSceneService(dbFactory),
            MovieHighlightService(dbFactory),
            MovieApexService(dbFactory),
            cache ?? new LibraryStatisticsCache(time ?? TimeProvider.System),
            time ?? TimeProvider.System);

    public static MovieSceneService MovieSceneService(
        IDbContextFactory<AppDbContext> dbFactory,
        ISceneMediaService? sceneMedia = null,
        IClipTagSyncService? clipTags = null,
        ClipActorRefreshSignal? clipActors = null,
        SceneEditLock? editLock = null) =>
        new(
            dbFactory,
            sceneMedia ?? StandIns.SceneMedia(),
            clipTags ?? Substitute.For<IClipTagSyncService>(),
            clipActors ?? new ClipActorRefreshSignal(),
            editLock ?? new SceneEditLock(),
            TimeProvider.System);

    public static MovieService MovieService(
        IDbContextFactory<AppDbContext> dbFactory,
        MovieChangeNotifier? movieChangeNotifier = null,
        INfoSyncService? nfoSyncService = null,
        IJavinizerClient? javinizerClient = null,
        IMainVideoChangeHandler? mainVideoChanged = null,
        ILibraryFolderResolver? folderResolver = null,
        ILocalNfoStore? nfoStore = null,
        IActorImageCacheService? actorImageCache = null,
        IActorPhotoService? actorPhotos = null,
        IMovieCoverCropCache? coverCrops = null,
        DatabaseMaintenanceGate? maintenanceGate = null,
        TimeProvider? timeProvider = null,
        IVideoRepairJobTracker? videoJobs = null) =>
        new(
            dbFactory,
            movieChangeNotifier ?? MovieChangeNotifier(),
            nfoSyncService ?? StandIns.NfoSync(),
            javinizerClient ?? StandIns.NoJavinizer(),
            mainVideoChanged ?? Substitute.For<IMainVideoChangeHandler>(),
            folderResolver ?? StandIns.NoLocalLibrary(),
            nfoStore ?? StandIns.NoLocalLibrary(),
            actorImageCache ?? Substitute.For<IActorImageCacheService>(),
            actorPhotos ?? Substitute.For<IActorPhotoService>(),
            coverCrops ?? Substitute.For<IMovieCoverCropCache>(),
            maintenanceGate ?? new DatabaseMaintenanceGate(),
            videoJobs ?? Substitute.For<IVideoRepairJobTracker>(),
            timeProvider ?? TimeProvider.System);

    public static NewMovieArtworkWorker NewMovieArtworkWorker(
        IServiceScopeFactory scopeFactory,
        NewMovieArtworkSignal signal,
        ILogger<NewMovieArtworkWorker> logger,
        TimeSpan? retryDelay = null,
        DatabaseMaintenanceGate? maintenanceGate = null) =>
        new(
            scopeFactory,
            signal,
            logger,
            maintenanceGate ?? new DatabaseMaintenanceGate(),
            retryDelay);

    public static NfoDriftCheckQueue NfoDriftCheckQueue(
        IServiceScopeFactory scopeFactory,
        ILogger<NfoDriftCheckQueue> logger,
        DatabaseMaintenanceGate? maintenanceGate = null) =>
        new(
            scopeFactory,
            logger,
            maintenanceGate ?? new DatabaseMaintenanceGate());

    public static QBittorrentSyncTask QBittorrentSyncTask(
        IQBittorrentClient qBittorrentClient,
        IDbContextFactory<AppDbContext> dbFactory,
        TorrentChangeNotifier changeNotifier,
        TimeProvider? timeProvider = null,
        ITorrentSortService? torrentSortService = null,
        TorrentSyncMemory? memory = null,
        QBittorrentReachability? reachability = null,
        ILogger<QBittorrentSyncTask>? logger = null) =>
        new(
            qBittorrentClient,
            dbFactory,
            changeNotifier,
            torrentSortService ?? Substitute.For<ITorrentSortService>(),
            memory ?? new TorrentSyncMemory(),
            reachability ?? new QBittorrentReachability(),
            timeProvider ?? TimeProvider.System,
            logger ?? NullLogger<QBittorrentSyncTask>.Instance);

    public static R18DevLibrarySnapshotCache R18DevLibrarySnapshotCache(
        IDbContextFactory<AppDbContext> dbFactory,
        TimeProvider timeProvider,
        MovieChangeNotifier? changeNotifier = null) =>
        new(
            dbFactory,
            timeProvider,
            changeNotifier ?? MovieChangeNotifier());

    public static SceneChapterWriteService SceneChapterWriteService(
        IDbContextFactory<AppDbContext> dbFactory,
        ILibraryFolderResolver folderResolver,
        IMovieLocalRefreshService localRefresh,
        IFfmpegClient ffmpegClient,
        IVideoRepairJobTracker jobTracker,
        MovieChangeNotifier? movieChangeNotifier = null,
        ILogger<SceneChapterWriteService>? logger = null,
        LibraryStagingJournal? stagingJournal = null) =>
        new(
            dbFactory,
            folderResolver,
            localRefresh,
            ffmpegClient,
            jobTracker,
            movieChangeNotifier ?? MovieChangeNotifier(),
            logger ?? NullLogger<SceneChapterWriteService>.Instance,
            stagingJournal ?? LibraryStagingJournal());

    public static SceneDetectionService SceneDetectionService(
        IDbContextFactory<AppDbContext> dbFactory,
        ILibraryFolderResolver folderResolver,
        IFfmpegClient ffmpegClient,
        IVideoRepairJobTracker jobTracker,
        IMovieSceneService sceneService,
        ILogger<SceneDetectionService>? logger = null) =>
        new(
            dbFactory,
            folderResolver,
            ffmpegClient,
            jobTracker,
            sceneService,
            logger ?? NullLogger<SceneDetectionService>.Instance);

    public static SceneMediaQueue SceneMediaQueue(
        IServiceScopeFactory scopeFactory,
        ILogger<SceneMediaQueue> logger,
        TimeProvider? timeProvider = null,
        DatabaseMaintenanceGate? maintenanceGate = null) =>
        new(
            scopeFactory,
            logger,
            timeProvider ?? TimeProvider.System,
            maintenanceGate ?? new DatabaseMaintenanceGate());

    public static SceneWallQueryService SceneWallQueryService(
        IDbContextFactory<AppDbContext> dbFactory,
        IMovieSceneService sceneService,
        IHighlightMediaService? highlightMedia = null,
        IMovieApexService? apexService = null,
        IMovieHighlightService? highlightService = null,
        SceneWallOptionsCache? optionsCache = null) =>
        new(
            dbFactory,
            sceneService,
            highlightMedia ?? StandIns.HighlightMedia(),
            apexService ?? MovieApexService(dbFactory),
            highlightService ?? MovieHighlightService(dbFactory),
            optionsCache ?? new SceneWallOptionsCache(TimeProvider.System, MovieChangeNotifier()),
            TimeProvider.System);

    public static ScheduledTaskChangeNotifier ScheduledTaskChangeNotifier(ILogger<ScheduledTaskChangeNotifier>? logger = null) =>
        new(logger ?? NullLogger<ScheduledTaskChangeNotifier>.Instance);

    public static ScheduledTaskRunner ScheduledTaskRunner(
        IDbContextFactory<AppDbContext> dbFactory,
        JavbuddyMetrics metrics,
        ScheduledTaskChangeNotifier changeNotifier,
        ScheduledTaskCancellationRegistry cancellationRegistry,
        ScheduledTaskRunTracker tracker,
        ILogger<ScheduledTaskRunner> logger,
        DatabaseMaintenanceGate? maintenanceGate = null) =>
        new(
            dbFactory,
            metrics,
            changeNotifier,
            cancellationRegistry,
            tracker,
            logger,
            maintenanceGate ?? new DatabaseMaintenanceGate(),
            TimeProvider.System);

    public static TagRuleService TagRuleService(IDbContextFactory<AppDbContext> dbFactory, ClipActorRefreshSignal? clipActors = null) =>
        new(dbFactory, clipActors ?? new ClipActorRefreshSignal());

    public static TagService TagService(
        IDbContextFactory<AppDbContext> dbFactory,
        INfoSyncService nfoSyncService,
        INfoDriftCheckQueue? driftChecks = null,
        ClipActorRefreshSignal? clipActors = null) =>
        new(
            dbFactory,
            nfoSyncService,
            driftChecks ?? Substitute.For<INfoDriftCheckQueue>(),
            clipActors ?? new ClipActorRefreshSignal(),
            TimeProvider.System);

    public static TaskActivityTracker TaskActivityTracker(ScheduledTaskChangeNotifier? changeNotifier = null, TimeProvider? timeProvider = null) =>
        new(changeNotifier ?? ScheduledTaskChangeNotifier(), timeProvider ?? TimeProvider.System);

    public static TorrentChangeNotifier TorrentChangeNotifier(ILogger<TorrentChangeNotifier>? logger = null) =>
        new(logger ?? NullLogger<TorrentChangeNotifier>.Instance);

    public static TorrentSortWizardState TorrentSortWizardState(
        ITorrentSortService torrentSortService,
        IDbContextFactory<AppDbContext> dbFactory,
        IConfiguration? configuration = null,
        IPathMappingService? pathMappingService = null,
        ILibraryFolderResolver? folderResolver = null,
        ISortPlanService? planService = null,
        ISortQueueService? sortQueue = null,
        IVrMergeJobTracker? vrMergeJobTracker = null,
        TaskActivityTracker? activities = null,
        TimeProvider? timeProvider = null,
        ISortEditorLookupService? sortEditorLookup = null,
        SortReadinessTracker? readiness = null,
        IAutomaticSortSettingsService? automaticSort = null,
        ILogger<TorrentSortWizardState>? logger = null) =>
        new(
            torrentSortService,
            planService ?? SortPageFixture.CreatePlanService(),
            sortQueue ?? Substitute.For<ISortQueueService>(),
            pathMappingService ?? SortPageFixture.CreatePathMapping(),
            folderResolver ?? Substitute.For<ITestLocalLibrary>(),
            dbFactory,
            configuration ?? TestConfig.Empty,
            vrMergeJobTracker ?? Substitute.For<IVrMergeJobTracker>(),
            activities ?? TaskActivityTracker(),
            timeProvider ?? TimeProvider.System,
            sortEditorLookup ?? NullSortEditorLookup.Instance,
            readiness ?? SortReadinessTracker(),
            automaticSort ?? new AutomaticSortSettingsService(dbFactory, configuration ?? TestConfig.Empty, TestServices.TorrentChangeNotifier()),
            logger ?? NullLogger<TorrentSortWizardState>.Instance);

    public static SortReadinessTracker SortReadinessTracker() => new(NullLogger<SortReadinessTracker>.Instance);

    public static TrickplayQueue TrickplayQueue(
        IServiceScopeFactory scopeFactory,
        TaskActivityTracker activities,
        TimeProvider timeProvider,
        ILogger<TrickplayQueue> logger,
        DatabaseMaintenanceGate? maintenanceGate = null) =>
        new(
            scopeFactory,
            activities,
            timeProvider,
            logger,
            maintenanceGate ?? new DatabaseMaintenanceGate());

    public static VideoRepairJobTracker VideoRepairJobTracker(
        TaskActivityTracker? activities = null,
        ILogger<VideoRepairJobTracker>? logger = null,
        BackgroundJobRunner? jobRunner = null) =>
        new(
            activities ?? TaskActivityTracker(),
            logger ?? NullLogger<VideoRepairJobTracker>.Instance,
            jobRunner ?? BackgroundJobRunner(),
            TimeProvider.System);

    public static VideoRepairService VideoRepairService(
        IDbContextFactory<AppDbContext> dbFactory,
        ILibraryFolderResolver folderResolver,
        IMovieLocalRefreshService localRefresh,
        IFfmpegClient ffmpegClient,
        IVideoRepairJobTracker jobTracker,
        MovieChangeNotifier? movieChangeNotifier = null,
        ILogger<VideoRepairService>? logger = null,
        LibraryStagingJournal? stagingJournal = null) =>
        new(
            dbFactory,
            folderResolver,
            localRefresh,
            ffmpegClient,
            jobTracker,
            movieChangeNotifier ?? MovieChangeNotifier(),
            logger ?? NullLogger<VideoRepairService>.Instance,
            stagingJournal ?? LibraryStagingJournal());

    public static VrMergeJobTracker VrMergeJobTracker(
        JavbuddyMetrics metrics,
        TaskActivityTracker? activities = null,
        BackgroundJobRunner? jobRunner = null,
        ILogger<VrMergeJobTracker>? logger = null) =>
        new(
            metrics,
            activities ?? TaskActivityTracker(),
            jobRunner ?? BackgroundJobRunner(),
            logger ?? NullLogger<VrMergeJobTracker>.Instance);

    public static VrMergeService VrMergeService(IFfmpegClient ffmpegClient, LibraryStagingJournal? stagingJournal = null) =>
        new(ffmpegClient, stagingJournal ?? LibraryStagingJournal());

    public static WizardSession WizardSession(TaskActivityTracker? activities = null) =>
        new(activities ?? TaskActivityTracker(), SortReadinessTracker());
}
