using System.Text.Json.Serialization;
using Javbuddy.Data;
using Javbuddy.Services.ActorEnrichment;
using Javbuddy.Services.ActorEnrichment.Sources;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Backups;
using Javbuddy.Services.ClipExport;
using Javbuddy.Services.DeoVr;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.HealthChecks;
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
using Javbuddy.Services.MovieDiscovery.Sources;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.SceneRemoval;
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
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.DataProtection;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Javbuddy.Startup;

/// <summary>Program.cs's service registrations, grouped by area; <see cref="AddJavbuddyServices"/> applies them all.</summary>
public static class ServiceRegistration
{
    /// <summary>Everything the app's container holds. ServiceRegistrationTests builds a container from it and resolves
    /// every service, so register a new one here or in one of the methods below, not in Program.cs.</summary>
    public static void AddJavbuddyServices(this WebApplicationBuilder builder)
    {
        // CircuitOptions' defaults (retain up to 100 disconnected circuits for 3 minutes each) assume many
        // concurrent users. A rendering exception is fatal to a circuit, and until its retention window
        // elapses a disconnected circuit keeps pinning its component tree and query results in memory. This
        // is a single-/few-user app, so bounding both numbers keeps stale tabs or a client-side bug from
        // accumulating dead circuits' memory, without hurting a real reconnect (a brief blip resolves in
        // well under 30s).
        builder.Services.AddRazorComponents()
            .AddInteractiveServerComponents(options =>
            {
                options.DisconnectedCircuitMaxRetained = 5;
                options.DisconnectedCircuitRetentionPeriod = TimeSpan.FromSeconds(30);
            });

        // Lets Movies.razor read its poster-display-options cookie during OnInitializedAsync (both the
        // prerendered request and the interactive circuit's own reconnect request carry it) instead of
        // waiting for a JS-interop round trip after the circuit connects.
        builder.Services.AddHttpContextAccessor();

        // Blazor Server's default circuit timeout (30s ClientTimeoutInterval / 15s KeepAliveInterval) is
        // tuned for a responsive server: a thread-pool hiccup during a long local-library scan (see
        // ThreadPool.SetMinThreads in Program.cs) can delay a keep-alive pong past it and silently dispose the
        // circuit, so it just stops receiving live updates. A more tolerant client timeout gives transient
        // load room to recover. KeepAliveInterval stays at its 15s default: the browser drops the connection
        // when it hears nothing from the server for its own 30s serverTimeout, and Microsoft's guidance is
        // that this be at least twice the keep-alive interval, so a longer interval would leave less slack
        // for the very stalls this is meant to ride out.
        //
        // MaximumReceiveMessageSize's default (32KB) also needs raising: a component that persists
        // prerendered state via PersistentComponentState hands it back as one protected, base64-encoded
        // message when the circuit starts, which inflates it well past its raw JSON (a page of 60 movies was
        // ~19KB raw, ~34KB encoded). SignalR rejects the oversized message before any component code runs,
        // so the circuit died on every reconnect with no server-side exception ("Connection disconnected ...
        // Server returned an error on close."). 128KB is headroom for real-world titles without being
        // unbounded.
        builder.Services.Configure<Microsoft.AspNetCore.SignalR.HubOptions>(options =>
        {
            options.ClientTimeoutInterval = TimeSpan.FromSeconds(60);
            options.MaximumReceiveMessageSize = 128 * 1024;
        });

        // Compresses the prerendered HTML document and other dynamic text responses —
        // static assets are already served pre-compressed by MapStaticAssets, which the middleware leaves
        // alone because they carry their own Content-Encoding. The default MIME list covers HTML/JSON/
        // text but not video, images or text/event-stream, so media streaming and range requests are
        // untouched; SignalR's WebSocket transport bypasses HTTP response bodies entirely. EnableForHttps
        // is a deliberate opt-in: BREACH needs an attacker able to inject chosen text into a response
        // alongside a secret and observe its size many times over, which is not a realistic threat for
        // this single-user self-hosted app.
        builder.Services.AddResponseCompression(options => options.EnableForHttps = true);

        // DataProtection keys default to an ephemeral path inside the container — every restart would
        // generate a fresh key ring and invalidate antiforgery tokens on any already-rendered page.
        // DataProtection:KeysPath (env "DataProtection__KeysPath") lets the container image point this
        // at the same persisted volume as the DB/image cache; unset (the local dev default) leaves the
        // framework's own default behavior untouched.
        var dataProtectionKeysPath = builder.Configuration["DataProtection:KeysPath"];
        if (!string.IsNullOrWhiteSpace(dataProtectionKeysPath))
        {
            builder.Services.AddDataProtection()
                .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath));
        }

        // Answers only to local or configured host names (AllowedHosts), before anything else sees the request.
        HostNameFilter.Register(builder.Services);

        // Believes X-Forwarded-Proto/Host/For only from a trusted reverse proxy (see ForwardedHeadersSetup).
        if (ForwardedHeadersSetup.IsEnabled(builder.Configuration))
        {
            builder.Services.AddOptions<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>()
                .Configure<ILoggerFactory>((options, loggers) =>
                    ForwardedHeadersSetup.Configure(options, builder.Configuration, loggers.CreateLogger(typeof(ForwardedHeadersSetup))));
        }

        // Database: SQLite (default, a file next to the app) or PostgreSQL, chosen with Database:Provider.
        var provider = JavbuddyDatabase.GetProvider(builder.Configuration);
        var connectionString = JavbuddyDatabase.GetConnectionString(builder.Configuration, provider);

        builder.Services.AddAppDbContextFactory(provider, connectionString, (sp, options) =>
        {
            if (provider == DatabaseProvider.Sqlite)
                options.AddInterceptors(new SqlitePragmaInterceptor());
            // Keeps the stored effective actors' stale flag in step with every tracked write.
            options.AddInterceptors(sp.GetRequiredService<ClipActorStaleInterceptor>());
            // Drops the Movies grid's and the Scenes page's cached filter options after a save that changes what they list.
            options.AddInterceptors(sp.GetRequiredService<LibraryFacetsInvalidationInterceptor>());
            // Has the downloads checked again that wait to know who an actor is, after a save that changes an alias.
            options.AddInterceptors(sp.GetRequiredService<ActorAliasChangeInterceptor>());
            // Says that maintenance is running when that's why a save got no lock; last, since it replaces the exception.
            if (provider == DatabaseProvider.Sqlite)
                options.AddInterceptors(new DatabaseMaintenanceInterceptor(sp.GetRequiredService<DatabaseMaintenanceGate>()));
        });

        builder.Services
            .AddJavbuddyHttpClients()
            .AddIntegrationAndMovieServices()
            .AddImageServices(builder.Configuration)
            .AddMetadataServices()
            .AddBackgroundServices()
            .AddJavbuddyApi(builder.Configuration)
            .AddJavbuddyObservability(builder.Configuration);
    }

    public static IServiceCollection AddJavbuddyHttpClients(this IServiceCollection services)
    {
        // Sent by every outgoing HttpClient registered below unless a specific call overrides it (a request
        // that already sets its own User-Agent header wins; ConfigureHttpClient below only fills in the
        // default for requests that didn't set one). Identifying the app is both good
        // practice (most of the APIs we talk to log/rate-limit by User-Agent) and needed outright by
        // APIs that reject the bare, blank default HttpClient sends when nothing is set.
        var defaultUserAgent = AppUserAgent.Value;

        // AddHttpClient(string.Empty), not the parameterless AddHttpClient() — the parameterless overload
        // only registers the factory infrastructure and returns IServiceCollection, not a builder; "" is
        // the actual name IHttpClientFactory uses for CreateClient() calls made with no name.
        services.AddHttpClient(string.Empty)
            .ConfigureHttpClient(client => client.DefaultRequestHeaders.UserAgent.ParseAdd(defaultUserAgent));
        // .NET's default HttpClient tries to auto-follow redirects to non-http(s) targets and throws
        // deep inside SocketsHttpHandler when it can't parse one as a host (e.g. a magnet: URI) rather
        // than just returning the 3xx response — used by TorrentGrabService to resolve a release's
        // download URL itself, manually following hops so it can stop at a magnet: redirect.
        // Its requests aren't logged: .NET masks a URL's query (Prowlarr's API key) in the log but not its path,
        // where a private tracker Prowlarr redirects to often has the user's passkey.
        services.AddHttpClient("NoRedirect")
            .RemoveAllLoggers()
            .ConfigureHttpClient(client => client.DefaultRequestHeaders.UserAgent.ParseAdd(defaultUserAgent))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        // QBittorrentClient authenticates every request with its API key (Authorization: Bearer) and needs no
        // cookies. UseCookies = false keeps the pooled handler, which IHttpClientFactory shares across
        // CreateClient() calls, from storing a cookie qBittorrent sets and replaying it on later requests.
        services.AddHttpClient("QBittorrent")
            .ConfigureHttpClient(client => client.DefaultRequestHeaders.UserAgent.ParseAdd(defaultUserAgent))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { UseCookies = false });
        // "Import image from URL" (actor portrait, movie cover, movie extrafanart) fetches a URL the user
        // pasted, and provider image downloads fetch URLs scraped or read from a local .nfo; its handler
        // refuses local and private addresses so neither can be used to reach the server itself or its
        // network (see PublicAddressGuard).
        services.AddHttpClient(RemoteImageDownloader.ImportClientName)
            .ConfigureHttpClient(client => client.DefaultRequestHeaders.UserAgent.ParseAdd(defaultUserAgent))
            .ConfigurePrimaryHttpMessageHandler(PublicAddressGuard.CreateHandler);
        // Remembers for a few minutes which remote covers couldn't be downloaded or decoded (see RemotePosterCropService).
        services.AddMemoryCache();
        services.AddSingleton<PrerenderHandover>();

        return services;
    }

    public static IServiceCollection AddIntegrationAndMovieServices(this IServiceCollection services)
    {
        services.AddScoped<IJavinizerClient, JavinizerClient>();
        services.AddScoped<IJavinizerDestinationAccessService, JavinizerDestinationAccessService>();
        services.AddScoped<IJavinizerLayoutProfileService, JavinizerLayoutProfileService>();
        services.AddScoped<IProwlarrClient, ProwlarrClient>();
        services.AddScoped<IReleaseSearchService, ReleaseSearchService>();
        services.AddSingleton<WantedReleaseOptionsCache>();
        services.AddSingleton<WantedReleaseNotifier>();
        services.AddScoped<IWantedReleaseService, WantedReleaseService>();
        services.AddScoped<IChallengeSolverClient, FlareSolverrClient>();
        services.AddScoped<IJellyfinClient, JellyfinClient>();
        services.AddSingleton<JellyfinLinkRemovals>();
        services.AddScoped<IJellyfinLinkService, JellyfinLinkService>();
        services.AddScoped<IMediaServerClient>(sp => sp.GetRequiredService<IJellyfinClient>());
        services.AddSingleton<LibraryFolderIndexCache>();
        services.AddSingleton<LocalLibraryRootPathsCache>();
        services.AddScoped<ILibraryFolderResolver, LibraryFolderResolver>();
        services.AddScoped<ILocalNfoStore, LocalNfoStore>();
        services.AddScoped<ILocalLibraryClient, LocalLibraryClient>();
        services.AddScoped<IMovieLocalRefreshService, MovieLocalRefreshService>();
        services.AddSingleton<MediaProbeGate>();
        services.AddScoped<IMediaInfoProber, MediaInfoProber>();
        services.AddScoped<IQBittorrentClient, QBittorrentClient>();
        services.AddScoped<ITorrentGrabService, TorrentGrabService>();
        services.AddScoped<ITorrentQueueService, TorrentQueueService>();
        services.AddScoped<ITorrentTakeoverService, TorrentTakeoverService>();
        services.AddScoped<ITorrentHistoryService, TorrentHistoryService>();
        services.AddScoped<ITorrentSortService, TorrentSortService>();
        services.AddScoped<ISortActorConflictService, SortActorConflictService>();
        services.AddScoped<ISortEditorLookupService, SortEditorLookupService>();
        services.AddTransient<TorrentSortWizardState>();
        services.AddScoped<ISortPlanService, SortPlanService>();
        services.AddScoped<IPathMappingService, PathMappingService>();
        services.AddSingleton<IFfmpegBinaryResolver, FfmpegBinaryResolver>();
        services.AddScoped<IFfmpegClient, FfmpegClient>();
        services.AddScoped<IVrMergeService, VrMergeService>();
        services.AddSingleton<IVrMergeJobTracker, VrMergeJobTracker>();
        services.AddSingleton<SortQueueSignal>();
        services.AddScoped<ISortQueueService, SortQueueService>();
        services.AddSingleton<SortReadinessTracker>();
        services.AddSingleton<ActorAliasChangeInterceptor>();
        services.AddSingleton<AutomaticSortMemory>();
        services.AddScoped<IAutomaticSortSettingsService, AutomaticSortSettingsService>();
        services.AddScoped<IAutomaticSortService, AutomaticSortService>();
        services.AddScoped<ISortReadinessService, SortReadinessService>();
        services.AddScoped<ISortQueueOverviewService, SortQueueOverviewService>();
        services.AddScoped<IVideoRepairService, VideoRepairService>();
        services.AddSingleton<IVideoRepairJobTracker, VideoRepairJobTracker>();
        // Journal of staging/backup files next to users' videos, so a run the process didn't survive
        // is cleaned up (original restored) on the next start.
        services.AddSingleton(sp => new LibraryStagingJournal(
            LibraryStagingJournal.ResolveDirectory(sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<IWebHostEnvironment>().ContentRootPath),
            sp.GetRequiredService<ILogger<LibraryStagingJournal>>(),
            sp.GetRequiredService<TimeProvider>()));
        services.AddHostedService<LibraryStagingRecoveryService>();
        // After the recovery, which removes what an interrupted merge left behind.
        services.AddHostedService<SortQueueWorker>();
        services.AddHostedService<SortReadinessWorker>();
        services.AddHostedService<AutomaticSortWorker>();
        services.AddSingleton<MovieAddLock>();
        services.AddSingleton<MovieAddLookups>();
        services.AddScoped<IMovieAddService, MovieAddService>();
        services.AddScoped<IMovieService, MovieService>();
        services.AddScoped<IMovieBulkEditService, MovieBulkEditService>();
        services.AddScoped<IDeletedMovieService, DeletedMovieService>();
        services.AddSingleton<SceneEditLock>();
        services.AddScoped<IMovieSceneService, MovieSceneService>();
        services.AddScoped<IMovieHighlightService, MovieHighlightService>();
        services.AddScoped<IApexPlaybackSettingsService, ApexPlaybackSettingsService>();
        services.AddScoped<IMovieApexService, MovieApexService>();
        services.AddScoped<IMovieClipService, MovieClipService>();
        services.AddScoped<IClipTagSyncService, ClipTagSyncService>();
        services.AddScoped<IClipTagInheritanceService, ClipTagInheritanceService>();
        services.AddScoped<IActorTagService, ActorTagService>();
        services.AddSingleton<ClipActorRefreshSignal>();
        services.AddSingleton<ClipActorStaleInterceptor>();
        services.AddSingleton<MovieLibraryOptionsCache>();
        services.AddSingleton<SceneWallOptionsCache>();
        services.AddSingleton<LibraryFacetsInvalidationInterceptor>();
        services.AddHostedService<ClipActorRefreshWorker>();
        services.AddSingleton<NfoDriftCheckQueue>();
        services.AddSingleton<INfoDriftCheckQueue>(sp => sp.GetRequiredService<NfoDriftCheckQueue>());
        services.AddHostedService(sp => sp.GetRequiredService<NfoDriftCheckQueue>());
        services.AddSingleton<NfoAutoResolveQueue>();
        services.AddSingleton<INfoAutoResolveQueue>(sp => sp.GetRequiredService<NfoAutoResolveQueue>());
        services.AddHostedService(sp => sp.GetRequiredService<NfoAutoResolveQueue>());
        services.AddScoped<INfoSettingsService, NfoSettingsService>();
        services.AddScoped<INfoHistoryService, NfoHistoryService>();
        services.AddScoped<ISceneChapterImportService, SceneChapterImportService>();
        services.AddScoped<ISceneMediaService, SceneMediaService>();
        services.AddScoped<IHighlightMediaService, HighlightMediaService>();
        services.AddScoped<IApexMediaService, ApexMediaService>();
        services.AddSingleton<ClipExportDownloads>();
        services.AddHostedService<ClipExportSweeper>();
        services.AddScoped<IClipExportService, ClipExportService>();
        services.AddScoped<IMovieClipMediaQueueService, MovieClipMediaQueueService>();
        services.AddScoped<IMainVideoChangeHandler, MainVideoChangeHandler>();
        services.AddScoped<ISceneChapterWriteService, SceneChapterWriteService>();
        services.AddScoped<ISceneRemovalFinisher, SceneRemovalFinisher>();
        services.AddScoped<ISceneRemovalService, SceneRemovalService>();
        services.AddScoped<ISceneDetectionService, SceneDetectionService>();
        services.AddScoped<ISceneWallQueryService, SceneWallQueryService>();
        services.AddSingleton<SceneMediaQueue>();
        services.AddHostedService(sp => sp.GetRequiredService<SceneMediaQueue>());
        services.AddScoped<IMovieGridQueryService, MovieGridQueryService>();
        services.AddScoped<IMovieRescanService, MovieRescanService>();
        services.AddScoped<IMovieStreamService, MovieStreamService>();
        services.AddScoped<IMovieSubtitleService, MovieSubtitleService>();
        services.AddSingleton<DeoVrEnabledCache>();
        services.AddScoped<IDeoVrSettingsService, DeoVrSettingsService>();
        services.AddScoped<IDeoVrGroupService, DeoVrGroupService>();
        services.AddScoped<IDeoVrService, DeoVrService>();
        services.AddScoped<IDeoVrTimelineService, DeoVrTimelineService>();
        services.AddScoped<IDeoVrThumbnailService, DeoVrThumbnailService>();
        // Durable data (actor images, cover crops, trickplay) lives in one object store under ObjectStore:Path, one
        // key prefix per area.
        services.AddSingleton<IObjectStoreProvider>(sp =>
        {
            var root = FileSystemObjectStore.ResolveRoot(sp.GetRequiredService<IConfiguration>(), sp.GetRequiredService<IWebHostEnvironment>().ContentRootPath);
            return new ObjectStoreProvider(new FileSystemObjectStore(root), root);
        });
        services.AddSingleton<ITrickplayStore, TrickplayStore>();
        services.AddScoped<ITrickplaySettingsService, TrickplaySettingsService>();
        services.AddScoped<ITrickplayService, TrickplayService>();
        services.AddScoped<IHighlightTrickplayService, HighlightTrickplayService>();
        services.AddScoped<ITrickplayGenerator, TrickplayGenerator>();
        services.AddScoped<ITrickplayTrigger, TrickplayTrigger>();
        services.AddSingleton<TrickplayQueue>();
        services.AddSingleton<TrickplayGenerationTracker>();
        services.AddHostedService(sp => sp.GetRequiredService<TrickplayQueue>());
        services.AddSingleton<IMovieCleanupSessionTracker, MovieCleanupSessionTracker>();
        services.AddScoped<IMovieCleanupService, MovieCleanupService>();
        services.AddScoped<IConnectionSettingsSaveService, ConnectionSettingsSaveService>();
        services.AddScoped<IConnectionStatusService, ConnectionStatusService>();
        services.AddScoped<ISystemStatusService, SystemStatusService>();
        services.AddSingleton<LibraryStatisticsCache>();
        services.AddScoped<ILibraryStatisticsService, LibraryStatisticsService>();
        services.AddScoped<IPlaybackHistoryService, PlaybackHistoryService>();
        services.AddSingleton<WatchHistoryEnabledCache>();
        services.AddScoped<IWatchHistorySettingsService, WatchHistorySettingsService>();
        services.AddScoped<IMovieDetailQueryService, MovieDetailQueryService>();
        services.AddScoped<ILibraryCodeMatcher, LibraryCodeMatcher>();
        services.AddScoped<ILibraryCodeStatusService, LibraryCodeStatusService>();
        services.AddScoped<IMovieLookupService, MovieLookupService>();
        services.AddScoped<IActorDetailQueryService, ActorDetailQueryService>();
        services.AddScoped<ISearchService, SearchService>();

        return services;
    }

    public static IServiceCollection AddImageServices(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<ILocalImageCache, LocalImageCache>();
        services.AddSingleton<InFlightImageConversions>();
        services.AddSingleton<MissingActorPortraits>();
        services.AddSingleton<ActorEditLock>();
        services.AddSingleton<ImageCacheSizeTracker>();
        services.AddHostedService<ImageCacheEvictionWorker>();
        services.AddSingleton(ImageUploadSettings.FromConfiguration(configuration));
        services.AddSingleton<IActorImageDataStore, ActorImageDataStore>();
        services.AddSingleton<IMovieCoverStore, MovieCoverStore>();
        services.AddScoped<ICacheOnlyImageCopier, CacheOnlyImageCopier>();
        services.AddScoped<ILocalImageCacheService, LocalImageCacheService>();
        services.AddScoped<IActorImageCacheService, ActorImageCacheService>();
        services.AddScoped<IActorPhotoService, ActorPhotoService>();

        return services;
    }

    public static IServiceCollection AddMetadataServices(this IServiceCollection services)
    {
        services.AddScoped<IR18DevSettingsService, R18DevSettingsService>();
        services.AddScoped<IR18DevDumpService, R18DevDumpService>();
        services.AddScoped<IMediaInfoSettingsService, MediaInfoSettingsService>();
        services.AddSingleton<ScrapeThrottle>();
        services.AddScoped<IMinnanoAvClient, MinnanoAvClient>();
        services.AddScoped<IMinnanoAvSettingsService, MinnanoAvSettingsService>();
        services.AddScoped<IActorMetadataSource, LocalActorMetadataSource>();
        services.AddScoped<IActorMetadataSource, MinnanoAvActorMetadataSource>();
        services.AddScoped<IActorEnrichmentService, ActorEnrichmentService>();
        // Each logo's size is the bundled PNG's own pixel size, so Discover can reserve its box.
        AddUpTimelyStudio("https://s1s1s1.com", "S1", new StudioLogo("/studio-logos/s1.png", 205, 161), "S1 NO.1 STYLE");
        AddUpTimelyStudio("https://moodyz.com", "Moodyz", new StudioLogo("/studio-logos/moodyz.png", 830, 660), "MOODYZ");
        AddUpTimelyStudio("https://kawaiikawaii.jp", "Kawaii", new StudioLogo("/studio-logos/kawaii.png", 200, 46), "kawaii");
        AddUpTimelyStudio("https://ideapocket.com", "IdeaPocket", new StudioLogo("/studio-logos/ideapocket.png", 209, 38), "Idea Pocket");
        AddUpTimelyStudio("https://attackers.net", "Attackers", new StudioLogo("/studio-logos/attackers.png", 416, 119), "Attackers");
        AddUpTimelyStudio("https://befreebe.com", "BeFree", new StudioLogo("/studio-logos/befree.png", 183, 52), "BeFree");
        AddUpTimelyStudio("https://bi-av.com", "ChijoHeaven", new StudioLogo("/studio-logos/chijoheaven.png", 276, 84), "Chijo Heaven");
        AddUpTimelyStudio("https://dasdas.jp", "Das", new StudioLogo("/studio-logos/das.png", 100, 80), "Das!");
        AddUpTimelyStudio("https://av-e-body.com", "E-Body", new StudioLogo("/studio-logos/ebody.png", 400, 157), "E-BODY");
        AddUpTimelyStudio("https://fitch-av.com", "Fitch", new StudioLogo("/studio-logos/fitch.png", 400, 194), "Fitch");
        AddUpTimelyStudio("https://hajimekikaku.com", "HajimeKikaku", new StudioLogo("/studio-logos/hajimekikaku.png", 183, 106), "Hajime Kikaku");
        AddUpTimelyStudio("https://hhh-av.com", "HHH", new StudioLogo("/studio-logos/hhh.png", 206, 106), "HHH Group");
        AddUpTimelyStudio("https://honnaka.jp", "Honnaka", new StudioLogo("/studio-logos/honnaka.png", 142, 91), "Honnaka");
        AddUpTimelyStudio("https://madonna-av.com", "Madonna", new StudioLogo("/studio-logos/madonna.png", 214, 78), "Madonna");
        AddUpTimelyStudio("https://mko-labo.net", "MkoLabo", new StudioLogo("/studio-logos/mkolabo.png", 407, 155), "M Girls' Lab");
        AddUpTimelyStudio("https://muku.tv", "Muku", new StudioLogo("/studio-logos/muku.png", 416, 149), "Muku");
        AddUpTimelyStudio("https://mvg.jp", "MVG", new StudioLogo("/studio-logos/mvg.png", 170, 120), "M's Video Group");
        AddUpTimelyStudio("https://oppai-av.com", "Oppai", new StudioLogo("/studio-logos/oppai.png", 285, 73), "OPPAI");
        AddUpTimelyStudio("https://premium-beauty.com", "Premium", new StudioLogo("/studio-logos/premium.png", 192, 40), "PREMIUM");
        AddUpTimelyStudio("https://rookie-av.jp", "Rookie", new StudioLogo("/studio-logos/rookie.png", 345, 235), "ROOKIE");
        AddUpTimelyStudio("https://tameikegoro.jp", "TameikeGoro", new StudioLogo("/studio-logos/tameikegoro.png", 400, 99), "Tameike Goro");
        AddUpTimelyStudio("https://wanz-factory.com", "Wanz", new StudioLogo("/studio-logos/wanz.png", 197, 50), "WANZ FACTORY");
        services.AddScoped<IStudioDiscoverySource, SodDiscoverySource>();
        services.AddScoped<IStudioDiscoverySource, DeepsDiscoverySource>();

        void AddUpTimelyStudio(string baseUrl, string sourceName, StudioLogo logo, string studio) =>
            services.AddScoped<IStudioDiscoverySource>(sp => new UpTimelyDiscoverySource(
                baseUrl,
                sourceName,
                logo,
                studio,
                sp.GetRequiredService<IHttpClientFactory>(),
                sp.GetRequiredService<ILogger<UpTimelyDiscoverySource>>()));
        services.AddScoped<IMovieDiscoveryService, MovieDiscoveryService>();
        services.AddSingleton<DiscoveryEnabledCache>();
        services.AddScoped<IDiscoverySettingsService, DiscoverySettingsService>();
        services.AddScoped<IActorDiscoveryService, ActorDiscoveryService>();
        services.AddScoped<IActorService, ActorService>();
        services.AddScoped<IActorMergeService, ActorMergeService>();
        services.AddScoped<IActorImportService, ActorImportService>();
        services.AddScoped<INfoSyncService, NfoSyncService>();
        services.AddScoped<ITagService, TagService>();
        services.AddScoped<ITagRuleService, TagRuleService>();
        services.AddScoped<IRemotePosterCropService, RemotePosterCropService>();
        services.AddScoped<IMovieCoverCropService, MovieCoverCropService>();
        services.AddScoped<IMovieCoverCropCache, MovieCoverCropCache>();
        services.AddScoped<IMovieExtraFanartService, MovieExtraFanartService>();
        services.AddScoped<IMovieExtraFanartStillsService, MovieExtraFanartStillsService>();
        services.AddScoped<IMoviePosterGenerationService, MoviePosterGenerationService>();
        services.AddScoped<INewMovieArtworkSettingsService, NewMovieArtworkSettingsService>();
        services.AddScoped<INewMovieArtworkService, NewMovieArtworkService>();
        services.AddSingleton<NewMovieArtworkSignal>();
        services.AddHostedService<NewMovieArtworkWorker>();
        services.AddScoped<IImageCacheMaintenanceService, ImageCacheMaintenanceService>();
        services.AddScoped<IDiskSpaceService, DiskSpaceService>();
        services.AddScoped<IR18DevDumpImporter, R18DevDumpImporter>();
        services.AddScoped<IR18DevDumpStore, R18DevDumpStore>();
        services.AddSingleton<R18DevLibrarySnapshotCache>();
        services.AddScoped<IR18DevReleaseBrowseService, R18DevReleaseBrowseService>();
        services.AddScoped<IActorFilmographyService, ActorFilmographyService>();
        services.AddScoped<IImageServingService, ImageServingService>();

        return services;
    }

    public static IServiceCollection AddBackgroundServices(this IServiceCollection services)
    {
        services.AddSingleton<MovieChangeNotifier>();
        services.AddSingleton<MovieFilterNavigationState>();
        services.AddSingleton<TorrentChangeNotifier>();
        services.AddSingleton<TorrentSyncMemory>();
        services.AddSingleton<TorrentTakeoverLock>();
        services.AddSingleton<ScheduledTaskChangeNotifier>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<TaskActivityTracker>();
        services.AddSingleton<DatabaseMaintenanceGate>();
        services.AddSingleton(TempFolders.FromEnvironment());
        // One after the other, the web server would stop first, and a video someone is watching keeps it waiting for the whole
        // shutdown time: background work would only be cancelled once no time is left to save its result.
        services.Configure<HostOptions>(options => options.ServicesStopConcurrently = true);
        // Application-owned execution for user-triggered jobs that must outlive their page;
        // hosted so shutdown cancels in-flight jobs and waits for them.
        services.AddSingleton<BackgroundJobRunner>();
        services.AddHostedService(sp => sp.GetRequiredService<BackgroundJobRunner>());
        services.AddSingleton<ScheduledTaskLauncher>();
        services.AddSingleton<ActorBatchEnrichmentLauncher>();
        services.AddSingleton<NfoDriftPushLauncher>();
        services.AddSingleton<TagLibraryPassLauncher>();
        services.AddSingleton<ActorDiscoveryLauncher>();
        services.AddSingleton<MovieDiscoveryLauncher>();
        services.AddSingleton<DiscoverDecisionSaver>();
        services.AddHostedService(sp => sp.GetRequiredService<DiscoverDecisionSaver>());
        services.AddSingleton<JavbuddyMetrics>();
        services.AddHostedService<MetricsGaugeRefreshService>();

        services.AddScoped<IScheduledTask, JellyfinLinkSyncTask>();
        services.AddScoped<IScheduledTask, ImageCacheTask>();
        services.AddSingleton<QBittorrentReachability>();
        services.AddScoped<IScheduledTask, QBittorrentSyncTask>();
        services.AddScoped<IScheduledTask, R18DevImportTask>();
        services.AddScoped<IScheduledTask, LibraryRescanTask>();
        services.AddScoped<IScheduledTask, MovieDiscoveryScanTask>();
        services.AddScoped<IScheduledTask, WantedReleaseSearchTask>();
        services.AddScoped<IScheduledTask, TrickplayBackfillTask>();
        services.AddScoped<IScheduledTask, LibraryMaintenanceTask>();
        services.AddScoped<IScheduledTask, DatabaseMaintenanceTask>();
        services.AddScoped<IScheduledTask, DatabaseBackupTask>();
        // Singletons: the backup lock must be shared by every circuit and the scheduler, and the scheduler asks
        // for the backup frequency every minute.
        services.AddSingleton(sp => BackupLocation.Resolve(sp.GetRequiredService<IConfiguration>()));
        services.AddSingleton<IBackupSettingsService, BackupSettingsService>();
        services.AddSingleton<IBackupService, BackupService>();
        services.AddSingleton<ScheduledTaskCancellationRegistry>();
        services.AddSingleton<ScheduledTaskRunTracker>();
        services.AddScoped<ScheduledTaskRunner>();
        services.AddScoped<IScheduledTaskOverviewService, ScheduledTaskOverviewService>();
        services.AddHostedService<ScheduledTaskHostedService>();

        return services;
    }

    /// <summary>The public API (/api/v1): its API-key scheme and the policy its route group requires, the task slugs
    /// and the OpenAPI document. The scheme is not the default one, so it authenticates only the API's own routes;
    /// Blazor pages and the media routes stay anonymous. Without Api:Key set nothing is mapped (see ApiEndpoints). The
    /// MCP server registers its own key scheme and policy (McpEndpoints.AddJavbuddyMcp).</summary>
    public static IServiceCollection AddJavbuddyApi(this IServiceCollection services, IConfiguration configuration)
    {
        // ASP.NET Core makes a lone registered scheme the default one, which would run the API-key handler on every
        // request (pages, media, DeoVR). This documented switch turns that off, so only the policies that name a
        // scheme ("Api" here, "Mcp" in AddJavbuddyMcp) ever run one.
        AppContext.SetSwitch("Microsoft.AspNetCore.Authentication.SuppressAutoDefaultScheme", true);
        services.AddAuthentication()
            .AddApiKey(ApiEndpoints.AuthenticationScheme, ApiEnvConfig.GetKey(configuration));
        services.AddAuthorizationBuilder()
            .AddPolicy(ApiEndpoints.AuthorizationPolicy, policy => policy
                .AddAuthenticationSchemes(ApiEndpoints.AuthenticationScheme)
                .RequireAuthenticatedUser());
        services.AddScoped<ApiTaskSlugs>();
        services.AddSingleton<SystemStatusCache>();
        services.AddSingleton<ApiHandoffCache>();
        // Lets the API branch's status-code pages and exception handler (Program.cs) write ProblemDetails.
        services.AddProblemDetails();
        // A minimal-API binding failure throws, so the API branch (ApiBindingErrors) can answer it as a field-level
        // ValidationProblem; Program.cs keeps it a bare 400 elsewhere.
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
        // A field a body's type doesn't have is refused, so a misspelled one can't pass for one left out (a mistyped
        // filter would select everything). These options are only the minimal APIs' own: of the app's routes, only the
        // API's read a JSON body, and the integration clients, stored JSON and MCP each have their own options.
        services.ConfigureHttpJsonOptions(options => options.SerializerOptions.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow);
        services.AddApiDocs();
        services.AddJavbuddyMcp(configuration);

        return services;
    }

    public static IServiceCollection AddJavbuddyObservability(this IServiceCollection services, IConfiguration configuration)
    {
        // Prometheus-format /metrics endpoint: built-in ASP.NET Core/HttpClient/runtime
        // instrumentation plus JavbuddyMetrics' own app-specific instruments (scheduled tasks, image
        // cache, library size, torrent grabs, VR merge jobs).
        // "Javbuddy" unless the standard OTEL_SERVICE_NAME or OTEL_RESOURCE_ATTRIBUTES say otherwise: the
        // environment detector runs after AddService, so its values win. Shared by traces and /metrics.
        var openTelemetry = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService("Javbuddy").AddEnvironmentVariableDetector());

        openTelemetry.WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddProcessInstrumentation()
                .AddMeter(JavbuddyMetrics.MeterName)
                // Built into EF Core itself (9.0+) via System.Diagnostics.Metrics — no separate NuGet
                // package needed, unlike OpenTelemetry.Instrumentation.EntityFrameworkCore (which only
                // does tracing, not metrics). Reports active DbContexts, queries, SaveChanges, compiled
                // query cache hit/miss, execution-strategy and optimistic-concurrency failures.
                .AddMeter("Microsoft.EntityFrameworkCore")
                .AddPrometheusExporter());

        // Traces, exported over OTLP. Off entirely (no spans are even created) unless an OTLP endpoint
        // is set, so dev runs and tests export nothing. Exporter, protocol and sampler are configured
        // through the standard OTEL_* environment variables.
        if (JavbuddyTracing.IsOtlpEndpointConfigured(configuration))
        {
            // Database spans always use the current OpenTelemetry conventions (db.system.name, db.namespace,
            // db.query.text, db.query.summary) rather than the deprecated db.statement set.
            // The EF instrumentation reads this straight from the process environment (not the app's
            // configuration) when its options are first built, so it's set there before that happens,
            // overriding any OTEL_SEMCONV_STABILITY_OPT_IN the deployment sets.
            Environment.SetEnvironmentVariable(JavbuddyTracing.SemconvOptInKey, JavbuddyTracing.SemconvOptIn);
            var tracesOverrides = JavbuddyTracing.ReadTracesExporterOverrides(configuration);

            // Names each interactive render's trace after its page; left at Blazor's default without tracing.
            services.AddScoped<IComponentActivator, TracingComponentActivator>();
            openTelemetry.WithTracing(tracing => tracing
                .AddAspNetCoreInstrumentation(options =>
                    options.Filter = http => JavbuddyTracing.ShouldTraceRequest(http.Request.Path.Value))
                .AddHttpClientInstrumentation()
                // Interactive Blazor work runs over the circuit's WebSocket rather than as HTTP requests. The
                // ASP.NET Core instrumentation also listens to the SignalR hub (an interactive render's queries
                // sit under its spans) and Blazor's component and circuit sources (EnableSignalRSupport and
                // EnableRazorComponentsSupport, both on by default), which make a click or a navigation its own
                // trace; BlazorTraceProcessor drops the hub's per-render acknowledgements.
                // SQL text is captured with its literals stripped. Parameter values are left out unless
                // OTEL_DOTNET_EXPERIMENTAL_EFCORE_ENABLE_TRACE_DB_QUERY_PARAMETERS=true.
                .AddEntityFrameworkCoreInstrumentation(options => options.EnrichWithIDbCommand = (activity, command) =>
                {
                    // The span name is {db.query.summary} by convention, so both are set together.
                    if (DbSpanNaming.SpanName(command.CommandText) is { } spanName)
                    {
                        activity.DisplayName = spanName;
                        activity.SetTag("db.query.summary", spanName);
                    }
                    if (DbSpanNaming.ParametersHash(command) is { } hash) activity.SetTag(DbSpanNaming.ParametersHashTag, hash);
                })
                .AddSource(JavbuddyTracing.SourceName)
                .AddProcessor(new BlazorTraceProcessor())
                // AddOtlpExporter reads the OTEL_EXPORTER_OTLP_* variables but not their TRACES_ overrides, which
                // a traces-only backend (e.g. VictoriaTraces, with its own traces path) needs.
                .AddOtlpExporter(tracesOverrides.ApplyTo));
        }

        // K8s liveness/readiness probes.
        services.AddHealthChecks()
            .AddCheck<DbHealthCheck>("db", failureStatus: null, tags: ["ready"], timeout: DbHealthCheck.Timeout);

        return services;
    }
}
