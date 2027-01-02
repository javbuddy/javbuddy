using Bunit;
using Javbuddy.Components.Pages;
using Javbuddy.Components.Pages.MovieDetailSections;
using Javbuddy.Components.Shared;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Tags;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages;

/// <summary>Smoke coverage for MovieDetail.razor post-Phase 2 (MovieService extraction) — renders
/// an existing movie and confirms the toolbar's status-toggle button drives the real MovieService
/// end to end (click → service → DB → reload).</summary>
public class MovieDetailTests : InteractiveBunitContext
{
    public MovieDetailTests() => Services.AddSingleton(ImageUploadSettings.Default);

    private readonly IPlaybackHistoryService history = Substitute.For<IPlaybackHistoryService>();
    private readonly ITestLocalLibrary localLibraryClient = Substitute.For<ITestLocalLibrary>();
    private readonly IMovieExtraFanartService extraFanartService = Substitute.For<IMovieExtraFanartService>();

    private TestDbContextFactory SetUpServices(
        IMovieCleanupService? cleanupService = null,
        IR18DevDumpStore? r18DevDumpStore = null,
        IImageServingService? imageServing = null,
        params Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[] interceptors)
    {
        var factory = TestDbContextFactory.ForComponents(interceptors);
        Services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        Services.AddSingleton(imageServing ?? Substitute.For<IImageServingService>());
        Services.AddSingleton<IMovieDetailQueryService>(TestServices.MovieDetailQueryService(factory));
        Services.AddSingleton<IR18DevSettingsService>(new R18DevSettingsService(factory, TestConfig.Empty, TimeProvider.System));
        Services.AddSingleton<IMovieSceneService>(TestServices.MovieSceneService(factory));
        Services.AddSingleton<IMovieHighlightService>(TestServices.MovieHighlightService(factory));
        Services.AddSingleton<IMovieApexService>(TestServices.MovieApexService(factory));
        Services.AddSingleton<IMovieClipService>(sp => new MovieClipService(factory, sp.GetRequiredService<IMovieSceneService>(), sp.GetRequiredService<IMovieHighlightService>(), sp.GetRequiredService<IMovieApexService>()));
        Services.AddSingleton<IActorTagService>(TestServices.ActorTagService(factory));
        Services.AddSingleton<IClipTagInheritanceService>(new ClipTagInheritanceService(factory));
        Services.AddSingleton(Substitute.For<ISceneChapterImportService>());
        Services.AddSingleton(Substitute.For<ISceneChapterWriteService>());
        Services.AddSingleton(Substitute.For<ISceneDetectionService>());
        var sceneMedia = Substitute.For<Javbuddy.Services.SceneMedia.ISceneMediaService>();
        var highlightMedia = Substitute.For<Javbuddy.Services.SceneMedia.IHighlightMediaService>();
        var apexMedia = Substitute.For<Javbuddy.Services.SceneMedia.IApexMediaService>();
        Services.AddSingleton(sceneMedia);
        Services.AddSingleton(highlightMedia);
        Services.AddSingleton(apexMedia);
        Services.AddSingleton(Substitute.For<Javbuddy.Services.ClipExport.IClipExportService>());
        var mediaQueue = TestServices.SceneMediaQueue(Substitute.For<IServiceScopeFactory>(), Microsoft.Extensions.Logging.Abstractions.NullLogger<Javbuddy.Services.SceneMedia.SceneMediaQueue>.Instance);
        var highlightTrickplay = Substitute.For<Javbuddy.Services.Trickplay.IHighlightTrickplayService>();
        Services.AddSingleton(mediaQueue);
        Services.AddSingleton(highlightTrickplay);
        Services.AddSingleton<Javbuddy.Services.SceneMedia.IMovieClipMediaQueueService>(new Javbuddy.Services.SceneMedia.MovieClipMediaQueueService(sceneMedia, highlightMedia, apexMedia, highlightTrickplay, mediaQueue));
        Services.AddSingleton(Substitute.For<IJavinizerClient>());
        var jellyfinClient = Substitute.For<IJellyfinClient>();
        jellyfinClient.GetWebUrlAsync("jf-item-42", "jf-srv-1", Arg.Any<CancellationToken>()).Returns("http://jellyfin/web");
        Services.AddSingleton(jellyfinClient);
        Services.AddSingleton(StreamServiceStubs.AllPlayable());
        Services.AddSingleton(Substitute.For<IMovieSubtitleService>());
        Services.AddSingleton(history);
        Services.AddSingleton(Substitute.For<ITrickplayService>());
        Services.AddSingleton(new TrickplayGenerationTracker());
        var dumpStore = r18DevDumpStore ?? Substitute.For<IR18DevDumpStore>();
        Services.AddSingleton(dumpStore);
        Services.AddSingleton<IR18DevReleaseBrowseService>(new R18DevReleaseBrowseService(new R18DevSettingsService(factory, TestConfig.Empty, TimeProvider.System), dumpStore, TestServices.R18DevLibrarySnapshotCache(factory, TimeProvider.System), TimeProvider.System));
        Services.AddSingleton(Substitute.For<IMovieAddService>());
        var nfoSync = Substitute.For<INfoSyncService>();
        nfoSync.CheckMovieNfoConflictAsync(Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(ci => new ActorNfoConflictCheckResult(ci.ArgAt<int>(0), "", false, null));
        Services.AddSingleton(nfoSync);
        Services.AddSingleton(Substitute.For<INfoHistoryService>());

        Services.AddSingleton<IMovieService>(TestServices.MovieService(factory, nfoSyncService: nfoSync, folderResolver: localLibraryClient, nfoStore: localLibraryClient));
        Services.AddSingleton<ITagService>(TestServices.TagService(factory, nfoSync));
        Services.AddSingleton<IActorService>(TestServices.ActorService(factory));
        Services.AddSingleton(Substitute.For<IActorDiscoveryService>());
        Services.AddSingleton(Substitute.For<IMovieRescanService>());
        Services.AddSingleton(cleanupService ?? Substitute.For<IMovieCleanupService>());
        Services.AddSingleton<ScheduledTaskChangeNotifier>();
        Services.AddSingleton(TimeProvider.System);
        Services.AddSingleton<TaskActivityTracker>();
        Services.AddSingleton(TestServices.MovieFilterNavigationState());
        Services.AddLogging();

        localLibraryClient.ListExtraFanartFileNamesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new List<string>());
        Services.AddLocalLibrary(localLibraryClient);
        Services.AddSingleton(extraFanartService);
        Services.AddSingleton(Substitute.For<IMovieExtraFanartStillsService>());
        Services.AddSingleton(Substitute.For<Javbuddy.Services.Images.IMoviePosterGenerationService>());

        // MovieDetail.razor always renders a child ProwlarrSearchModal once a movie is loaded.
        Services.AddSingleton(Substitute.For<ITorrentGrabService>());
        Services.AddSingleton(Substitute.For<IProwlarrClient>());
        Services.AddSingleton<IReleaseSearchService, ReleaseSearchService>();
        var cropService = Substitute.For<IMovieCoverCropService>();
        cropService.GetCropSourcesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new MovieCropSources("", null, []));
        Services.AddSingleton(cropService);

        Services.AddSingleton(Substitute.For<Javbuddy.Services.VideoRepair.IVideoRepairService>());
        Services.AddSingleton(Substitute.For<Javbuddy.Services.VideoRepair.IVideoRepairJobTracker>());
        Services.AddSingleton(Substitute.For<Javbuddy.Services.SceneRemoval.ISceneRemovalService>());
        var ffmpegResolver = Substitute.For<Javbuddy.Services.Ffmpeg.IFfmpegBinaryResolver>();
        ffmpegResolver.IsAvailable.Returns(true);
        Services.AddSingleton(ffmpegResolver);

