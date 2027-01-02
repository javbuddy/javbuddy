using Javbuddy.Models;
using Javbuddy.Services.ActorEnrichment;
using Javbuddy.Services.DeoVr;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Playback;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Tags;
using Javbuddy.Services.Tasks;
using Javbuddy.Services.Torrents.SortWizard;
using NSubstitute;

namespace Javbuddy.Tests.TestSupport;

/// <summary>Stand-ins for dependencies a test doesn't care about, answering what the real service does when its feature
/// isn't set up. A bare substitute answers "" for a string and null for a record, which can read as "configured".</summary>
public static class StandIns
{
    /// <summary>No library root is configured, so no movie has a folder or an .nfo.</summary>
    public static ITestLocalLibrary NoLocalLibrary()
    {
        var library = Substitute.For<ITestLocalLibrary>();
        library.GetRootPathsAsync(Arg.Any<CancellationToken>()).Returns([]);
        library.SetUnreachableFolders();
        library.ListMovieFoldersAsync(Arg.Any<CancellationToken>()).Returns([]);
        library.ResolveRootForCodeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((string?)null);
        library.ResolveMovieFolderPathAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((string?)null);
        library.ResolveMovieFolderWithRootAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((null, null));
        library.GetRawNfoAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((string?)null);
        library.ResolveNfoFilePathAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((string?)null);
        return library;
    }

    /// <summary>Every request fails as it does offline.</summary>
    public static IHttpClientFactory NoNetwork() =>
        new FakeHttpClientFactory(FakeHttpMessageHandler.Throwing(new HttpRequestException("Tests have no network.")));

    public static IJavinizerClient NoJavinizer()
    {
        var javinizer = Substitute.For<IJavinizerClient>();
        javinizer.GetBaseUrlAsync(Arg.Any<CancellationToken>()).Returns((string?)null);
        return javinizer;
    }

    public static IMediaServerClient NoMediaServer()
    {
        var mediaServer = Substitute.For<IMediaServerClient>();
        mediaServer.GetWebUrlAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns((string?)null);
        return mediaServer;
    }

    /// <summary>No source finds anything.</summary>
    public static IActorEnrichmentService NoEnrichment()
    {
        var enrichment = Substitute.For<IActorEnrichmentService>();
        enrichment.EnrichActorAsync(Arg.Any<int>(), Arg.Any<ActorEnrichmentOptions>(), Arg.Any<CancellationToken>())
            .Returns(ActorEnrichmentResult.Fail("No match found."));
        return enrichment;
    }

    /// <summary>No movie's .nfo conflicts with the database.</summary>
    public static INfoSyncService NfoSync()
    {
        var nfoSync = Substitute.For<INfoSyncService>();
        nfoSync.DetectAllMovieConflictsAsync(Arg.Any<IProgress<TaskProgress>?>(), Arg.Any<CancellationToken>())
            .Returns(new ActorNfoConflictBatchResult(0, 0, []));
        return nfoSync;
    }

    /// <summary>ffmpeg isn't installed: no frame can be extracted.</summary>
    public static IFfmpegClient NoFfmpeg()
    {
        var ffmpeg = Substitute.For<IFfmpegClient>();
        ffmpeg.ExtractFrameWebpAsync(Arg.Any<string>(), Arg.Any<double>(), Arg.Any<bool>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(FfmpegRunResult.Failed("ffmpeg not found."));
        return ffmpeg;
    }

    public static IDeoVrSettingsService DeoVrOff()
    {
        var settings = Substitute.For<IDeoVrSettingsService>();
        settings.GetEffectiveAsync(Arg.Any<CancellationToken>()).Returns(new DeoVrSettings { Enabled = false });
        return settings;
    }

    public static IWatchHistorySettingsService WatchHistory(bool enabled = true)
    {
        var settings = Substitute.For<IWatchHistorySettingsService>();
        settings.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(enabled);
        return settings;
    }

    public static IApexPlaybackSettingsService DefaultApexWindow()
    {
        var settings = Substitute.For<IApexPlaybackSettingsService>();
        settings.GetEffectiveAsync(Arg.Any<CancellationToken>()).Returns(ApexWindow.Default);
        return settings;
    }

    /// <summary>Serves every variant, and takes a cached row as current when it was made for the scene's window and file
    /// (no file on disk needed).</summary>
    public static ISceneMediaService SceneMedia()
    {
        var media = Substitute.For<ISceneMediaService>();
        media.ServesVariant(Arg.Any<string>()).Returns(true);
        media.IsCurrent(Arg.Any<CachedImage>(), Arg.Any<SceneMediaWindow>()).Returns(call => MatchesWindow(call.Arg<CachedImage>(), call.Arg<SceneMediaWindow>()));
        return media;
    }

    /// <summary>As <see cref="SceneMedia"/>, for highlights.</summary>
    public static IHighlightMediaService HighlightMedia()
    {
        var media = Substitute.For<IHighlightMediaService>();
        media.ServesVariant(Arg.Any<string>()).Returns(true);
        media.IsCurrent(Arg.Any<CachedImage>(), Arg.Any<SceneMediaWindow>()).Returns(call => MatchesWindow(call.Arg<CachedImage>(), call.Arg<SceneMediaWindow>()));
        return media;
    }

    public static bool MatchesWindow(CachedImage row, SceneMediaWindow window) =>
        row.SceneStartMs == window.StartMs && row.SceneEndMs == window.EndMs && window.Source.Matches(row.SourceIdentity);
}

/// <summary>The sort wizard's metadata editor lookups on an empty library: no tracked actors, every genre passes
/// through as new, no suggested tags.</summary>
public sealed class NullSortEditorLookup : ISortEditorLookupService
{
    public static readonly NullSortEditorLookup Instance = new();

    public Task<ActressViewDto?> ToActressDtoAsync(int actorId, CancellationToken ct = default) =>
        Task.FromResult<ActressViewDto?>(null);

    public Task<IReadOnlyList<TrackedActorMatch?>> MatchTrackedActorsAsync(IReadOnlyList<ActressViewDto> actresses, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<TrackedActorMatch?>>(actresses.Select(_ => (TrackedActorMatch?)null).ToList());

    public Task<IReadOnlyList<GenreResolution>> ResolveGenresAsync(IEnumerable<string?> names, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<GenreResolution>>(names
            .Select(n => n?.Trim())
            .OfType<string>()
            .Where(n => n.Length > 0)
            .Select(n => new GenreResolution(n, n, false))
            .ToList());

    public Task<string?> RefuseGenreAsync(string genre, CancellationToken ct = default) => Task.FromResult(TagNames.RefuseGenre(genre));

    public Task<IReadOnlyList<string>> GetTopTagsAsync(int count, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);
}