        JSInterop.Mode = JSRuntimeMode.Loose;
        return factory;
    }

    [Fact]
    public void UnknownCode_ShowsNotFoundMessage()
    {
        using var factory = SetUpServices();

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ZZZ-999"));

        Assert.Contains("Movie not found", cut.Markup);
    }

    [Theory]
    [InlineData(MovieStatus.Missing, true, 1)]
    [InlineData(MovieStatus.Missing, false, 0)]
    [InlineData(MovieStatus.Got, true, 0)]
    public async Task OpeningAWantedMovie_MarksItsReleasesSeen_ButNotWhilePrerendering(MovieStatus status, bool interactive, int marked)
    {
        Interactive = interactive;
        using var factory = SetUpServices();
        var wantedReleases = Substitute.For<IWantedReleaseService>();
        Services.AddSingleton(wantedReleases);
        var movie = new Movie { Code = "ABC-123", Status = status };
        await factory.AddAsync(movie);

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".movie-detail-badges")));
        await wantedReleases.Received(marked).MarkSeenAsync(movie.Id, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AResumedCircuit_WhoseMovieWasDeleted_DoesNotOpenTheMetadataEditor_OnceItIsAddedAgain()
    {
        var dumpStore = Substitute.For<IR18DevDumpStore>();
        dumpStore.GetMovieByCodeAsync("MGMJ-077", Arg.Any<CancellationToken>())
            .Returns(new R18DevMovieDetail("MGMJ-077", "Preview Title", null, "Preview Description", null, 120,
                null, null, null, null, null, null, [], [], null, [], []));
        using var factory = SetUpServices(r18DevDumpStore: dumpStore);
        await factory.AddAsync(new R18DevSettings { Enabled = true });
        CircuitSnapshot.Of(("movie-metadata-open", "MGMJ-077")).Start(this);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "MGMJ-077"));
        cut.WaitForAssertion(() => Assert.Contains("Preview Title", cut.Markup));

        await factory.AddAsync(new Movie { Code = "MGMJ-077", Status = MovieStatus.Missing });
        await cut.InvokeAsync(() => cut.FindComponent<ProwlarrSearchModal>().Instance.OnMovieAdded.InvokeAsync(new MovieAddOutcome(new MovieAddResult(new Movie { Code = "MGMJ-077" }, true, null), null)));

        cut.WaitForAssertion(() => Assert.False(cut.FindComponent<MetadataEditorModal>().Instance.Show));
    }

    [Fact]
    public void ExistingMovie_RendersItsCode()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Missing });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Contains("ABC-123", cut.Markup);
        Assert.Contains("Mark as Got", cut.Markup);
        Assert.Empty(cut.FindAll(".movie-detail-poster-clickable"));
    }

    private string CreateLocalMovieFolder(string code)
    {
        var root = Path.Combine(Path.GetTempPath(), "javbuddy-tests-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, code);
        Directory.CreateDirectory(folder);
        localLibraryClient.ResolveMovieFolderPathAsync(code, Arg.Any<CancellationToken>()).Returns(folder);
        localLibraryClient.GetRootPathsAsync(Arg.Any<CancellationToken>()).Returns([root]);
        return folder;
    }

    [Fact]
    public void Delete_DeleteFilesToggle_DefaultsOff_AndLeavesFilesOnDisk()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Got });
        var folder = CreateLocalMovieFolder("ABC-123");
        File.WriteAllText(Path.Combine(folder, "ABC-123.mp4"), "video");
        try
        {
            var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
            cut.Find(".page-toolbar-btn-danger").Click();

            Assert.False(cut.Find(".movie-delete-files-toggle input").HasAttribute("checked"));
            Assert.Contains("Video files on disk are left alone.", cut.Find(".delete-confirm-backdrop").TextContent);
            Assert.Empty(cut.FindAll(".movie-delete-files-list"));

            cut.Find(".delete-confirm-confirm-btn").Click();

            cut.WaitForAssertion(() => Assert.EndsWith("/", Services.GetRequiredService<NavigationManager>().Uri));
            Assert.True(File.Exists(Path.Combine(folder, "ABC-123.mp4")));
            Assert.False(factory.CreateDbContext().Movies.Any());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(folder)!, recursive: true);
        }
    }

    [Fact]
    public void Delete_DeleteFilesToggle_ListsTheFilesAndDeletesTheFolder()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Got });
        var folder = CreateLocalMovieFolder("ABC-123");
        File.WriteAllText(Path.Combine(folder, "ABC-123.mp4"), new string('x', 2048));
        File.WriteAllText(Path.Combine(folder, "ABC-123.nfo"), new string('x', 1024));
        try
        {
            var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
            cut.Find(".page-toolbar-btn-danger").Click();
            cut.Find(".movie-delete-files-toggle input").Change(true);

            cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".movie-delete-files-list li").Count));
            var dialog = cut.Find(".delete-confirm-backdrop").TextContent;
            Assert.Contains("ABC-123.mp4", dialog);
            Assert.Contains("ABC-123.nfo", dialog);
            Assert.Contains("2 files, 3 KB freed", dialog);
            Assert.Contains("can't be undone", cut.Find(".movie-delete-files-warning").TextContent);
            Assert.Contains("its folder is deleted from disk", dialog);

            cut.Find(".delete-confirm-confirm-btn").Click();

            cut.WaitForAssertion(() => Assert.EndsWith("/", Services.GetRequiredService<NavigationManager>().Uri));
            Assert.False(Directory.Exists(folder));
            Assert.False(factory.CreateDbContext().Movies.Any());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(folder)!, recursive: true);
        }
    }

    [Fact]
    public void Delete_DeleteFilesFailure_ShowsTheErrorAndKeepsTheMovie()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Got });
        var folder = CreateLocalMovieFolder("ABC-123");
        // The folder resolves outside every configured root, so the guard refuses to delete it.
        localLibraryClient.GetRootPathsAsync(Arg.Any<CancellationToken>()).Returns(["/nonexistent-library-root"]);
        try
        {
            var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
            cut.Find(".page-toolbar-btn-danger").Click();
            cut.Find(".movie-delete-files-toggle input").Change(true);
            cut.WaitForElement(".movie-delete-files-error");

            cut.Find(".delete-confirm-confirm-btn").Click();

            cut.WaitForAssertion(() => Assert.Contains("Refusing to delete", cut.Find(".delete-confirm-backdrop .alert-danger").TextContent));
            Assert.True(Directory.Exists(folder));
            Assert.True(factory.CreateDbContext().Movies.Any());
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(folder)!, recursive: true);
        }
    }

    [Fact]
    public void BackButton_DefaultsToAllMovies()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Missing });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        var back = cut.Find(".page-toolbar a.page-toolbar-btn");
        Assert.Equal("/", back.GetAttribute("href"));
        Assert.Equal("All movies", back.TextContent.Trim());
    }

    [Fact]
    public void BackButton_ReturnsToTheActorPage_WhenOpenedFromActorDetail()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Missing });
        Services.GetRequiredService<NavigationManager>().NavigateTo("/movies/ABC-123?actor=Mikami%20Yua");

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        var back = cut.Find(".page-toolbar a.page-toolbar-btn");
        Assert.Equal("/actors/Mikami%20Yua", back.GetAttribute("href"));
        Assert.Equal("Mikami Yua", back.TextContent.Trim());
    }

    [Fact]
    public void ClickingMainPoster_OpensImageLightbox()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaSourceName = "Local" });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        var poster = cut.Find(".movie-detail-poster-clickable");
        Assert.Equal("Click to view large poster", poster.GetAttribute("title"));

        Assert.Empty(cut.FindAll(".image-lightbox-backdrop"));

        poster.Click();
        Assert.NotEmpty(cut.FindAll(".image-lightbox-backdrop"));

        // Opens jacket image first instead of cover thumbnail
        var img = cut.Find(".image-lightbox-image");
        Assert.Equal("/image-cache/ABC-123/fanart/full", img.GetAttribute("src"));
        Assert.Equal("Full jacket", cut.Find(".image-lightbox-badge").TextContent);

        // Can toggle back to poster
        var buttons = cut.FindAll("[aria-label='Image variant'] button");
        Assert.Equal(2, buttons.Count);
        buttons[1].Click(); // "Poster" button

        img = cut.Find(".image-lightbox-image");
        Assert.StartsWith("/image-cache/ABC-123/poster/full", img.GetAttribute("src") ?? "");
        Assert.Equal("Poster", cut.Find(".image-lightbox-badge").TextContent);

        cut.Find(".image-lightbox-close-btn").Click();
        Assert.Empty(cut.FindAll(".image-lightbox-backdrop"));
    }

    // The poster URL carries the poster's own version, so a changed cover gets a new URL instead
    // of the browser's cached old image, while an unchanged one keeps its URL.
    [Fact]
    public async Task MainPoster_UrlFollowsPosterVersion()
    {
        var imageServing = Substitute.For<IImageServingService>();
        const string first = "LEHV6nWB2yk8pyo0adR*.7kCMdnj", second = "LEHV6nWB2yk8pyo0adR*.7kCMdnk";
        imageServing.GetPosterVersionAsync("ABC-123", Arg.Any<CancellationToken>()).Returns("v1");
        using var factory = SetUpServices(imageServing: imageServing);
        await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaSourceName = "Local" });
        await factory.AddAsync(new CachedImage { Code = "ABC-123", Role = "poster", Variant = "thumb", BlurHash = first, UpdatedAt = new DateTime(2026, 1, 1) });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        var thumb = cut.Find("img.movie-detail-poster-thumb").GetAttribute("src");
        Assert.StartsWith("/image-cache/ABC-123/poster/thumb?v=", thumb);
        Assert.Equal("/image-cache/ABC-123/poster/full?v=v1", cut.Find(".movie-detail-poster img").GetAttribute("src"));
        Assert.Equal(first, cut.Find(".movie-detail-poster").GetAttribute("data-blurhash"));
        Assert.Equal("/image-cache/ABC-123/fanart/thumb", cut.Find("img.movie-detail-backdrop").GetAttribute("src"));

        imageServing.GetPosterVersionAsync("ABC-123", Arg.Any<CancellationToken>()).Returns("v2");
        using (var db = factory.CreateDbContext())
        {
            db.CachedImages.ExecuteUpdate(set => set.SetProperty(c => c.BlurHash, second).SetProperty(c => c.UpdatedAt, new DateTime(2026, 2, 1)));
        }
        await cut.InvokeAsync(() => cut.FindComponent<MovieCoverCropModal>().Instance.OnCoverChanged.InvokeAsync(new MovieCoverCropSaveResult(true)));

        Assert.Equal("/image-cache/ABC-123/poster/full?v=v2", cut.Find(".movie-detail-poster img").GetAttribute("src"));
        Assert.NotEqual(thumb, cut.Find("img.movie-detail-poster-thumb").GetAttribute("src"));
        Assert.Equal(second, cut.Find(".movie-detail-poster").GetAttribute("data-blurhash"));
    }

    [Fact]
    public void InterlacedMovie_RendersHeightWithInterlacedSuffixInDetailBadge()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", MediaWidth = 1920, MediaHeight = 1080, MediaScanType = "Interlaced" });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Contains(cut.FindAll(".movie-detail-badge"), badge => badge.TextContent.Trim() == "1080i");
    }

    [Fact]
    public void CastAvatars_LinkOnlyForTrackedActors()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor { FirstName = "Actor", LastName = "Tracked" };
            var movie = new Movie
            {
                Code = "ABC-123",
                Status = MovieStatus.Got,
                MetaActresses = "Tracked Actor, Untracked Actor",
            };
            db.AddRange(actor, movie);
            db.SaveChanges();
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
            db.SaveChanges();
        }

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        var linkedAvatar = cut.Find("a.movie-detail-cast-avatar");
        Assert.Equal("/actors/Tracked%20Actor", linkedAvatar.GetAttribute("href"));
        Assert.Equal("TA", linkedAvatar.TextContent.Trim());
        Assert.Single(cut.FindAll(".movie-detail-cast-item-tracked"));
        Assert.Single(cut.FindAll("div.movie-detail-cast-avatar"));
        Assert.DoesNotContain("movie-detail-cast-item-tracked", cut.Find("div.movie-detail-cast-avatar").ParentElement?.ClassName);
        Assert.Equal("UA", cut.Find("div.movie-detail-cast-avatar").TextContent.Trim());
    }

    [Fact]
    public void CastAge_ShowsAgeAtReleaseOnlyForTrackedActorsWithBirthDate()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext())
        {
            var withBirthDate = new Actor { FirstName = "Actor", LastName = "Dated", BirthDate = new DateTime(1993, 8, 16) };
            var withoutBirthDate = new Actor { FirstName = "Actor", LastName = "Undated" };
            var movie = new Movie
            {
                Code = "ABC-123",
                Status = MovieStatus.Got,
                MetaReleaseDate = new DateTime(2017, 8, 15),
                MetaActresses = "Dated Actor, Undated Actor, Untracked Actor",
            };
            db.AddRange(withBirthDate, withoutBirthDate, movie);
            db.SaveChanges();
            db.MovieActors.AddRange(
                new MovieActor { MovieId = movie.Id, ActorId = withBirthDate.Id },
                new MovieActor { MovieId = movie.Id, ActorId = withoutBirthDate.Id });
            db.SaveChanges();
        }

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        var age = Assert.Single(cut.FindAll(".movie-detail-cast-age"));
        Assert.Equal("Age 23", age.TextContent.Trim());
        Assert.Contains("Dated Actor", age.ParentElement!.TextContent);
    }

    [Fact]
    public void CastAvatars_ShowsWarningBadgeOnlyForUntrackedActors()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor { FirstName = "Actor", LastName = "Tracked" };
            var movie = new Movie
            {
                Code = "ABC-123",
                Status = MovieStatus.Got,
                MetaActresses = "Tracked Actor, Untracked Actor",
            };
            db.AddRange(actor, movie);
            db.SaveChanges();
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
            db.SaveChanges();
        }

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Single(cut.FindAll(".movie-detail-cast-warning-badge"));
        var badge = cut.Find(".movie-detail-cast-warning-badge");
        Assert.Equal("Not matched to a tracked actor", badge.GetAttribute("title"));
        Assert.Contains("Untracked Actor", badge.ParentElement?.NextElementSibling?.TextContent);
    }

    [Fact]
    public void CastAvatars_RendersImageWithVersion_WhenActorImageExists()
    {
        using var factory = SetUpServices();
        var updatedAt = new DateTime(2026, 4, 1, 12, 0, 0, DateTimeKind.Utc);
        using (var db = factory.CreateDbContext())
        {
            var actor = new Actor { FirstName = "Actor", LastName = "Tracked" };
            var movie = new Movie
            {
                Code = "ABC-123",
                Status = MovieStatus.Got,
                MetaActresses = "Tracked Actor",
            };
            db.AddRange(actor, movie);
            db.SaveChanges();
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
            db.ActorImages.Add(new ActorImage
            {
                ActorId = actor.Id,
                Variant = "thumb",
                SourceMovieCode = "ABC-123",
                StorageId = Guid.NewGuid(),
                UpdatedAt = updatedAt
            });
            db.SaveChanges();
        }

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        var img = cut.Find("a.movie-detail-cast-avatar img");
        Assert.NotNull(img);
        Assert.Contains($"/actor-image/", img.GetAttribute("src"));
        Assert.Contains($"?v={updatedAt.Ticks}", img.GetAttribute("src"));
    }

    [Fact]
    public void ClickingMarkAsGot_TogglesStatusViaMovieService_AndRerendersWithNewStatus()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Missing });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        var toggleButton = cut.FindAll("button").Single(b => b.TextContent.Contains("Mark as Got"));
        toggleButton.Click();

        Assert.Contains("Mark as Wanted", cut.Markup);

        using var readDb = factory.CreateDbContext();
        var movie = readDb.Movies.Single(m => m.Code == "ABC-123");
        Assert.Equal(MovieStatus.Got, movie.Status);
    }

    [Fact]
    public void ClickingFavorite_TogglesFavoriteViaMovieService()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123" });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        cut.FindAll("button.page-toolbar-btn").Single(b => b.TextContent.Trim() == "Favorite").Click();

        Assert.Contains("Favorited", cut.Find("button.page-toolbar-btn-favorite.active").TextContent);
        using (var readDb = factory.CreateDbContext())
        {
            Assert.True(readDb.Movies.Single(m => m.Code == "ABC-123").IsFavorite);
        }

        cut.FindAll("button.page-toolbar-btn").Single(b => b.TextContent.Trim() == "Favorited").Click();

        Assert.Empty(cut.FindAll("button.page-toolbar-btn-favorite"));
        using var finalDb = factory.CreateDbContext();
        Assert.False(finalDb.Movies.Single(m => m.Code == "ABC-123").IsFavorite);
    }

    [Fact]
    public void GenresAndStudio_RenderAsCleanLinks_AndClickingSetsFilterNavigationState()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext())
        {
            var drama = new Tag { Name = "Drama" };
            var bigTits = new Tag { Name = "Big Tits" };
            var movie = new Movie
            {
                Code = "ABC-123",
                Status = MovieStatus.Got,
                MetaStudio = "Attackers",
                MetaGenres = "Drama, Big Tits",
            };
            db.AddRange(drama, bigTits, movie);
            db.SaveChanges();
            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = drama.Id });
            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = bigTits.Id });
            db.SaveChanges();
        }

        var filterState = Services.GetRequiredService<MovieFilterNavigationState>();
        var nav = Services.GetRequiredService<NavigationManager>();
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        var buttons = cut.FindAll("button.movie-detail-badge");
        var studioButton = buttons.Single(b => b.TextContent.Trim() == "Attackers");
        var dramaButton = buttons.Single(b => b.TextContent.Trim() == "Drama");
        var bigTitsButton = buttons.Single(b => b.TextContent.Trim() == "Big Tits");

        Assert.NotNull(studioButton);
        Assert.NotNull(dramaButton);
        Assert.NotNull(bigTitsButton);

        studioButton.Click();
        Assert.Equal("Attackers", filterState.PendingAt(Services.GetRequiredService<NavigationManager>())?.Studio);
        Assert.Null(filterState.PendingAt(Services.GetRequiredService<NavigationManager>())?.Genre);
        Assert.Equal("/", new Uri(nav.Uri).AbsolutePath);

        dramaButton = cut.FindAll("button.movie-detail-badge").Single(b => b.TextContent.Trim() == "Drama");
        dramaButton.Click();
        Assert.Null(filterState.PendingAt(Services.GetRequiredService<NavigationManager>())?.Studio);
        Assert.Equal("Drama", filterState.PendingAt(Services.GetRequiredService<NavigationManager>())?.Genre);
        Assert.Equal("/", new Uri(nav.Uri).AbsolutePath);
    }

    [Fact]
    public void NeedsReviewTag_ShowsWarningBadge_ButNotForApprovedTag()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext())
        {
            var pending = new Tag { Name = "Pending Discovery", NeedsReview = true };
            var approved = new Tag { Name = "Approved", NeedsReview = false };
            var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaGenres = "Pending Discovery, Approved" };
            db.AddRange(pending, approved, movie);
            db.SaveChanges();
            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = pending.Id });
            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = approved.Id });
            db.SaveChanges();
        }

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Single(cut.FindAll(".movie-detail-badge-flagged"));
        var badge = cut.Find(".movie-detail-badge-flagged");
        Assert.Equal("Not yet approved in the tag library", badge.GetAttribute("title"));
        Assert.Contains("Pending Discovery", badge.TextContent);
    }

    [Fact]
    public void EditTags_TogglingRevealsRemoveButtons_AndSearchAddsExistingCatalogTag()
    {
        using var factory = SetUpServices();
        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var drama = new Tag { Name = "Drama" };
            var solo = new Tag { Name = "Solo" };
            var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaGenres = "Drama" };
            db.AddRange(drama, solo, movie);
            db.SaveChanges();
            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = drama.Id });
            db.SaveChanges();
            movieId = movie.Id;
        }

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Empty(cut.FindAll(".movie-detail-tag-remove-btn"));

        cut.Find("button.movie-detail-edit-tags-btn").Click();
        Assert.Single(cut.FindAll(".movie-detail-tag-remove-btn"));

        var searchInput = cut.Find("input.tag-search-input");
        searchInput.Input("Solo");

        var candidate = cut.WaitForElement(".tag-search-candidate");
        Assert.Equal("Solo", candidate.TextContent.Trim());
        candidate.Click();

        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button.movie-detail-badge"), b => b.TextContent.Trim() == "Solo"));

        using var verifyDb = factory.CreateDbContext();
        Assert.Equal(2, verifyDb.MovieTags.Count(mt => mt.MovieId == movieId));
    }

    [Fact]
    public void EditTags_SearchResults_ExcludeTagsNotYetApproved()
    {
        using var factory = SetUpServices();
        var pending = new Tag { Name = "Solowork", NeedsReview = true };
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got };
        factory.AddRange(pending, movie);

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        cut.Find("button.movie-detail-edit-tags-btn").Click();

        var searchInput = cut.Find("input.tag-search-input");
        searchInput.Input("Solo");

        Assert.Empty(cut.FindAll(".tag-search-candidate"));
    }

    [Fact]
    public void EditTags_RemoveButtonUnlinksTag()
    {
        using var factory = SetUpServices();
        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var drama = new Tag { Name = "Drama" };
            var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaGenres = "Drama" };
            db.AddRange(drama, movie);
            db.SaveChanges();
            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = drama.Id });
            db.SaveChanges();
            movieId = movie.Id;
        }

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        cut.Find("button.movie-detail-edit-tags-btn").Click();
        cut.Find(".movie-detail-tag-remove-btn").Click();

        // Removing takes the tag catalog's process-wide lock, which a test running in parallel can hold.
        cut.WaitForAssertion(() => Assert.DoesNotContain(cut.FindAll("button.movie-detail-badge"), b => b.TextContent.Trim() == "Drama"));

        using var verifyDb = factory.CreateDbContext();
        Assert.Empty(verifyDb.MovieTags.Where(mt => mt.MovieId == movieId));
    }

    [Fact]
    public void EditCast_TogglingRevealsRemoveButtons_AndSearchAddsTrackedActor()
    {
        using var factory = SetUpServices();
        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var mikami = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var hatano = new Actor { FirstName = "Yui", LastName = "Hatano" };
            var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaActresses = "Mikami Yua" };
            db.AddRange(mikami, hatano, movie);
            db.SaveChanges();
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = mikami.Id });
            db.SaveChanges();
            movieId = movie.Id;
        }

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Empty(cut.FindAll(".movie-detail-cast-remove-btn"));

        cut.Find("button.movie-detail-edit-cast-btn").Click();
        Assert.Single(cut.FindAll(".movie-detail-cast-remove-btn"));

        var searchInput = cut.Find("input.cast-search-input");
        searchInput.Input("Hatano");

        var candidate = cut.WaitForElement(".cast-search-candidate");
        Assert.Single(candidate.QuerySelectorAll(".cast-search-avatar"));
        Assert.Equal("Hatano Yui", candidate.QuerySelector("span:not(.cast-search-avatar)")!.TextContent.Trim());
        candidate.Click();

        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".movie-detail-cast-name"), n => n.TextContent.Trim() == "Hatano Yui"));

        using var verifyDb = factory.CreateDbContext();
        Assert.Equal(2, verifyDb.MovieActors.Count(ma => ma.MovieId == movieId));
    }

    [Fact]
    public void EditCast_SearchResults_ExcludeActorsAlreadyOnTheMovie()
    {
        using var factory = SetUpServices();
        using (var db = factory.CreateDbContext())
        {
            var mikami = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaActresses = "Mikami Yua" };
            db.AddRange(mikami, movie);
            db.SaveChanges();
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = mikami.Id });
            db.SaveChanges();
        }

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        cut.Find("button.movie-detail-edit-cast-btn").Click();

        var searchInput = cut.Find("input.cast-search-input");
        searchInput.Input("Mikami");

        Assert.Empty(cut.FindAll(".cast-search-candidate"));
    }

    [Fact]
    public void EditCast_UnmatchedCastEntry_HasRemoveButton_AndRemovesActor()
    {
        using var factory = SetUpServices();
        var movieId = factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaActresses = "Unknown Person" }).Id;

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        Assert.Empty(cut.FindAll(".movie-detail-cast-remove-btn"));
        Assert.Single(cut.FindAll(".movie-detail-cast-warning-badge"));

        cut.Find("button.movie-detail-edit-cast-btn").Click();

        Assert.Contains(cut.FindAll(".movie-detail-cast-name"), n => n.TextContent.Trim() == "Unknown Person");
        var removeBtn = Assert.Single(cut.FindAll(".movie-detail-cast-remove-btn"));
        Assert.Equal("Remove Unknown Person", removeBtn.GetAttribute("aria-label"));
        Assert.Empty(cut.FindAll(".movie-detail-cast-warning-badge"));

        removeBtn.Click();

        Assert.DoesNotContain(cut.FindAll(".movie-detail-cast-name"), n => n.TextContent.Trim() == "Unknown Person");

        using var verifyDb = factory.CreateDbContext();
        var reloaded = verifyDb.Movies.Find(movieId);
        Assert.Null(reloaded!.MetaActresses);
        Assert.False(reloaded.HasUnmatchedActors);
    }

    [Fact]
    public void EditCast_RemoveButtonUnlinksActor()
    {
        using var factory = SetUpServices();
        int movieId;
        using (var db = factory.CreateDbContext())
        {
            var mikami = new Actor { FirstName = "Yua", LastName = "Mikami" };
            var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaActresses = "Mikami Yua" };
            db.AddRange(mikami, movie);
            db.SaveChanges();
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = mikami.Id });
            db.SaveChanges();
            movieId = movie.Id;
        }

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        cut.Find("button.movie-detail-edit-cast-btn").Click();
        cut.Find(".movie-detail-cast-remove-btn").Click();

        Assert.DoesNotContain(cut.FindAll(".movie-detail-cast-name"), n => n.TextContent.Trim() == "Mikami Yua");

        using var verifyDb = factory.CreateDbContext();
        Assert.Empty(verifyDb.MovieActors.Where(ma => ma.MovieId == movieId));
    }

    [Fact]
    public void CodePrefixBadge_ClickingFiltersMoviesByTheFullPrefix()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "FC2-PPV-123456", Status = MovieStatus.Got });

        var filterState = Services.GetRequiredService<MovieFilterNavigationState>();
        var nav = Services.GetRequiredService<NavigationManager>();
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "FC2-PPV-123456"));

        var prefixButton = cut.Find("button.movie-detail-code-prefix");
        Assert.Equal("FC2-PPV", prefixButton.TextContent.Trim());
        Assert.Contains("-123456", prefixButton.ParentElement?.TextContent);

        prefixButton.Click();

        Assert.Equal("FC2-PPV", filterState.PendingAt(Services.GetRequiredService<NavigationManager>())?.CodePrefix);
        Assert.Null(filterState.PendingAt(Services.GetRequiredService<NavigationManager>())?.Studio);
        Assert.Null(filterState.PendingAt(Services.GetRequiredService<NavigationManager>())?.Genre);
        Assert.Equal("/", new Uri(nav.Uri).AbsolutePath);
    }

    [Fact]
    public async Task NfoConflict_RendersWarningAffordances_AndReviewButtonDoesNotImmediatelySync()
    {
        using var factory = SetUpServices();
        var nfoSync = Services.GetRequiredService<INfoSyncService>();
        var movie = new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Got,
            NfoDriftKind = NfoDriftKind.ExternalEdit,
            NfoConflictDetails = ".nfo has 'Mikami Yua', canonical is 'Yua Mikami'"
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        // Conflict detail text is shown only as a tooltip; it must NOT appear as visible rendered text.
        Assert.DoesNotContain("NFO Metadata Conflict:", cut.Markup);

        // The toolbar no longer repeats the badge with its own Resolve .nfo Conflict button.
        Assert.DoesNotContain(cut.FindAll(".page-toolbar button"), b => b.TextContent.Contains("Resolve .nfo Conflict"));

        // The badge names the drift direction and opens the review.
        var conflictBadge = cut.FindAll("button.movie-detail-badge-warning").SingleOrDefault();
        Assert.NotNull(conflictBadge);
        Assert.Equal("NFO: External edit", conflictBadge.TextContent.Trim());
        Assert.Equal("NFO drift: External edit — .nfo has 'Mikami Yua', canonical is 'Yua Mikami'", conflictBadge.GetAttribute("title"));

        await cut.InvokeAsync(() => conflictBadge.Click());

        await nfoSync.DidNotReceive().SyncMovieMetadataToNfoAsync(movieId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void CastList_MatchesActorByAlias_AndRendersLink()
    {
        using var factory = SetUpServices();
        var actor = new Actor { FirstName = "Yua", LastName = "Mikami" };
        actor.Aliases.Add(new ActorAlias { Name = "Momona Kito" });
        var movie = new Movie
        {
            Code = "ABC-456",
            Status = MovieStatus.Got,
            MetaActresses = "Momona Kito"
        };
        factory.AddRange(actor, movie, new MovieActor { Actor = actor, Movie = movie });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-456"));

        var castLink = cut.Find("a.movie-detail-cast-name");
        Assert.NotNull(castLink);
        Assert.Contains("Momona%20Kito", castLink.GetAttribute("href"));
        Assert.Equal("Momona Kito", castLink.TextContent);
        Assert.Contains("movie-detail-cast-item-tracked", cut.Find(".movie-detail-cast-item").ClassName);
    }

    [Theory]
    [InlineData("Rescan")]
    [InlineData("Refresh with Javinizer")]
    public void ExistingMovie_RendersTheRefreshMenuItem(string item)
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Missing });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Contains(item, ToolbarMenuItems(cut, "Refresh"));
    }

    [Fact]
    public async Task ClickingRescan_InvokesMovieRescanService()
    {
        using var factory = SetUpServices();
        var rescanService = Services.GetRequiredService<IMovieRescanService>();
        var movieId = (await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Missing })).Id;

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        await ClickToolbarMenuItemAsync(cut, "Refresh", "Rescan");

        await rescanService.Received(1).RescanAsync(movieId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ClickingRefreshWithJavinizer_OpensTheFieldPickerModal()
    {
        using var factory = SetUpServices();
        await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Missing });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));

        await ClickToolbarMenuItemAsync(cut, "Refresh", "Refresh with Javinizer");

        var panel = cut.Find(".modal-shell-backdrop");
        Assert.Contains("ABC-123", panel.TextContent);
    }

    [Fact]
    public void MissingMovie_DoesNotDisplayEditNfoOrMediaInfoButtons()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Missing,
            NfoDriftKind = NfoDriftKind.ExternalEdit,
            NfoConflictDetails = ".nfo conflict"
        });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.DoesNotContain("Edit .nfo", ToolbarMenuItems(cut, "Tools"));
        Assert.DoesNotContain("Repair Video", ToolbarMenuItems(cut, "Tools"));
        Assert.DoesNotContain(cut.FindAll("button.page-toolbar-btn"), b => b.TextContent.Contains("Media Info"));
        Assert.Empty(cut.FindAll("button.movie-detail-badge-warning"));
    }

    [Fact]
    public void GotMovie_DisplaysEditNfoAndMediaInfoButtons()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Got });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Equal(["Crop Cover", "Edit .nfo", "Generate poster & fanart", "Generate stills", "Repair Video", "Remove scenes…"], ToolbarMenuItems(cut, "Tools"));
        Assert.Contains(cut.FindAll("button.page-toolbar-btn"), b => b.TextContent.Contains("Media Info"));
    }

    [Theory]
    [InlineData(MovieContentType.Censored, "Censored")]
    [InlineData(MovieContentType.Uncensored, "Uncensored")]
    [InlineData(MovieContentType.Decensored, "Decensored")]
    public void ShowsTheContentTypeBadgeNextToTheStatus(MovieContentType type, string label)
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Got, ContentType = type });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        var badges = cut.FindAll(".movie-detail-badges .movie-detail-badge");
        Assert.Equal("Got", badges[0].TextContent.Trim());
        Assert.Equal(label, badges[1].TextContent.Trim());
        Assert.Equal($"Content type: show all {label} movies", badges[1].GetAttribute("title"));
    }

    [Fact]
    public void ClickingTheContentTypeBadge_FiltersTheMoviesPageByThatType()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Got, ContentType = MovieContentType.Uncensored });

        var filterState = Services.GetRequiredService<MovieFilterNavigationState>();
        var nav = Services.GetRequiredService<NavigationManager>();
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        cut.Find("button.movie-detail-badge-content-type").Click();

        var target = filterState.PendingAt(Services.GetRequiredService<NavigationManager>());
        Assert.Equal(MovieContentType.Uncensored, target?.ContentType);
        Assert.Null(target?.Studio);
        Assert.Null(target?.CodePrefix);
        Assert.Equal("/", new Uri(nav.Uri).AbsolutePath);
    }

    [Fact]
    public void GotMovieWithoutNfo_OffersCreateNfoInTheToolsMenu()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaSourceName = "Generated" });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Contains("Create .nfo", ToolbarMenuItems(cut, "Tools"));
    }

    [Fact]
    public void MarkingMissingMovieAsGot_RevealsEditNfoAndMediaInfoButtons()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Missing });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.DoesNotContain("Edit .nfo", ToolbarMenuItems(cut, "Tools"));
        Assert.DoesNotContain(cut.FindAll("button.page-toolbar-btn"), b => b.TextContent.Contains("Media Info"));

        var toggleButton = cut.FindAll("button.page-toolbar-btn").Single(b => b.TextContent.Contains("Mark as Got"));
        toggleButton.Click();

        Assert.Contains("Edit .nfo", ToolbarMenuItems(cut, "Tools"));
        Assert.Contains(cut.FindAll("button.page-toolbar-btn"), b => b.TextContent.Contains("Media Info"));
    }

    [Fact]
    public async Task ExistingMovie_RendersCropCoverButton_AndOpensModal()
    {
        using var factory = SetUpServices();
        await factory.AddAsync(new Movie { Code = "ABC-123", Status = MovieStatus.Got });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Empty(cut.FindAll(".modal-shell-panel"));

        await ClickToolbarMenuItemAsync(cut, "Tools", "Crop Cover");

        Assert.NotEmpty(cut.FindAll(".modal-shell-panel"));
    }

    [Fact]
    public void ABlacklistedMovie_HasNoBadge()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Got, CleanupBlacklisted = true });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.NotEmpty(cut.FindAll(".movie-detail-badge"));
        Assert.DoesNotContain("Blacklisted", cut.Markup);
    }

    [Fact]
    public void PreviewMovie_ShowsTheStoredBlurOfItsCover()
    {
        const string hash = "LEHV6nWB2yk8pyo0adR*.7kCMdnj";
        var dumpStore = Substitute.For<IR18DevDumpStore>();
        dumpStore.GetMovieByCodeAsync("MGMJ-077", Arg.Any<CancellationToken>())
            .Returns(new R18DevMovieDetail("MGMJ-077", "Preview Title", null, null, null, null, null, null, null, null, null, null, [], [], null, []));
        var imageServing = Substitute.For<IImageServingService>();
        imageServing.GetPosterBlurHashAsync("MGMJ-077", Arg.Any<CancellationToken>()).Returns(hash);
        using var factory = SetUpServices(r18DevDumpStore: dumpStore, imageServing: imageServing);
        factory.Add(new R18DevSettings { Enabled = true });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "MGMJ-077"));

        Assert.Equal(hash, cut.Find(".movie-hero-poster").GetAttribute("data-blurhash"));
    }

    [Fact]
    public void PreviewMovie_RendersMovieGalleryWithThumbAndFullUrls()
    {
        var dumpStore = Substitute.For<IR18DevDumpStore>();
        dumpStore.GetMovieByCodeAsync("MGMJ-077", Arg.Any<CancellationToken>())
            .Returns(new R18DevMovieDetail(
                "MGMJ-077",
                "Preview Title",
                null,
                "Preview Description",
                null,
                120,
                null,
                null,
                null,
                null,
                null,
                null,
                [],
                [],
                null,
                ["https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077jp-1.jpg"],
                ["https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077-1.jpg"]));

        using var factory = SetUpServices(r18DevDumpStore: dumpStore);
        factory.Add(new R18DevSettings { Enabled = true });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "MGMJ-077"));

        var gallery = cut.FindComponent<MovieGallery>();
        Assert.Equal(["https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077-1.jpg"], gallery.Instance.ThumbUrls);
        Assert.Equal(["https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077jp-1.jpg"], gallery.Instance.FullUrls);
        Assert.Equal(["https://pics.dmm.co.jp/digital/video/mgmj00077/mgmj00077jp-1.jpg"], gallery.Instance.OriginalUrls);
    }

    [Fact]
    public async Task PreviewMovie_AddToLibraryThatThrows_ShowsTheError_AndReEnablesTheButton()
    {
        var dumpStore = Substitute.For<IR18DevDumpStore>();
        dumpStore.GetMovieByCodeAsync("MGMJ-077", Arg.Any<CancellationToken>())
            .Returns(new R18DevMovieDetail("MGMJ-077", "Preview Title", null, "Preview Description", null, 120,
                null, null, null, null, null, null, [], [], null, [], []));
        using var factory = SetUpServices(r18DevDumpStore: dumpStore);
        await factory.AddAsync(new R18DevSettings { Enabled = true });
        Services.GetRequiredService<IMovieAddService>().AddIfNotTrackedAsync("MGMJ-077", Arg.Any<CancellationToken>())
            .Returns(Task.FromException<MovieAddOutcome>(new InvalidOperationException("lookup exploded")));
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "MGMJ-077"));

        await cut.FindAll("button.page-toolbar-btn").Single(b => b.TextContent.Contains("Add to Library")).ClickAsync(new());

        Assert.Contains("lookup exploded", cut.Find(".alert-danger").TextContent);
        var button = cut.FindAll("button.page-toolbar-btn").Single(b => b.TextContent.Contains("Add to Library"));
        Assert.False(button.HasAttribute("disabled"));
    }

    /// <summary>The movie's page has another address than the preview when it's stored in another form of the code. One that
    /// was tracked under it all along is only linked.</summary>
    [Theory]
    [InlineData(true, false, "/movies/MGMJ-77")]
    [InlineData(false, false, "/movies/MGMJ-77")]
    [InlineData(false, true, "/")]
    public async Task PreviewMovie_StoredInAnotherForm_OpensThatMoviesPage(bool fromTheToolbar, bool tracked, string address)
    {
        var dumpStore = Substitute.For<IR18DevDumpStore>();
        dumpStore.GetMovieByCodeAsync("MGMJ-077", Arg.Any<CancellationToken>())
            .Returns(new R18DevMovieDetail("MGMJ-077", "Preview Title", null, "Preview Description", null, 120,
                null, null, null, null, null, null, [], [], null, [], []));
        using var factory = SetUpServices(r18DevDumpStore: dumpStore);
        await factory.AddAsync(new R18DevSettings { Enabled = true });
        var movie = new Movie { Code = "MGMJ-77" };
        var outcome = tracked ? new MovieAddOutcome(null, movie) : new MovieAddOutcome(new MovieAddResult(movie, true, null), null);
        Services.GetRequiredService<IMovieAddService>().AddIfNotTrackedAsync("MGMJ-077", Arg.Any<CancellationToken>()).Returns(outcome);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "MGMJ-077"));

        await (fromTheToolbar
            ? cut.FindAll("button.page-toolbar-btn").Single(b => b.TextContent.Contains("Add to Library")).ClickAsync(new())
            : cut.InvokeAsync(() => cut.FindComponents<ProwlarrSearchModal>().Single(m => m.Instance.Code == "MGMJ-077").Instance.OnMovieAdded.InvokeAsync(outcome)));

        Assert.Equal(address, new Uri(Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().Uri).AbsolutePath);
    }

    [Fact]
    public async Task PreviewMovie_ThatAnotherAddIsStillLookingUp_ShowsTheMovieAndSaysSo()
    {
        var dumpStore = Substitute.For<IR18DevDumpStore>();
        dumpStore.GetMovieByCodeAsync("MGMJ-077", Arg.Any<CancellationToken>())
            .Returns(new R18DevMovieDetail("MGMJ-077", "Preview Title", null, "Preview Description", null, 120,
                null, null, null, null, null, null, [], [], null, [], []));
        using var factory = SetUpServices(r18DevDumpStore: dumpStore);
        await factory.AddAsync(new R18DevSettings { Enabled = true });
        Services.GetRequiredService<IMovieAddService>().AddIfNotTrackedAsync("MGMJ-077", Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                var movie = new Movie { Code = "MGMJ-077" };
                factory.Add(movie);
                return new MovieAddOutcome(null, movie) { Warning = MovieAddService.StillLookedUp };
            });
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "MGMJ-077"));

        await cut.FindAll("button.page-toolbar-btn").Single(b => b.TextContent.Contains("Add to Library")).ClickAsync();

        cut.WaitForAssertion(() => Assert.Contains(MovieAddService.StillLookedUp, cut.Find(".alert-warning").TextContent));
    }

    // The movie has replaced the preview by the time the reload fails, so the page says it, not the preview.
    [Fact]
    public async Task PreviewMovie_WhoseReloadFailsAfterAdding_SaysThatItWasAdded()
    {
        var dumpStore = Substitute.For<IR18DevDumpStore>();
        dumpStore.GetMovieByCodeAsync("MGMJ-077", Arg.Any<CancellationToken>())
            .Returns(new R18DevMovieDetail("MGMJ-077", "Preview Title", null, "Preview Description", null, 120,
                null, null, null, null, null, null, [], [], null, [], []));
        using var factory = SetUpServices(r18DevDumpStore: dumpStore);
        await factory.AddAsync(new R18DevSettings { Enabled = true });
        Services.GetRequiredService<IMovieAddService>().AddIfNotTrackedAsync("MGMJ-077", Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                var movie = new Movie { Code = "MGMJ-077" };
                factory.Add(movie);
                return new MovieAddOutcome(new MovieAddResult(movie, true, null), null);
            });
        history.GetMovieAsync(default, default).ThrowsAsyncForAnyArgs(new InvalidOperationException("database is locked"));
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "MGMJ-077"));

        await cut.FindAll("button.page-toolbar-btn").Single(b => b.TextContent.Contains("Add to Library")).ClickAsync();

        cut.WaitForAssertion(() => Assert.Contains("MGMJ-077 was added to the library, but the page could not be reloaded: database is locked", cut.Find(".alert-warning").TextContent));
        Assert.False(Renderer.UnhandledException.IsCompleted);
    }

    [Fact]
    public void LinkedToJellyfin_AndWatched_RendersThePlayBadgeLast()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Got,
            JellyfinItemId = "jf-item-42",
            LocalFileSizeBytes = 1_000_000,
            JellyfinServerId = "jf-srv-1",
        });

        history.GetMovieAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new MovieWatched(1, 3600, DateTime.UtcNow));

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        var playBtn = Assert.Single(cut.FindAll("button.movie-detail-badge-play"));
        Assert.Contains("Play", playBtn.TextContent);

        var jellyfinBadge = Assert.Single(cut.FindAll("a.movie-detail-badge-jellyfin"));
        Assert.NotNull(jellyfinBadge);
        string[] last = [.. cut.FindAll(".movie-detail-badges > *").TakeLast(3).Select(b => b.TextContent.Trim())];
        Assert.Equal(["Open in Jellyfin", "Watched once · 1\u00a0h", "Play"], last);

        // Verify no play button in toolbar or on poster
        Assert.Empty(cut.FindAll(".page-toolbar-btn-play"));
        Assert.Empty(cut.FindAll(".movie-detail-poster-play-btn"));

        var playerModal = cut.FindComponent<VideoPlayerModal>();
        Assert.False(playerModal.Instance.Show);
        Assert.NotNull(playerModal.Instance.MovieId);
    }

    /// <summary>Opens the toolbar menu labelled <paramref name="menu"/>, returns its item labels and closes it again.</summary>
    private static List<string> ToolbarMenuItems(IRenderedComponent<MovieDetail> cut, string menu)
    {
        ToolbarMenuTrigger(cut, menu).Click();
        var items = cut.FindAll(".toolbar-menu-item").Select(b => b.TextContent.Trim()).ToList();
        ToolbarMenuTrigger(cut, menu).Click();
        return items;
    }

    private static async Task ClickToolbarMenuItemAsync(IRenderedComponent<MovieDetail> cut, string menu, string item)
    {
        ToolbarMenuTrigger(cut, menu).Click();
        var button = cut.FindAll(".toolbar-menu-item").Single(b => b.TextContent.Trim() == item);
        await cut.InvokeAsync(() => button.Click());
    }

    private static AngleSharp.Dom.IElement ToolbarMenuTrigger(IRenderedComponent<MovieDetail> cut, string menu) =>
        cut.FindAll(".page-toolbar button.toolbar-menu-btn").Single(b => b.TextContent.Trim() == menu);

    private static void AddMovieWithTwoVersions(TestDbContextFactory factory)
    {
        using var db = factory.CreateDbContext();
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalFileSizeBytes = 3_000_000, MediaVideoFileName = "ABC-123.mp4" };
        movie.MovieFiles.Add(new MovieFile { FileName = "ABC-123.mp4", VersionTag = "Original", IsPrimary = true, FileSizeBytes = 1_000_000 });
        movie.MovieFiles.Add(new MovieFile { FileName = "ABC-123-RIFE.mkv", VersionTag = "RIFE", FrameRate = 60, FileSizeBytes = 2_000_000 });
        db.Movies.Add(movie);
        db.SaveChanges();
    }

    [Fact]
    public void SingleVersion_HasNoVersionPicker()
    {
        using var factory = SetUpServices();
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalFileSizeBytes = 1_000_000 };
        movie.MovieFiles.Add(new MovieFile { FileName = "ABC-123.mp4", IsPrimary = true });
        factory.Add(movie);

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Single(cut.FindAll("button.movie-detail-badge-play"));
        Assert.Empty(cut.FindAll(".movie-detail-play-toggle"));
    }

    [Fact]
    public void SeveralVersions_PlayIsASingleButton_ThatPlaysThePrimary()
    {
        using var factory = SetUpServices();
        AddMovieWithTwoVersions(factory);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Empty(cut.FindAll(".movie-detail-play-toggle"));
        cut.Find("button.movie-detail-badge-play").Click();

        var playerModal = cut.FindComponent<VideoPlayerModal>();
        Assert.True(playerModal.Instance.Show);
        Assert.Null(playerModal.Instance.FileId);
    }

    [Fact]
    public void TheVersionsBadge_PicksThePrimaryVersion()
    {
        using var factory = SetUpServices();
        AddMovieWithTwoVersions(factory);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        cut.Find("button.movie-detail-badge-versions").Click();
        var choices = cut.FindAll(".movie-detail-version-choice");
        Assert.Equal(["true", "false"], choices.Select(c => c.GetAttribute("aria-checked")));
        choices[1].Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".movie-detail-version-menu")));
        cut.Find("button.movie-detail-badge-versions").Click();
        choices = cut.FindAll(".movie-detail-version-choice");
        Assert.StartsWith("RIFE", choices[0].TextContent.Trim().TrimStart('✓').Trim());
        Assert.Equal("true", choices[0].GetAttribute("aria-checked"));
        using var db = factory.CreateDbContext();
        var rife = db.MovieFiles.Single(f => f.FileName == "ABC-123-RIFE.mkv");
        Assert.True(rife.IsPrimary);
        Assert.True(rife.IsPrimaryPinned);
    }

    [Fact]
    public void LocalFileWithoutJellyfin_StillRendersThePlayBadge()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalFileSizeBytes = 1_000_000 });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Single(cut.FindAll("button.movie-detail-badge-play"));
        Assert.Empty(cut.FindAll("a.movie-detail-badge-jellyfin"));
    }

    [Fact]
    public void LinkedToJellyfinWithoutALocalFile_HasNoPlayBadge()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Got, JellyfinItemId = "jf-item-42", JellyfinServerId = "jf-srv-1" });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Empty(cut.FindAll("button.movie-detail-badge-play"));
        Assert.Single(cut.FindAll("a.movie-detail-badge-jellyfin"));
    }

    [Fact]
    public async Task Scenes_SpanTheFullWidth_AndACardPlaysInTheClipPlayer_WhoseEditOpensTheFullPlayer()
    {
        using var factory = SetUpServices();
        var movie = new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Got,
            JellyfinItemId = "jf-item-42",
            LocalFileSizeBytes = 1_000_000,
            MediaDurationSeconds = 3600,
        };
        await factory.AddAsync(movie);
        var movieId = movie.Id;
        var sceneService = TestServices.MovieSceneService(factory);
        await sceneService.AddSceneAsync(movieId, 0, 750, "Interview");
        await sceneService.AddSceneAsync(movieId, 750, null, null);

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        // Below the poster and details, not in the details column.
        Assert.Empty(cut.FindAll(".movie-detail-main .movie-scenes"));
        Assert.Equal("Scenes (2)", cut.Find(".movie-detail-wide .movie-scenes h2").TextContent);
        var cards = cut.FindAll(".movie-scenes-grid .movie-scenes-card");
        Assert.Equal(2, cards.Count);
        Assert.Contains("Interview", cards[0].TextContent);
        Assert.Contains("12:30–1:00:00", cards[1].TextContent);

        cards[1].QuerySelector(".movie-scenes-play")!.Click();

        var clip = cut.FindComponent<ClipPlayerModal>().Instance;
        Assert.Equal((PlayerClipKind.Scene, 750d, (double?)3600d), (clip.Clip!.Kind, clip.Clip.StartSeconds, clip.Clip.EndSeconds));
        Assert.Equal((2, 2), (clip.Position, clip.Count));
        Assert.False(cut.FindComponent<VideoPlayerModal>().Instance.Show);

        cut.Find("button.clip-player-edit-btn").Click();

        Assert.Null(cut.FindComponent<ClipPlayerModal>().Instance.Clip);
        var playerModal = cut.FindComponent<VideoPlayerModal>();
        Assert.True(playerModal.Instance.Show);
        Assert.Equal(750d, playerModal.Instance.StartAtSeconds);
        Assert.Equal(movieId, playerModal.Instance.MovieId);
        Assert.Null(playerModal.Instance.EndAtSeconds);
        Assert.True(playerModal.Instance.ShowEditor);
    }

    [Fact]
    public async Task Scenes_ShowHowManyHighlightsStartInThem_AndFollowPlayerEdits()
    {
        using var factory = SetUpServices();
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, JellyfinItemId = "jf-item-42", LocalFileSizeBytes = 1_000_000, MediaDurationSeconds = 3600 };
        await factory.AddAsync(movie);
        var movieId = movie.Id;
        var sceneService = TestServices.MovieSceneService(factory);
        await sceneService.AddSceneAsync(movieId, 0, 750, "Interview");
        await sceneService.AddSceneAsync(movieId, 750, null, null);
        var highlightService = TestServices.MovieHighlightService(factory);
        await highlightService.AddHighlightAsync(movieId, 100, 200, null);
        // Crosses into the second scene but starts in the first.
        await highlightService.AddHighlightAsync(movieId, 700, 800, null);

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        var cards = cut.FindAll(".movie-scenes-grid .movie-scenes-card");
        var badge = cards[0].QuerySelector(".movie-scenes-highlight-count")!;
        Assert.Equal("2", badge.TextContent.Trim());
        Assert.Equal("2 highlights", badge.GetAttribute("title"));
        Assert.Null(cards[1].QuerySelector(".movie-scenes-highlight-count"));

        // A highlight added in the player's editor shows up without a reload.
        await highlightService.AddHighlightAsync(movieId, 900, 950, null);
        var modal = cut.FindComponent<VideoPlayerModal>();
        await cut.InvokeAsync(async () => await modal.Instance.OnHighlightsChanged.InvokeAsync(await highlightService.GetHighlightsAsync(movieId)));

        Assert.Equal("1 highlight", cut.FindAll(".movie-scenes-grid .movie-scenes-card")[1].QuerySelector(".movie-scenes-highlight-count")!.GetAttribute("title"));
        Assert.Equal(3, cut.FindAll(".movie-scenes-shelf .movie-scenes-card").Count);
    }

    [Fact]
    public async Task Scenes_ANewSceneTag_ShowsUpInTheMovieTags()
    {
        using var factory = SetUpServices();
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, JellyfinItemId = "jf-item-42", LocalFileSizeBytes = 1_000_000 };
        var tag = new Tag { Name = "Bath" };
        await factory.AddRangeAsync(movie, tag);
        var movieId = movie.Id;
        var tagId = tag.Id;
        var sceneService = TestServices.MovieSceneService(factory, clipTags: new ClipTagSyncService(factory, Substitute.For<INfoSyncService>()));
        var sceneId = (await sceneService.AddSceneAsync(movieId, 0, null, null)).SceneId!.Value;

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        Assert.DoesNotContain(cut.FindAll(".movie-detail-badge"), b => b.TextContent.Contains("Bath"));

        // What the player modal's scene editor reports after the tag is added to the scene.
        await sceneService.AddSceneTagAsync(sceneId, tagId);
        var scenes = await sceneService.GetScenesAsync(movieId);
        await cut.InvokeAsync(() => cut.FindComponent<VideoPlayerModal>().Instance.OnScenesChanged.InvokeAsync(scenes));

        Assert.Contains(cut.FindAll(".movie-detail-badge"), b => b.TextContent.Contains("Bath"));
    }

    [Fact]
    public async Task Scenes_RemovingTheOnlySceneTag_DropsTheRolledUpMovieTag()
    {
        using var factory = SetUpServices();
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, JellyfinItemId = "jf-item-42", LocalFileSizeBytes = 1_000_000 };
        var tag = new Tag { Name = "Bath" };
        await factory.AddRangeAsync(movie, tag);
        var movieId = movie.Id;
        var tagId = tag.Id;
        var sceneService = TestServices.MovieSceneService(factory, clipTags: new ClipTagSyncService(factory, Substitute.For<INfoSyncService>()));
        var sceneId = (await sceneService.AddSceneAsync(movieId, 0, null, null)).SceneId!.Value;
        await sceneService.AddSceneTagAsync(sceneId, tagId);

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        Assert.Contains(cut.FindAll(".movie-detail-badge"), b => b.TextContent.Contains("Bath"));

        // Clip-only movie tags follow the clips: removing the scene tag removes it.
        await sceneService.RemoveSceneTagAsync(sceneId, tagId);
        var scenes = await sceneService.GetScenesAsync(movieId);
        await cut.InvokeAsync(() => cut.FindComponent<VideoPlayerModal>().Instance.OnScenesChanged.InvokeAsync(scenes));

        Assert.DoesNotContain(cut.FindAll(".movie-detail-badge"), b => b.TextContent.Contains("Bath"));
    }

    [Fact]
    public async Task WatchedBadge_ShowsOnceTheMovieWasPlayed_AndFollowsThePlayer()
    {
        using var factory = SetUpServices();
        await AddPlayableMovieWithClipsAsync(factory, 0, 0);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        Assert.Empty(cut.FindAll(".movie-detail-badge-watched"));

        history.GetMovieAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new MovieWatched(3, 8640, new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc)));
        // Another movie's player, in a playlist say.
        history.Finished += Raise.Event<Action<int>>(-1);
        Assert.Empty(cut.FindAll(".movie-detail-badge-watched"));
        // Raised once the closed player has recorded its last seconds.
        history.Finished += Raise.Event<Action<int>>(cut.FindComponent<VideoPlayerModal>().Instance.MovieId!.Value);

        cut.WaitForAssertion(() => Assert.Equal("Watched 3× · 2.4\u00a0h", cut.Find(".movie-detail-badge-watched").TextContent));
        Assert.Equal("Last watched on Dec 12 2026", cut.Find(".movie-detail-badge-watched").GetAttribute("title"));
    }

    [Fact]
    public async Task ClosingThePlayer_ShowsTagsAddedInItsMovieTagsEditor()
    {
        using var factory = SetUpServices();
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, JellyfinItemId = "jf-item-42", LocalFileSizeBytes = 1_000_000 };
        var tag = new Tag { Name = "Bath" };
        await factory.AddRangeAsync(movie, tag);
        var movieId = movie.Id;
        var tagId = tag.Id;

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        Assert.DoesNotContain(cut.FindAll(".movie-detail-badge"), b => b.TextContent.Contains("Bath"));

        // The editor adds the tag straight to the movie; the page only learns of it when the player closes.
        await TestServices.TagService(factory, Substitute.For<INfoSyncService>()).AddTagToMovieAsync(movieId, tagId);
        await cut.InvokeAsync(() => cut.FindComponent<VideoPlayerModal>().Instance.OnClose.InvokeAsync());

        Assert.Contains(cut.FindAll(".movie-detail-badge"), b => b.TextContent.Contains("Bath"));
    }

    [Fact]
    public async Task ClosingThePlayer_ShowsCastRemovedInItsMovieActorsEditor()
    {
        using var factory = SetUpServices();
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, JellyfinItemId = "jf-item-42", LocalFileSizeBytes = 1_000_000, MetaActresses = "Unknown Person" };
        await factory.AddAsync(movie);
        var movieId = movie.Id;

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        Assert.Contains(cut.FindAll(".movie-detail-cast-name"), n => n.TextContent.Trim() == "Unknown Person");

        // The editor changes the cast straight on the movie; the page only learns of it when the player closes.
        await TestServices.MovieService(factory).RemoveActorFromMovieAsync(movieId, "Unknown Person");
        await cut.InvokeAsync(() => cut.FindComponent<VideoPlayerModal>().Instance.OnClose.InvokeAsync());

        Assert.DoesNotContain(cut.FindAll(".movie-detail-cast-name"), n => n.TextContent.Trim() == "Unknown Person");
    }

    [Theory]
    [InlineData("?scene=SCENE", 750d)]
    [InlineData("?t=95.5", 95.5)]
    public async Task DeepLink_OpensThePlayerAtTheSceneOrTime(string query, double expectedStart)
    {
        using var factory = SetUpServices();
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, JellyfinItemId = "jf-item-42", LocalFileSizeBytes = 1_000_000, MediaDurationSeconds = 3600 };
        await factory.AddAsync(movie);
        var movieId = movie.Id;
        var sceneService = TestServices.MovieSceneService(factory);
        await sceneService.AddSceneAsync(movieId, 0, null, null);
        var sceneId = (await sceneService.AddSceneAsync(movieId, 750, null, null)).SceneId!.Value;
        Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().NavigateTo("/movies/ABC-123" + query.Replace("SCENE", sceneId.ToString()));

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<VideoPlayerModal>().Instance.Show));
        Assert.Equal(expectedStart, cut.FindComponent<VideoPlayerModal>().Instance.StartAtSeconds);
        // The deep links are the Scenes wall's Edit links.
        Assert.True(cut.FindComponent<VideoPlayerModal>().Instance.ShowEditor);
    }

    private async Task<int> AddPlayableMovieWithClipsAsync(TestDbContextFactory factory, int highlightCount, int apexCount)
    {
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, JellyfinItemId = "jf-item-42", LocalFileSizeBytes = 1_000_000, MediaDurationSeconds = 3600 };
        await factory.AddAsync(movie);
        var movieId = movie.Id;
        for (var i = 0; i < highlightCount; i++) await TestServices.MovieHighlightService(factory).AddHighlightAsync(movieId, 100 + i * 500, 140 + i * 500, null);
        for (var i = 0; i < apexCount; i++) await TestServices.MovieApexService(factory).AddApexAsync(movieId, 300 + i * 400, []);
        return movieId;
    }

    [Fact]
    public async Task PlayMenu_HasNoCaret_WhenTheMovieHasNoHighlightsOrApexes()
    {
        using var factory = SetUpServices();
        await AddPlayableMovieWithClipsAsync(factory, 0, 0);

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Single(cut.FindAll("button.movie-detail-badge-play"));
        Assert.Empty(cut.FindAll(".movie-detail-play-caret"));
    }

    [Fact]
    public async Task PlayMenu_ListsOnlyTheKindsTheMovieHas_WithCountAndRunningTime()
    {
        using var factory = SetUpServices();
        await AddPlayableMovieWithClipsAsync(factory, highlightCount: 2, apexCount: 0);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        cut.Find(".movie-detail-play-caret").Click();

        var rows = cut.FindAll(".movie-detail-play-menu-row");
        var row = Assert.Single(rows);
        Assert.Contains("All highlights", row.TextContent);
        Assert.Contains("2 clips · 1:20", row.TextContent);
        Assert.Contains("1:00:00", cut.Find(".movie-detail-play-menu").TextContent);
    }

    [Fact]
    public async Task PlayMenu_SummarisesApexesByTheirClips_AndPlaysThemInThePlayer()
    {
        using var factory = SetUpServices();
        await AddPlayableMovieWithClipsAsync(factory, highlightCount: 1, apexCount: 2);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        cut.Find(".movie-detail-play-caret").Click();

        var apexRow = cut.FindAll(".movie-detail-play-menu-row")[1];
        Assert.Contains("All apexes", apexRow.TextContent);
        Assert.Contains("2 clips · 0:20", apexRow.TextContent);
        apexRow.QuerySelector("button.movie-detail-version-choice")!.Click();

        var clipPlayer = cut.FindComponent<ClipPlayerModal>().Instance;
        Assert.Equal((PlayerClipKind.Apex, 1, 2), (clipPlayer.Clip!.Kind, clipPlayer.Position, clipPlayer.Count));
        Assert.Empty(cut.FindAll(".movie-detail-play-menu"));
    }

    [Fact]
    public async Task PlayMenu_ShufflePill_PlaysTheHighlights_AndEscapeClosesTheMenu()
    {
        using var factory = SetUpServices();
        await AddPlayableMovieWithClipsAsync(factory, highlightCount: 3, apexCount: 0);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        cut.Find(".movie-detail-play-caret").Click();
        cut.Find(".movie-detail-play-split").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        Assert.Empty(cut.FindAll(".movie-detail-play-menu"));

        cut.Find(".movie-detail-play-caret").Click();
        var shuffle = cut.Find(".movie-detail-play-menu-shuffle");
        Assert.Equal("Shuffle highlights", shuffle.GetAttribute("aria-label"));
        shuffle.Click();

        var clipPlayer = cut.FindComponent<ClipPlayerModal>().Instance;
        Assert.Equal((PlayerClipKind.Highlight, 3), (clipPlayer.Clip!.Kind, clipPlayer.Count));
    }

    [Fact]
    public async Task PlayMenu_PlayMovie_OpensTheFullPlayer()
    {
        using var factory = SetUpServices();
        await AddPlayableMovieWithClipsAsync(factory, highlightCount: 1, apexCount: 0);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        cut.Find(".movie-detail-play-caret").Click();
        cut.Find(".movie-detail-play-menu > button.movie-detail-version-choice").Click();

        Assert.True(cut.FindComponent<VideoPlayerModal>().Instance.Show);
    }

    [Fact]
    public async Task HighlightDeepLink_OpensThePlayerForJustTheClip()
    {
        using var factory = SetUpServices();
        var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, JellyfinItemId = "jf-item-42", LocalFileSizeBytes = 1_000_000, MediaDurationSeconds = 3600 };
        await factory.AddAsync(movie);
        var movieId = movie.Id;
        var highlightId = (await TestServices.MovieHighlightService(factory).AddHighlightAsync(movieId, 700, 760, null)).HighlightId!.Value;
        Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().NavigateTo($"/movies/ABC-123?highlight={highlightId}");

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<VideoPlayerModal>().Instance.Show));
        var modal = cut.FindComponent<VideoPlayerModal>().Instance;
        Assert.Equal((700d, (double?)760d), (modal.StartAtSeconds, modal.EndAtSeconds));
        Assert.True(modal.ShowEditor);
    }

    [Theory]
    [InlineData("highlight=999999")]
    [InlineData("scene=999")]
    public void DeepLink_UnknownClip_DoesNotOpenThePlayer(string query)
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Got, JellyfinItemId = "jf-item-42", LocalFileSizeBytes = 1_000_000 });
        Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().NavigateTo($"/movies/ABC-123?{query}");

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.False(cut.FindComponent<VideoPlayerModal>().Instance.Show);
    }

    [Fact]
    public void Scenes_EditScenesOpensThePlayerFromTheStart()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Got, JellyfinItemId = "jf-item-42", LocalFileSizeBytes = 1_000_000 });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Equal("No scenes yet.", cut.Find(".movie-scenes-empty").TextContent);
        cut.Find(".movie-scenes-edit-btn").Click();

        var playerModal = cut.FindComponent<VideoPlayerModal>();
        Assert.True(playerModal.Instance.Show);
        Assert.Null(playerModal.Instance.StartAtSeconds);
        Assert.True(playerModal.Instance.ShowEditor);
    }

    [Fact]
    public void Scenes_SectionHidden_WhenNotPlayableAndNoScenes()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Got });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Empty(cut.FindAll(".movie-scenes"));
    }

    [Fact]
    public void NotLinkedToJellyfin_DoesNotRenderPlayBadgeButton()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Got,
            JellyfinItemId = null,
        });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Empty(cut.FindAll(".movie-detail-badge-play"));
        Assert.Empty(cut.FindAll(".movie-detail-badge-jellyfin"));
        Assert.Empty(cut.FindAll(".page-toolbar-btn-play"));
        Assert.Empty(cut.FindAll(".movie-detail-poster-play-btn"));
    }

    [Fact]
    public void ClickingPlayBadgeButton_OpensVideoPlayerModal()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie
        {
            Code = "ABC-123",
            Status = MovieStatus.Got,
            JellyfinItemId = "jf-item-42",
            LocalFileSizeBytes = 1_000_000,
        });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        var playerModal = cut.FindComponent<VideoPlayerModal>();
        Assert.False(playerModal.Instance.Show);

        var playBtn = cut.Find("button.movie-detail-badge-play");
        playBtn.Click();

        playerModal = cut.FindComponent<VideoPlayerModal>();
        Assert.True(playerModal.Instance.Show);
        // Play is just the player; the editor is behind Edit scenes.
        Assert.False(playerModal.Instance.ShowEditor);
    }

    [Fact]
    public void ClickingCover_OpensPosterLightbox()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie
        {
            Code = "ABC-123",
            MetaSourceName = "javinizer",
            Status = MovieStatus.Got,
            JellyfinItemId = "jf-item-42",
            LocalFileSizeBytes = 1_000_000,
        });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        var lightbox = cut.FindComponent<ImageLightboxModal>();
        Assert.False(lightbox.Instance.Show);

        var cover = cut.Find(".movie-detail-poster-clickable");
        cover.Click();

        lightbox = cut.FindComponent<ImageLightboxModal>();
        Assert.True(lightbox.Instance.Show);
    }

    // The database of the helpers that return only the rendered page.
    private TestDbContextFactory? pageFactory;

    protected override void Dispose(bool disposing)
    {
        if (disposing) pageFactory?.Dispose();
        base.Dispose(disposing);
    }

    private IRenderedComponent<MovieDetail> RenderMovieWithMetadata()
    {
        pageFactory = SetUpServices();
        pageFactory.Add(new Movie { Code = "ABC-123", MetaSourceName = "javinizer", Status = MovieStatus.Got });

        return Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
    }

    [Fact]
    public async Task CropFromTheLightbox_ClosesTheLightboxAndOpensTheCropModal()
    {
        var cut = RenderMovieWithMetadata();
        cut.Find(".movie-detail-poster-clickable").Click();
        Assert.True(cut.FindComponent<ImageLightboxModal>().Instance.Show);

        await cut.InvokeAsync(() => cut.FindComponent<ImageLightboxModal>().Instance.OnCropRequested.InvokeAsync());

        Assert.True(cut.FindComponent<MovieCoverCropModal>().Instance.Show);
        Assert.False(cut.FindComponent<ImageLightboxModal>().Instance.Show);
    }

    [Fact]
    public void ThePoster_IsAButtonWithAName_SoTheKeyboardReachesIt()
    {
        var cut = RenderMovieWithMetadata();

        var poster = cut.Find(".movie-detail-poster-clickable");

        Assert.Equal("BUTTON", poster.TagName);
        Assert.Equal("button", poster.GetAttribute("type"));
        Assert.Equal("View large poster", poster.GetAttribute("aria-label"));
    }

    [Fact]
    public async Task ALateCloseFromTheLightbox_LeavesTheCropModalOpen()
    {
        var cut = RenderMovieWithMetadata();
        cut.Find(".movie-detail-poster-clickable").Click();
        await cut.InvokeAsync(() => cut.FindComponent<ImageLightboxModal>().Instance.OnCropRequested.InvokeAsync());

        await cut.InvokeAsync(() => cut.FindComponent<ImageLightboxModal>().Instance.OnClose.InvokeAsync());

        Assert.True(cut.FindComponent<MovieCoverCropModal>().Instance.Show);
    }

    [Fact]
    public async Task OpeningADialog_ReplacesTheOneAlreadyOpen()
    {
        var cut = RenderMovieWithMetadata();
        cut.Find(".movie-detail-poster-clickable").Click();
        Assert.True(cut.FindComponent<ImageLightboxModal>().Instance.Show);

        cut.Find(".page-toolbar-btn-danger").Click();

        Assert.False(cut.FindComponent<ImageLightboxModal>().Instance.Show);
        Assert.NotEmpty(cut.FindAll(".delete-confirm-backdrop"));

        await cut.InvokeAsync(() => cut.FindComponent<MovieCoverCropModal>().Instance.OnClose.InvokeAsync());
        Assert.NotEmpty(cut.FindAll(".delete-confirm-backdrop"));
    }

    [Fact]
    public void CancellingTheDeleteConfirm_ClosesIt()
    {
        var cut = RenderMovieWithMetadata();
        cut.Find(".page-toolbar-btn-danger").Click();
        Assert.NotEmpty(cut.FindAll(".delete-confirm-backdrop"));

        cut.Find(".delete-confirm-cancel-btn").Click();

        Assert.Empty(cut.FindAll(".delete-confirm-backdrop"));
    }

    private IRenderedComponent<MovieDetail> RenderWithExtraFanart(List<string> files, bool hasLocalFolder)
    {
        pageFactory = SetUpServices();
        pageFactory.Add(new Movie { Code = "IPX-535", Status = MovieStatus.Got });
        localLibraryClient.ListExtraFanartFileNamesAsync("IPX-535", Arg.Any<CancellationToken>()).Returns(_ => files.ToList());
        localLibraryClient.ResolveMovieFolderPathAsync("IPX-535", Arg.Any<CancellationToken>())
            .Returns(hasLocalFolder ? "/library/IPX-535" : null);

        return Render<MovieDetail>(p => p.Add(x => x.RouteCode, "IPX-535"));
    }

    [Fact]
    public void ExtraFanartUrls_CarryTheFileNameAsVersion()
    {
        var cut = RenderWithExtraFanart(["fanart1.jpg", "fanart3.jpg"], hasLocalFolder: true);

        var srcs = cut.FindAll("img.fanart-thumb").Select(i => i.GetAttribute("src")).ToList();
        Assert.Equal(
            ["/image-cache/IPX-535/extrafanart/0/thumb?v=fanart1.jpg", "/image-cache/IPX-535/extrafanart/1/thumb?v=fanart3.jpg"],
            srcs);
    }

    [Fact]
    public void LocalFolderWithoutImages_ShowsTheAddImagesPlaceholder()
    {
        var cut = RenderWithExtraFanart([], hasLocalFolder: true);

        cut.Find(".movie-images-empty").Click();

        Assert.NotEmpty(cut.FindAll(".modal-shell-backdrop"));
    }

    [Fact]
    public void NoLocalFolderAndNoImages_HidesTheImagesSection()
    {
        var cut = RenderWithExtraFanart([], hasLocalFolder: false);

        Assert.Empty(cut.FindAll(".movie-images-empty"));
        Assert.DoesNotContain("Add Images", cut.Markup);
    }

    [Fact]
    public void ImagesWithoutLocalFolder_HaveNoAddOrDeleteControls()
    {
        var cut = RenderWithExtraFanart(["fanart1.jpg"], hasLocalFolder: false);

        Assert.Single(cut.FindAll("img.fanart-thumb"));
        Assert.Empty(cut.FindAll(".movie-image-delete-btn"));
        Assert.DoesNotContain("Add Images", cut.Markup);
    }

    [Fact]
    public async Task DeletingFromAThumbnail_ConfirmsThenDeletesAndReloadsTheGallery()
    {
        var files = new List<string> { "fanart1.jpg", "fanart2.jpg" };
        extraFanartService.DeleteAsync(Arg.Any<int>(), "fanart2.jpg", Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                files.Remove("fanart2.jpg");
                return ExtraFanartResult.Ok();
            });
        var cut = RenderWithExtraFanart(files, hasLocalFolder: true);

        await cut.FindAll(".movie-image-delete-btn")[1].ClickAsync(new());
        Assert.Contains("Delete \"fanart2.jpg\"?", cut.Find(".delete-confirm-backdrop").TextContent);
        await cut.Find(".delete-confirm-confirm-btn").ClickAsync(new());

        await extraFanartService.Received(1).DeleteAsync(Arg.Any<int>(), "fanart2.jpg", Arg.Any<CancellationToken>());
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("img.fanart-thumb")));
        Assert.Empty(cut.FindAll(".delete-confirm-backdrop"));
    }

    [Fact]
    public async Task ReusedFileNameAfterAChange_GetsANewUrl()
    {
        // Deleting the last fanartN frees its name for the next upload; the browser must not
        // reuse the deleted image it cached under the old URL.
        var files = new List<string> { "fanart1.jpg", "fanart2.jpg" };
        extraFanartService.DeleteAsync(Arg.Any<int>(), "fanart2.jpg", Arg.Any<CancellationToken>())
            .Returns(_ => ExtraFanartResult.Ok()); // listing still shows a (new) fanart2.jpg afterwards
        var cut = RenderWithExtraFanart(files, hasLocalFolder: true);
        var before = cut.FindAll("img.fanart-thumb")[1].GetAttribute("src");

        await cut.FindAll(".movie-image-delete-btn")[1].ClickAsync(new());
        await cut.Find(".delete-confirm-confirm-btn").ClickAsync(new());

        cut.WaitForAssertion(() => Assert.NotEqual(before, cut.FindAll("img.fanart-thumb")[1].GetAttribute("src")));
    }

    [Fact]
    public async Task DeleteFailure_ShowsTheErrorInTheImagesSection()
    {
        extraFanartService.DeleteAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ExtraFanartResult.Fail("Could not delete the image: access denied"));
        var cut = RenderWithExtraFanart(["fanart1.jpg"], hasLocalFolder: true);

        await cut.Find(".movie-image-delete-btn").ClickAsync(new());
        await cut.Find(".delete-confirm-confirm-btn").ClickAsync(new());

        cut.WaitForAssertion(() => Assert.Contains("access denied", cut.Find(".detail-section .alert-danger").TextContent));
    }

    [Fact]
    public async Task DeleteFromTheViewer_CoversTheViewerWhileConfirming()
    {
        var cut = RenderWithExtraFanart(["fanart1.jpg", "fanart2.jpg"], hasLocalFolder: true);
        cut.FindAll("img.fanart-thumb")[1].Click();

        await cut.Find(".gallery-topbar-actions .movie-image-viewer-delete-btn").ClickAsync(new());
        Assert.True(cut.FindComponent<GalleryLightbox>().Instance.Covered);

        await cut.Find(".delete-confirm-cancel-btn").ClickAsync(new());
        Assert.False(cut.FindComponent<GalleryLightbox>().Instance.Covered);
    }

    [Fact]
    public async Task DeleteFailureFromTheViewer_ShowsTheErrorInsideTheViewer()
    {
        extraFanartService.DeleteAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ExtraFanartResult.Fail("Could not delete the image: access denied"));
        var cut = RenderWithExtraFanart(["fanart1.jpg", "fanart2.jpg"], hasLocalFolder: true);
        cut.FindAll("img.fanart-thumb")[1].Click();

        await cut.Find(".gallery-topbar-actions .movie-image-viewer-delete-btn").ClickAsync(new());
        await cut.Find(".delete-confirm-confirm-btn").ClickAsync(new());

        cut.WaitForAssertion(() => Assert.Contains("access denied", cut.Find(".gallery-lightbox .movie-image-viewer-error").TextContent));
    }

    private IR18DevDumpStore CatalogStore(string code, R18DevCatalogRef? series, R18DevCatalogRef? label)
    {
        var dumpStore = Substitute.For<IR18DevDumpStore>();
        dumpStore.GetCatalogAvailabilityAsync(default).ReturnsForAnyArgs(R18DevCatalogAvailability.Ready);
        dumpStore.GetMovieByCodeAsync(code, Arg.Any<CancellationToken>()).Returns(new R18DevMovieDetail(
            code, "Dump title", null, null, null, null, null, null, "Studio", label?.Name, series?.Name, null,
            [], [], null, [], null, series, label));
        dumpStore.GetCatalogPageAsync(default!, default, default, default, default).ReturnsForAnyArgs(new[]
        {
            new R18DevFilmographyEntry("REL-002", "Related two", null, new DateOnly(2021, 1, 1), null),
            new R18DevFilmographyEntry("REL-001", "Related one", null, new DateOnly(2020, 1, 1), null),
        });
        dumpStore.CountCatalogAsync(default!, default, default).ReturnsForAnyArgs(30);
        return dumpStore;
    }

    [Fact]
    public void TrackedMovie_InAnR18DevSeries_HasNoShelfButAClickableSeriesBadge()
    {
        var series = new R18DevCatalogRef(20, "Series A");
        var label = new R18DevCatalogRef(10, "Label B");
        using var factory = SetUpServices(r18DevDumpStore: CatalogStore("ABC-123", series, label));
        factory.AddRange(
            new R18DevSettings { Enabled = true },
            new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaStudio = "Studio", MetaLabel = "Label B" });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button.movie-detail-badge"), b => b.TextContent == "Series A"));
        Assert.Empty(cut.FindAll(".related-releases"));
        Assert.DoesNotContain("More from this series", cut.Markup);

        cut.FindAll("button.movie-detail-badge").Single(b => b.TextContent == "Series A").Click();

        var pending = Services.GetRequiredService<MovieFilterNavigationState>().PendingAt(Services.GetRequiredService<NavigationManager>());
        Assert.Equal(series, pending?.CatalogSeries);
        Assert.Null(pending?.CatalogLabel);
        Assert.Equal("/", new Uri(Services.GetRequiredService<NavigationManager>().Uri).AbsolutePath);
    }

    [Fact]
    public void TrackedMovie_LabelBadge_BrowsesTheLabel()
    {
        var series = new R18DevCatalogRef(20, "Series A");
        var label = new R18DevCatalogRef(10, "Label B");
        using var factory = SetUpServices(r18DevDumpStore: CatalogStore("ABC-123", series, label));
        factory.AddRange(
            new R18DevSettings { Enabled = true },
            new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaStudio = "Studio", MetaLabel = "Label B" });
        var filterState = Services.GetRequiredService<MovieFilterNavigationState>();
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button.movie-detail-badge"), b => b.TextContent == "Label B"));

        cut.FindAll("button.movie-detail-badge").Single(b => b.TextContent == "Label B").Click();
        Assert.Equal(label, filterState.PendingAt(Services.GetRequiredService<NavigationManager>())?.CatalogLabel);
    }

    [Fact]
    public void TrackedMovie_R18DevDisabled_HasNoShelfAndAPlainLabel()
    {
        using var factory = SetUpServices(r18DevDumpStore: CatalogStore("ABC-123", new R18DevCatalogRef(20, "Series A"), new R18DevCatalogRef(10, "Label B")));
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaStudio = "Studio", MetaLabel = "Label B" });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        Assert.Empty(cut.FindAll(".related-releases"));
        Assert.DoesNotContain(cut.FindAll("button.movie-detail-badge"), b => b.TextContent == "Label B");
        Assert.Contains(cut.FindAll("span.movie-detail-badge"), b => b.TextContent == "Label B");
    }

    [Fact]
    public void PreviewMovie_ShowsTheSeriesShelf_AndSeeAllBrowsesTheSeries()
    {
        var series = new R18DevCatalogRef(20, "Series A");
        using var factory = SetUpServices(r18DevDumpStore: CatalogStore("XYZ-001", series, null));
        factory.Add(new R18DevSettings { Enabled = true });
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "XYZ-001"));

        cut.WaitForAssertion(() => Assert.Contains("More from this series: Series A", cut.Markup));
        Assert.Equal(2, cut.FindAll(".related-releases a.poster-card").Count);

        cut.FindAll("button").Single(b => b.TextContent.Trim() == "See all 30").Click();

        Assert.Equal(series, Services.GetRequiredService<MovieFilterNavigationState>().PendingAt(Services.GetRequiredService<NavigationManager>())?.CatalogSeries);
    }

    [Fact]
    public void PreviewMovie_SeriesBadge_BrowsesTheSeries()
    {
        var series = new R18DevCatalogRef(20, "Series A");
        using var factory = SetUpServices(r18DevDumpStore: CatalogStore("XYZ-001", series, null));
        factory.Add(new R18DevSettings { Enabled = true });
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "XYZ-001"));
        cut.WaitForAssertion(() => Assert.Contains("More from this series: Series A", cut.Markup));

        cut.FindAll("button.movie-hero-badge").Single(b => b.TextContent == "Series A").Click();

        Assert.Equal(series, Services.GetRequiredService<MovieFilterNavigationState>().PendingAt(Services.GetRequiredService<NavigationManager>())?.CatalogSeries);
    }

    [Fact]
    public void TrackedMovie_WithALabelButNoSeries_HasNoShelfButAClickableLabelBadge()
    {
        var label = new R18DevCatalogRef(10, "S1 NO.1 STYLE");
        using var factory = SetUpServices(r18DevDumpStore: CatalogStore("ABC-123", null, label));
        factory.AddRange(
            new R18DevSettings { Enabled = true },
            new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaStudio = "Studio", MetaLabel = "S1 NO.1 STYLE" });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button.movie-detail-badge"), b => b.TextContent == "S1 NO.1 STYLE"));
        Assert.Empty(cut.FindAll(".related-releases"));
        Assert.DoesNotContain("More from this label", cut.Markup);
    }

    [Fact]
    public void ChangingTheRouteCode_LoadsTheOtherMovie()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaTitle = "First movie" },
            new Movie { Code = "DEF-456", Status = MovieStatus.Got, MetaTitle = "Second movie" });
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        cut.WaitForAssertion(() => Assert.Contains("First movie", cut.Markup));

        cut.Render(p => p.Add(x => x.RouteCode, "DEF-456"));

        cut.WaitForAssertion(() => Assert.Contains("Second movie", cut.Markup));
        Assert.DoesNotContain("First movie", cut.Markup);
    }

    // Wraps the page's reads in substitutes that forward to the real services (or return nothing for the clips), so a
    // test can count how often the page read each part of the movie again after an edit.
    private sealed record ReadSpies(
        IMovieDetailQueryService Query,
        IMovieSceneService Scenes,
        IMovieHighlightService Highlights,
        IMovieApexService Apexes,
        IMovieClipService Clips,
        IImageServingService ImageServing,
        IJellyfinClient Jellyfin);

    private ReadSpies SpyOnReads(TestDbContextFactory factory, IImageServingService imageServing)
    {
        var realQuery = TestServices.MovieDetailQueryService(factory);
        var query = Substitute.For<IMovieDetailQueryService>();
        query.GetByCodeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(ci => realQuery.GetByCodeAsync(ci.Arg<string>(), ci.Arg<CancellationToken>()));
        query.GetCastAsync(Arg.Any<Movie>(), Arg.Any<CancellationToken>()).Returns(ci => realQuery.GetCastAsync(ci.Arg<Movie>(), ci.Arg<CancellationToken>()));
        query.GetCastAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(ci => realQuery.GetCastAsync(ci.Arg<int>(), ci.Arg<CancellationToken>()));
        query.GetMovieTagsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(ci => realQuery.GetMovieTagsAsync(ci.Arg<int>(), ci.Arg<CancellationToken>()));
        Services.AddSingleton(query);

        var scenes = Substitute.For<IMovieSceneService>();
        scenes.GetScenesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<SceneItem>>([]));
        scenes.GetCastOptionsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<SceneActorItem>>([]));
        Services.AddSingleton(scenes);
        var highlights = Substitute.For<IMovieHighlightService>();
        highlights.GetHighlightsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<HighlightItem>>([]));
        Services.AddSingleton(highlights);
        var apexes = Substitute.For<IMovieApexService>();
        apexes.GetApexesAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<IReadOnlyList<ApexItem>>([]));
        Services.AddSingleton(apexes);
        var clips = Substitute.For<IMovieClipService>();
        clips.GetClipsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(new MovieClips([], [], []));
        Services.AddSingleton(clips);

        var jellyfin = Services.GetRequiredService<IJellyfinClient>();
        jellyfin.GetWebUrlAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns("http://jellyfin/web");
        imageServing.GetPosterVersionAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns("v1");
        return new ReadSpies(query, scenes, highlights, apexes, clips, imageServing, jellyfin);
    }

    private static async Task AssertEveryPartReadTimesAsync(ReadSpies spies, ITestLocalLibrary library, int times, int castTimes)
    {
        await spies.Query.Received(times).GetByCodeAsync("ABC-123", Arg.Any<CancellationToken>());
        await spies.ImageServing.Received(times).GetPosterVersionAsync("ABC-123", Arg.Any<CancellationToken>());
        await spies.Clips.Received(times).GetClipsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await spies.Jellyfin.Received(times).GetWebUrlAsync("item", "server", Arg.Any<CancellationToken>());
        await library.Received(times).ListExtraFanartFileNamesAsync("ABC-123", Arg.Any<CancellationToken>());
        await spies.Query.Received(castTimes).GetCastAsync(Arg.Any<Movie>(), Arg.Any<CancellationToken>());
    }

    private static Movie JellyfinLinkedMovie() => new()
    {
        Code = "ABC-123",
        Status = MovieStatus.Got,
        MetaSourceName = "Local",
        MetaGenres = "Drama",
        MetaActresses = "Mikami Yua",
        JellyfinItemId = "item",
        JellyfinServerId = "server",
    };

    [Fact]
    public async Task AddingATag_ReadsOnlyTheMovieRowAgain()
    {
        var imageServing = Substitute.For<IImageServingService>();
        using var factory = SetUpServices(imageServing: imageServing);
        await factory.AddRangeAsync(new Tag { Name = "Solo" }, JellyfinLinkedMovie());
        var spies = SpyOnReads(factory, imageServing);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        await AssertEveryPartReadTimesAsync(spies, localLibraryClient, times: 1, castTimes: 1);

        cut.Find("button.movie-detail-edit-tags-btn").Click();
        cut.Find("input.tag-search-input").Input("Solo");
        cut.WaitForElement(".tag-search-candidate").Click();

        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll("button.movie-detail-badge"), b => b.TextContent.Trim() == "Solo"));
        await spies.Query.Received(2).GetByCodeAsync("ABC-123", Arg.Any<CancellationToken>());
        await spies.ImageServing.Received(1).GetPosterVersionAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await spies.Clips.Received(1).GetClipsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await spies.Scenes.Received(1).GetCastOptionsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await spies.Jellyfin.Received(1).GetWebUrlAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await spies.Query.Received(1).GetCastAsync(Arg.Any<Movie>(), Arg.Any<CancellationToken>());
        await localLibraryClient.Received(1).ListExtraFanartFileNamesAsync("ABC-123", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TogglingTheStatus_ReadsOnlyTheMovieRowAgain_AndTheBadgeFollows()
    {
        var imageServing = Substitute.For<IImageServingService>();
        using var factory = SetUpServices(imageServing: imageServing);
        await factory.AddAsync(JellyfinLinkedMovie());
        var spies = SpyOnReads(factory, imageServing);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        Assert.Equal("Got", cut.Find(".movie-detail-badge-status-got").TextContent.Trim());

        cut.FindAll("button").Single(b => b.TextContent.Contains("Mark as Wanted")).Click();

        cut.WaitForAssertion(() => Assert.Equal("Wanted", cut.Find(".movie-detail-badge-status-missing").TextContent.Trim()));
        Assert.Contains("Mark as Got", cut.Markup);
        await spies.Query.Received(2).GetByCodeAsync("ABC-123", Arg.Any<CancellationToken>());
        await spies.ImageServing.Received(1).GetPosterVersionAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await spies.Clips.Received(1).GetClipsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await spies.Jellyfin.Received(1).GetWebUrlAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await spies.Query.Received(1).GetCastAsync(Arg.Any<Movie>(), Arg.Any<CancellationToken>());
        await localLibraryClient.Received(1).ListExtraFanartFileNamesAsync("ABC-123", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AddingACastMember_ReadsTheCastAndClipsAgain_ButNotThePosterJellyfinOrImages()
    {
        var imageServing = Substitute.For<IImageServingService>();
        using var factory = SetUpServices(imageServing: imageServing);
        var mikami = new Actor { FirstName = "Yua", LastName = "Mikami" };
        await factory.AddRangeAsync(mikami, new Actor { FirstName = "Yui", LastName = "Hatano" }, JellyfinLinkedMovie());
        var spies = SpyOnReads(factory, imageServing);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        cut.Find("button.movie-detail-edit-cast-btn").Click();
        cut.Find("input.cast-search-input").Input("Hatano");
        cut.WaitForElement(".cast-search-candidate").Click();

        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".movie-detail-cast-name"), n => n.TextContent.Trim() == "Hatano Yui"));
        await spies.Query.Received(2).GetCastAsync(Arg.Any<Movie>(), Arg.Any<CancellationToken>());
        await spies.Clips.Received(2).GetClipsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await spies.Scenes.Received(2).GetCastOptionsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
        await spies.ImageServing.Received(1).GetPosterVersionAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await spies.Jellyfin.Received(1).GetWebUrlAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await localLibraryClient.Received(1).ListExtraFanartFileNamesAsync("ABC-123", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Rescanning_ReadsEveryPartAgain()
    {
        var imageServing = Substitute.For<IImageServingService>();
        using var factory = SetUpServices(imageServing: imageServing);
        await factory.AddAsync(JellyfinLinkedMovie());
        var spies = SpyOnReads(factory, imageServing);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        await ClickToolbarMenuItemAsync(cut, "Refresh", "Rescan");

        cut.WaitForAssertion(() => spies.Query.Received(2).GetByCodeAsync("ABC-123", Arg.Any<CancellationToken>()));
        await AssertEveryPartReadTimesAsync(spies, localLibraryClient, times: 2, castTimes: 2);
    }

    [Fact]
    public async Task AnotherMoviesPage_IsNotOverwrittenByThePreviousMoviesLateLoad()
    {
        var imageServing = Substitute.For<IImageServingService>();
        using var factory = SetUpServices(imageServing: imageServing);
        await factory.AddRangeAsync(
            new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got, MetaTitle = "First movie" },
            new Movie { Id = 2, Code = "DEF-456", Status = MovieStatus.Got, MetaTitle = "Second movie" });
        var spies = SpyOnReads(factory, imageServing);
        var late = new TaskCompletionSource<MovieClips>();
        spies.Clips.GetClipsAsync(1, Arg.Any<CancellationToken>()).Returns(late.Task);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        cut.Render(p => p.Add(x => x.RouteCode, "DEF-456"));
        cut.WaitForAssertion(() => Assert.Contains("Second movie", cut.Find("h1.movie-detail-title").TextContent));
        await cut.InvokeAsync(() => late.SetResult(new MovieClips([new SceneItem(1, 0, "Late scene", null, 0, 60, 60)], [], [])));
        cut.Render();

        Assert.Contains("Second movie", cut.Find("h1.movie-detail-title").TextContent);
        Assert.DoesNotContain("Late scene", cut.Markup);
        // The first movie's load stopped where it was overtaken.
        await spies.Scenes.DidNotReceive().GetCastOptionsAsync(1, Arg.Any<CancellationToken>());
        await spies.Scenes.Received(1).GetCastOptionsAsync(2, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OpeningAnotherMovie_WhileTheClosedPlayersTagsLoad_KeepsTheOtherMoviesPage()
    {
        var imageServing = Substitute.For<IImageServingService>();
        using var factory = SetUpServices(imageServing: imageServing);
        await factory.AddRangeAsync(
            new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got, LocalFileSizeBytes = 1_000_000, MetaActresses = "First Person" },
            new Movie { Id = 2, Code = "DEF-456", Status = MovieStatus.Got, MetaActresses = "Second Person" });
        var spies = SpyOnReads(factory, imageServing);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        var tags = new TaskCompletionSource<List<MovieTag>>();
        var second = new TaskCompletionSource<Movie?>();
        spies.Query.GetMovieTagsAsync(1, Arg.Any<CancellationToken>()).Returns(_ => tags.Task);
        spies.Query.GetByCodeAsync("DEF-456", Arg.Any<CancellationToken>()).Returns(_ => second.Task);

        var closing = cut.InvokeAsync(() => cut.FindComponent<VideoPlayerModal>().Instance.OnClose.InvokeAsync());
        cut.Render(p => p.Add(x => x.RouteCode, "DEF-456"));
        // The second movie is still loading, so the page has none.
        await cut.InvokeAsync(() => tags.SetResult([]));
        await closing;
        var movie = await TestServices.MovieDetailQueryService(factory).GetByCodeAsync("DEF-456");
        await cut.InvokeAsync(() => second.SetResult(movie));

        cut.WaitForAssertion(() => Assert.Equal("Second Person", Assert.Single(cut.FindAll(".movie-detail-cast-name")).TextContent.Trim()));
    }

    [Fact]
    public async Task AReloadThatOvertakesAnother_AlsoReadsWhatThatOneWasFor()
    {
        var imageServing = Substitute.For<IImageServingService>();
        using var factory = SetUpServices(imageServing: imageServing);
        await factory.AddAsync(JellyfinLinkedMovie());
        var spies = SpyOnReads(factory, imageServing);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        var late = new TaskCompletionSource<string>();
        imageServing.GetPosterVersionAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(_ => late.Task, _ => Task.FromResult("v3"));

        var full = cut.InvokeAsync(() => cut.FindComponent<MovieDetailToolbar>().Instance.OnReload.InvokeAsync(MovieParts.All));
        var tagsOnly = cut.InvokeAsync(() => cut.FindComponent<MovieGenresSection>().Instance.OnChanged.InvokeAsync());
        await tagsOnly;
        late.SetResult("v2");
        await full;

        cut.WaitForAssertion(() => Assert.EndsWith("v=v3", cut.Find(".movie-detail-poster img").GetAttribute("src")));
        // The first load and the overtaking one; the overtaken one never got that far.
        await spies.Clips.Received(2).GetClipsAsync(Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ChangingTheRouteCode_DropsAnNfoEditorLoadingStateOfThePreviousMovie()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaTitle = "First movie" },
            new Movie { Code = "DEF-456", Status = MovieStatus.Got, MetaTitle = "Second movie" });
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        cut.InvokeAsync(() => cut.FindComponent<NfoEditor>().Instance.LoadingChanged.InvokeAsync(true));
        Assert.Contains("Loading…", cut.Find(".page-toolbar").TextContent);

        cut.Render(p => p.Add(x => x.RouteCode, "DEF-456"));

        cut.WaitForAssertion(() => Assert.Contains("Second movie", cut.Markup));
        Assert.DoesNotContain("Loading…", cut.Find(".page-toolbar").TextContent);
    }

    [Fact]
    public void ToolbarDialogs_OpenAndCloseAndOpenAgain_ThroughTheOneDialogValue()
    {
        using var factory = SetUpServices();
        factory.Add(new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaTitle = "A title" });
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        cut.WaitForAssertion(() => Assert.False(cut.Find("button[aria-label='Edit metadata']").HasAttribute("disabled")));

        for (var round = 0; round < 2; round++)
        {
            cut.Find("button[aria-label='Edit metadata']").Click();
            Assert.Equal("Edit Metadata", cut.Find(".modal-shell-title").TextContent.Trim());
            cut.FindAll("button").First(b => b.TextContent.Trim() == "Cancel").Click();
            Assert.Empty(cut.FindAll(".modal-shell-backdrop"));

            cut.FindAll("button.page-toolbar-btn").Single(b => b.TextContent.Contains("Media Info")).Click();
            Assert.Equal("Media Info", cut.Find(".modal-shell-title").TextContent.Trim());
            cut.Find(".modal-shell-close-btn").Click();
            Assert.Empty(cut.FindAll(".modal-shell-backdrop"));

            ToolbarMenuTrigger(cut, "Tools").Click();
            cut.FindAll(".toolbar-menu-item").Single(b => b.TextContent.Trim() == "Repair Video").Click();
            // The title is followed by its info tip, whose circled "i" is text too.
            cut.WaitForAssertion(() => Assert.StartsWith("Repair Video", cut.Find(".modal-shell-title").TextContent.Trim()));
            cut.Find(".modal-shell-close-btn").Click();
            Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
        }
    }

    [Fact]
    public void OnlyOneDialogIsOpen_AndOpeningAnotherMovieClosesIt()
    {
        using var factory = SetUpServices();
        factory.AddRange(
            new Movie { Code = "ABC-123", Status = MovieStatus.Got, MetaTitle = "First movie" },
            new Movie { Code = "DEF-456", Status = MovieStatus.Got, MetaTitle = "Second movie" });
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        cut.WaitForAssertion(() => Assert.False(cut.Find("button[aria-label='Edit metadata']").HasAttribute("disabled")));
        cut.Find("button[aria-label='Edit metadata']").Click();
        Assert.Single(cut.FindAll(".modal-shell-backdrop"));

        cut.Render(p => p.Add(x => x.RouteCode, "DEF-456"));

        cut.WaitForAssertion(() => Assert.Contains("Second movie", cut.Find("h1.movie-detail-title").TextContent));
        Assert.Empty(cut.FindAll(".modal-shell-backdrop"));
    }

    [Fact]
    public void UntilTheMovieLoads_ShowsThePageFrame_NotNotFound()
    {
        using var factory = SetUpServices();
        var query = Substitute.For<IMovieDetailQueryService>();
        var pending = new TaskCompletionSource<Movie?>();
        query.GetByCodeAsync("ABP-001", Arg.Any<CancellationToken>()).Returns(pending.Task);
        query.GetCastAsync(Arg.Any<Movie>(), Arg.Any<CancellationToken>()).Returns(new List<MovieCastEntry>());
        Services.AddSingleton(query);

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABP-001"));

        Assert.NotNull(cut.Find(".movie-detail-frame[aria-busy] h1.movie-detail-title .skeleton"));
        Assert.Contains("All movies", cut.Find(".page-toolbar").TextContent);
        Assert.DoesNotContain("Movie not found", cut.Markup);
        Assert.DoesNotContain("Loading…", cut.Markup);

        pending.SetResult(new Movie { Id = 1, Code = "ABP-001", MetaTitle = "A Title", Status = MovieStatus.Got });

        cut.WaitForAssertion(() => Assert.Contains("A Title", cut.Find("h1.movie-detail-title").TextContent));
        Assert.Empty(cut.FindAll("[aria-busy] .movie-detail-title"));
    }

    [Fact]
    public void TheHandedOverFirstScreen_RoundTripsThroughJson_WithTheMoviesFilesTagsAndClips()
    {
        // What [PersistentState] does with it between the prerender and the interactive render: the back-references
        // (a file's or tag link's movie, a parent tag's subtags) would otherwise make the graph cycle.
        var parent = new Tag { Id = 1, Name = "Cosplay" };
        var tag = new Tag { Id = 2, Name = "Maid", ParentTagId = 1, ParentTag = parent };
        parent.Subtags.Add(tag);
        var movie = new Movie { Id = 5, Code = "ABP-001", MetaTitle = "A Title", Status = MovieStatus.Got, PosterVersion = "grid" };
        movie.MovieFiles.Add(new MovieFile { Id = 9, MovieId = 5, Movie = movie, FileName = "ABP-001.mkv" });
        var link = new MovieTag { MovieId = 5, Movie = movie, TagId = 2, Tag = tag };
        movie.MovieTags.Add(link);
        tag.MovieTags.Add(link);
        var screen = new MovieDetail.MovieDetailFirstScreen(
            "ABP-001", movie, null, R18DevRelatedReleases.None, "v1", "hash", null, [new MovieCastEntry("Mikami Yua", 3, true)],
            [new SceneItem(1, 0, "Scene 1", null, 0, 60, 60) { ExcludedTagIds = new HashSet<int> { 2 } }],
            [new SceneActorItem(3, "Mikami Yua")],
            [new HighlightItem(4, 0, "Highlight", null, 10, 20, false, 0)],
            [new ApexItem(6, 0, 15, [new SceneTagItem(2, "Maid", "Cosplay")])],
            new MovieWatched(3, 8640, new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc)));

        var back = HandoverJson.RoundTrip(screen);

        Assert.Equal("A Title", back.Movie!.DisplayName);
        Assert.Equal("ABP-001.mkv", Assert.Single(back.Movie.MovieFiles).FileName);
        Assert.Equal("Cosplay", Assert.Single(back.Movie.MovieTags).Tag.ParentTag!.Name);
        Assert.Equal("Mikami Yua", Assert.Single(back.Cast).Name);
        Assert.Equal("hash", back.PosterBlurHash);
        Assert.Equal("grid", back.Movie.PosterVersion);
        Assert.Contains(2, Assert.Single(back.Scenes).ExcludedTagIds);
        Assert.Equal("Highlight", Assert.Single(back.Highlights).DisplayTitle);
        Assert.Equal("Maid", Assert.Single(Assert.Single(back.Apexes).Tags).Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheQueriesOfAPageLoad_DontGrowWithTheHighlights(bool interactive)
    {
        Interactive = interactive;
        var selects = new SelectCommandCounter();
        using var factory = SetUpServices(interceptors: selects);
        using var queue = TestServices.SceneMediaQueue(Substitute.For<IServiceScopeFactory>(), Microsoft.Extensions.Logging.Abstractions.NullLogger<Javbuddy.Services.SceneMedia.SceneMediaQueue>.Instance);
        var trickplay = new HighlightTrickplayService(factory, new TrickplayStore(factory, new InMemoryObjectStoreProvider(), TimeProvider.System), Substitute.For<ITrickplayGenerator>(), queue);
        Services.AddSingleton<IHighlightTrickplayService>(trickplay);
        Services.AddSingleton<Javbuddy.Services.SceneMedia.IMovieClipMediaQueueService>(sp => new Javbuddy.Services.SceneMedia.MovieClipMediaQueueService(
            sp.GetRequiredService<Javbuddy.Services.SceneMedia.ISceneMediaService>(), sp.GetRequiredService<Javbuddy.Services.SceneMedia.IHighlightMediaService>(),
            sp.GetRequiredService<Javbuddy.Services.SceneMedia.IApexMediaService>(), trickplay, queue));
        await using (var db = await factory.CreateDbContextAsync())
        {
            foreach (var (code, count) in new[] { ("WRM-000", 3), ("FEW-001", 3), ("LOT-040", 40) })
            {
                var movie = new Movie { Code = code, Status = MovieStatus.Got, LocalFileSizeBytes = 1, MediaDurationSeconds = 3600 };
                movie.MovieFiles.Add(new MovieFile { FileName = $"{code}.mp4", IsPrimary = true, DurationSeconds = 3600, Width = 1920, Height = 1080 });
                db.Movies.Add(movie);
                await db.SaveChangesAsync();
                db.MovieHighlights.AddRange(Enumerable.Range(0, count).Select(i => new MovieHighlight { MovieId = movie.Id, StartSeconds = i * 60, EndSeconds = i * 60 + 30 }));
                await db.SaveChangesAsync();
            }
        }

        async Task<int> LoadAsync(string code, int highlights)
        {
            selects.Reset();
            var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, code));
            cut.WaitForAssertion(() => Assert.Contains($"Highlights ({highlights})", cut.Markup));
            var count = selects.Count;
            await DisposeComponentsAsync();
            return count;
        }

        // The first load of a process also fills what the app keeps in memory.
        await LoadAsync("WRM-000", 3);
        Assert.Equal(await LoadAsync("FEW-001", 3), await LoadAsync("LOT-040", 40));
    }

    [Fact]
    public async Task AnActorTagSetInTheClipEditor_ReachesTheCastAndTheSceneCards()
    {
        using var factory = SetUpServices();
        int sceneId, actorId, tagId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalFileSizeBytes = 1, MediaDurationSeconds = 3600, MetaActresses = "Mei" };
            var actor = new Actor { FirstName = "Mei" };
            var tag = new Tag { Name = "Blonde", IsActorTag = true };
            db.AddRange(movie, actor, tag);
            await db.SaveChangesAsync();
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actor.Id });
            var scene = new Scene { MovieId = movie.Id, StartSeconds = 0 };
            db.Scenes.Add(scene);
            await db.SaveChangesAsync();
            (sceneId, actorId, tagId) = (scene.Id, actor.Id, tag.Id);
        }
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".movie-scenes-grid .movie-scenes-card")));
        Assert.DoesNotContain("Blonde", cut.Markup);

        // What the editor does on a save: stores the tag, then reports the clips it read again.
        await TestServices.ActorTagService(factory).SetAsync(ActorTagLevel.Scene, sceneId, actorId, [tagId]);
        var section = cut.FindComponent<MovieScenesSection>();
        await cut.InvokeAsync(() => section.Instance.OnScenesChanged.InvokeAsync([.. section.Instance.Scenes]));

        cut.WaitForAssertion(() => Assert.Contains("Blonde", cut.Find(".movie-scenes-grid .actor-hover-popover").TextContent));
        Assert.Contains("Blonde", cut.Find(".movie-detail-cast-grid .actor-pill-clip").TextContent);
    }

    [Fact]
    public async Task TheActorTagsHandedOverByThePrerender_AreNotReadAgain()
    {
        using var factory = SetUpServices();
        var tags = Substitute.For<IActorTagService>();
        Services.AddSingleton(tags);
        var movie = new Movie { Id = 5, Code = "ABP-001", MetaTitle = "A Title", Status = MovieStatus.Got };

        // bUnit doesn't supply [PersistentState] values, so the component starts with them.
        ComponentFactories.Add(() => new MovieDetail
        {
            PrerenderedFirstScreen = new MovieDetail.MovieDetailFirstScreen(
                "ABP-001", movie, null, R18DevRelatedReleases.None, "v1", null, null, [new MovieCastEntry("Mei", 3, false)], [], [], [], [], null),
            PrerenderedActorTags = new MovieActorTags([new ActorTagRow(ActorTagLevel.Movie, 5, 3, 7)], [new ActorTagListItem(7, "Tall", 1)]),
        });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABP-001"));

        Assert.Equal("Tall", cut.Find(".actor-pill").TextContent);
        await tags.DidNotReceiveWithAnyArgs().GetForMovieAsync(default, default);
    }

    // Movie Detail with one cast member, whose actor tag reads the test answers itself after the first load's.
    private async Task<(IRenderedComponent<MovieDetail> Cut, List<TaskCompletionSource<MovieActorTags>> Reads, Func<string, MovieActorTags> Tagged)> RenderWithHeldTagReadsAsync(TestDbContextFactory factory)
    {
        int movieId, actorId;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "ABC-123", Status = MovieStatus.Got, LocalFileSizeBytes = 1, MetaActresses = "Mei" };
            var actor = new Actor { FirstName = "Mei" };
            db.AddRange(movie, actor, new Movie { Code = "DEF-456", Status = MovieStatus.Got, MetaTitle = "Second movie", MetaActresses = "Mei" });
            await db.SaveChangesAsync();
            db.MovieActors.AddRange(db.Movies.Select(m => m.Id).ToList().Select(id => new MovieActor { MovieId = id, ActorId = actor.Id }));
            await db.SaveChangesAsync();
            (movieId, actorId) = (movie.Id, actor.Id);
        }
        var reads = new List<TaskCompletionSource<MovieActorTags>>();
        var tags = Substitute.For<IActorTagService>();
        tags.GetForMovieAsync(default, default).ReturnsForAnyArgs(MovieActorTags.None);
        Services.AddSingleton(tags);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".movie-detail-cast-name")));
        tags.GetForMovieAsync(movieId, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            reads.Add(new TaskCompletionSource<MovieActorTags>());
            return reads[^1].Task;
        });
        return (cut, reads, name => new MovieActorTags([new ActorTagRow(ActorTagLevel.Movie, movieId, actorId, 7)], [new ActorTagListItem(7, name, 1)]));
    }

    private static Task ReportApexesAsync(IRenderedComponent<MovieDetail> cut) =>
        cut.InvokeAsync(() => cut.FindComponent<VideoPlayerModal>().Instance.OnApexesChanged.InvokeAsync([]));

    [Fact]
    public async Task AnOlderActorTagRead_DoesNotReplaceANewerOne()
    {
        using var factory = SetUpServices();
        var (cut, reads, tagged) = await RenderWithHeldTagReadsAsync(factory);

        var older = ReportApexesAsync(cut);
        var newer = ReportApexesAsync(cut);
        await cut.InvokeAsync(() => reads[1].SetResult(tagged("Newer")));
        await newer;
        await cut.InvokeAsync(() => reads[0].SetResult(tagged("Older")));
        await older;

        Assert.Equal("Newer", cut.Find(".actor-pill").TextContent);
    }

    [Fact]
    public async Task AFailedActorTagRead_DoesNotHideTheOneItOvertook()
    {
        using var factory = SetUpServices();
        var (cut, reads, tagged) = await RenderWithHeldTagReadsAsync(factory);

        var saved = ReportApexesAsync(cut);
        // As a refresh after generated media does, whose errors are only logged.
        var refresh = ReportApexesAsync(cut);
        await cut.InvokeAsync(() => reads[1].SetException(new InvalidOperationException("database is locked")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => refresh);
        await cut.InvokeAsync(() => reads[0].SetResult(tagged("Saved")));
        await saved;

        Assert.Equal("Saved", cut.Find(".actor-pill").TextContent);
    }

    [Fact]
    public async Task AnActorTagReadOfThePreviousMovie_IsNotShownOnTheNext()
    {
        using var factory = SetUpServices();
        var (cut, reads, tagged) = await RenderWithHeldTagReadsAsync(factory);

        var late = ReportApexesAsync(cut);
        cut.Render(p => p.Add(x => x.RouteCode, "DEF-456"));
        cut.WaitForAssertion(() => Assert.Contains("Second movie", cut.Markup));
        await cut.InvokeAsync(() => reads[0].SetResult(tagged("First movie's")));
        await late;

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".movie-detail-cast-name")));
        Assert.Empty(cut.FindAll(".actor-pill"));
    }

    [Fact]
    public async Task RemovingATagFromTheClips_ReadsTheActorTagsAgainWithThem()
    {
        using var factory = SetUpServices();
        var (cut, reads, tagged) = await RenderWithHeldTagReadsAsync(factory);

        var removing = cut.InvokeAsync(() => cut.FindComponent<MovieGenresSection>().Instance.OnClipsChanged.InvokeAsync());
        cut.WaitForAssertion(() => Assert.Single(reads));
        await cut.InvokeAsync(() => reads[0].SetResult(tagged("Tall")));
        await removing;

        Assert.Equal("Tall", cut.Find(".actor-pill").TextContent);
    }

    [Fact]
    public void ActorTagsThePrerenderLeftOut_AreReadByTheInteractiveRender()
    {
        using var factory = SetUpServices();
        var tags = Substitute.For<IActorTagService>();
        tags.GetForMovieAsync(5, Arg.Any<CancellationToken>()).Returns(
            new MovieActorTags([new ActorTagRow(ActorTagLevel.Movie, 5, 3, 7)], [new ActorTagListItem(7, "Tall", 1)]));
        Services.AddSingleton(tags);
        ComponentFactories.Add(() => new MovieDetail
        {
            PrerenderedFirstScreen = new MovieDetail.MovieDetailFirstScreen(
                "ABP-001", new Movie { Id = 5, Code = "ABP-001", Status = MovieStatus.Got }, null, R18DevRelatedReleases.None, "v1", null, null,
                [new MovieCastEntry("Mei", 3, false)], [], [], [], [], null),
        });

        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABP-001"));

        cut.WaitForAssertion(() => Assert.Equal("Tall", cut.Find(".actor-pill").TextContent));
    }

    private static Movie PlayableMovie(int id, string code) =>
        new() { Id = id, Code = code, Status = MovieStatus.Got, LocalFileSizeBytes = 1_000_000, MediaDurationSeconds = 3600 };

    private static MovieClips OneSceneAndOneHighlight() => new(
        [new SceneItem(5, 0, "Scene", null, 750, 900, 900)],
        [new HighlightItem(6, 0, "Highlight", null, 700, 760, false, 0)],
        []);

    private void NavigateTo(string address) => Services.GetRequiredService<NavigationManager>().NavigateTo(address);

    [Theory]
    [InlineData("?scene=5", 750d)]
    [InlineData("?highlight=6", 700d)]
    [InlineData("?t=95.5", 95.5)]
    public async Task DeepLink_WhoseMovieLoadsAfterTheFirstRender_StillOpensThePlayer(string query, double expectedStart)
    {
        var imageServing = Substitute.For<IImageServingService>();
        using var factory = SetUpServices(imageServing: imageServing);
        await factory.AddAsync(PlayableMovie(1, "ABC-123"));
        var clips = new TaskCompletionSource<MovieClips>();
        var movie = new TaskCompletionSource<Movie?>();
        var spies = SpyOnReads(factory, imageServing);
        spies.Clips.GetClipsAsync(1, Arg.Any<CancellationToken>()).Returns(clips.Task);
        spies.Query.GetByCodeAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(movie.Task);
        NavigateTo("/movies/ABC-123" + query);
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        var loadedMovie = await TestServices.MovieDetailQueryService(factory).GetByCodeAsync("ABC-123");
        await cut.InvokeAsync(() => movie.SetResult(loadedMovie));
        await cut.InvokeAsync(() => clips.SetResult(OneSceneAndOneHighlight()));

        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<VideoPlayerModal>().Instance.Show));
        Assert.Equal(expectedStart, cut.FindComponent<VideoPlayerModal>().Instance.StartAtSeconds);

        // Closed, it stays closed while the address is the same.
        await cut.InvokeAsync(() => cut.FindComponent<VideoPlayerModal>().Instance.OnClose.InvokeAsync());
        cut.Render(p => p.Add(x => x.RouteCode, "ABC-123"));
        Assert.False(cut.FindComponent<VideoPlayerModal>().Instance.Show);
    }

    [Fact]
    public async Task ANewDeepLinkIntoTheSameMovie_OpensThePlayer()
    {
        var imageServing = Substitute.For<IImageServingService>();
        using var factory = SetUpServices(imageServing: imageServing);
        await factory.AddAsync(PlayableMovie(1, "ABC-123"));
        SpyOnReads(factory, imageServing).Clips.GetClipsAsync(1, Arg.Any<CancellationToken>()).Returns(OneSceneAndOneHighlight());
        NavigateTo("/movies/ABC-123");
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));
        Assert.False(cut.FindComponent<VideoPlayerModal>().Instance.Show);

        await cut.InvokeAsync(() => NavigateTo("/movies/ABC-123?scene=5"));

        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<VideoPlayerModal>().Instance.Show));
        Assert.Equal(750d, cut.FindComponent<VideoPlayerModal>().Instance.StartAtSeconds);
    }

    [Fact]
    public async Task ADeepLinkIntoAnotherMovie_OpensThePlayerThere_NotOnTheMovieBeingLeft()
    {
        var imageServing = Substitute.For<IImageServingService>();
        using var factory = SetUpServices(imageServing: imageServing);
        await factory.AddRangeAsync(PlayableMovie(1, "ABC-123"), PlayableMovie(2, "DEF-456"));
        SpyOnReads(factory, imageServing);
        NavigateTo("/movies/ABC-123");
        var cut = Render<MovieDetail>(p => p.Add(x => x.RouteCode, "ABC-123"));

        // The page being left still gets the new address's query.
        await cut.InvokeAsync(() => NavigateTo("/movies/DEF-456?t=95.5"));
        Assert.False(cut.FindComponent<VideoPlayerModal>().Instance.Show);
        cut.Render(p => p.Add(x => x.RouteCode, "DEF-456"));

        cut.WaitForAssertion(() => Assert.True(cut.FindComponent<VideoPlayerModal>().Instance.Show));
        var player = cut.FindComponent<VideoPlayerModal>().Instance;
        Assert.Equal(("DEF-456", (double?)95.5), (player.Code, player.StartAtSeconds));
    }
}
