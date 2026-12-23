using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Tags;

namespace Javbuddy.Components.Shared;

/// <summary>What one ClipEditor shows (the movie's clips as lists and as a tree, its cast and tags, the error line)
/// and how that is loaded, reloaded and changed.
///
/// Not thread-safe: every member is called on the editor's render context.</summary>
public sealed class ClipEditorState(
    IMovieClipService clipService,
    IMovieSceneService sceneService,
    IMovieApexService apexService,
    IActorTagService actorTagService,
    IClipTagInheritanceService tagInheritance,
    ISceneMediaService sceneMedia,
    IHighlightMediaService highlightMedia,
    IApexMediaService apexMedia) : IDisposable
{
    // The movie's tags changed while an operation was running (MovieTagsChangedAsync); reload once it's done.
    private bool reloadWhenIdle;
    private bool mediaReloading;
    private bool mediaReloadAgain;
    private int loadSequence;

    // The movie's own tags that pass down to every clip (ClipTagInheritance).
    private IReadOnlyList<SceneTagItem> movieTags = [];

    /// <summary>Runs after a full reload, before missing media is queued.</summary>
    public required Func<Task> OnReloaded { get; init; }

    /// <summary>Runs after a reload that only picked up new media versions.</summary>
    public required Func<Task> OnMediaReloaded { get; init; }

    /// <summary>Runs after a change that can alter the movie's tags through its clips.</summary>
    public required Func<Task> OnMovieTagsMayHaveChanged { get; init; }

    /// <summary>The editor's StateHasChanged.</summary>
    public required Action Render { get; init; }

    /// <summary>The editor's movie, kept current by it. Reads always use the latest value.</summary>
    public int MovieId { get; set; }

    public IReadOnlyList<SceneItem> Scenes { get; private set; } = [];
    public IReadOnlyList<HighlightItem> Highlights { get; private set; } = [];
    public IReadOnlyList<ApexItem> Apexes { get; private set; } = [];
    public IReadOnlyList<SceneActorItem> Cast { get; private set; } = [];
    public IReadOnlyList<ActorTagListItem> ActorTagLibrary { get; private set; } = [];
    public ClipActorTagsResult ActorTags { get; private set; } = new(new Dictionary<int, IReadOnlyList<EffectiveActorTag>>(), new Dictionary<int, IReadOnlyList<EffectiveActorTag>>(), new Dictionary<int, IReadOnlyList<EffectiveActorTag>>());
    public ClipTreeModel Tree { get; private set; } = new([], [], []);
    public ApexWindow DefaultApexWindow { get; private set; } = ApexWindow.Default;
    public bool Loaded { get; private set; }

    /// <summary>The message in the editor's error line, if any.</summary>
    public string? Error { get; set; }

    /// <summary>Whether a change is being saved; another one is ignored meanwhile.</summary>
    public bool Busy { get; private set; }

    /// <summary>Whether the editor is gone: whatever is still in flight then drops its result.</summary>
    public bool Disposed { get; private set; }

    /// <summary>Re-reads everything after the host changed it elsewhere (e.g. the cast).</summary>
    public async Task RefreshAsync()
    {
        await ReloadAsync();
        Render();
    }

    // All three lists every time: a change to one alters what the others roll up or inherit.
    public async Task ReloadAsync()
    {
        loadSequence++;
        (Scenes, Highlights, Apexes) = await clipService.GetClipsAsync(MovieId);
        DefaultApexWindow = await apexService.GetDefaultWindowAsync();
        Cast = await sceneService.GetCastOptionsAsync(MovieId);
        ActorTags = await actorTagService.GetEffectiveAsync(MovieId);
        ActorTagLibrary = await actorTagService.GetActorTagsAsync();
        movieTags = await tagInheritance.GetPropagatingMovieTagsAsync(MovieId);
        Tree = ClipTree.Build(Cast, Scenes, Highlights, Apexes, movieTags);
        Loaded = true;
        await OnReloaded();

        // Queued here too, not only on the host's page load, so a clip added or moved in the editor gets
        // its screenshot/preview while the host stays open.
        try
        {
            if (Scenes.Any(s => sceneMedia.IsMissingMedia(s.ThumbVersion, s.PreviewVersion)))
            {
                await sceneMedia.EnsureQueuedAsync(MovieId);
            }
            // Highlights always ask: queueing also covers their trickplay, which no image-cache mode switches off.
            if (Highlights.Any(h => h.ThumbVersion is null || h.PreviewVersion is null))
            {
                await highlightMedia.EnsureQueuedAsync(MovieId);
            }
            if (Apexes.Any(a => apexMedia.IsMissingMedia(a.ThumbVersion, a.PreviewVersion)))
            {
                await apexMedia.EnsureQueuedAsync(MovieId);
            }
        }
        catch (Exception)
        {
            // Screenshots are a convenience; the list works without them.
        }
    }

    // Re-read whenever a form opens: the cast may have changed since (e.g. Edit Cast on the Review card).
    public async Task ReloadCastAsync() => Cast = await sceneService.GetCastOptionsAsync(MovieId);

    // A finished media job only changes the media versions the three lists carry, so just those are re-read
    // (in one clip load): the cast, actor tags, default window and chapter probe are
    // untouched and the queue already holds whatever media is still missing. A burst of notifications (many
    // jobs finishing together) piles up behind the reload in flight and is answered by one more.
    public async Task ReloadMediaAsync()
    {
        if (Disposed) return;
        if (mediaReloading)
        {
            mediaReloadAgain = true;
            return;
        }

        mediaReloading = true;
        try
        {
            do
            {
                mediaReloadAgain = false;
                var movie = MovieId;
                var reloads = loadSequence;
                var clips = await clipService.GetClipsAsync(movie);

                // A full reload (a save, another movie) ran meanwhile and is newer than this one.
                if (Disposed || movie != MovieId || reloads != loadSequence) continue;

                (Scenes, Highlights, Apexes) = clips;
                Tree = ClipTree.Build(Cast, Scenes, Highlights, Apexes, movieTags);
                await OnMediaReloaded();
            }
            while (mediaReloadAgain && !Disposed);
        }
        catch (Exception)
        {
            // Thumbnails are a convenience; the next change or notification reads them again.
        }
        finally
        {
            mediaReloading = false;
        }
    }

    /// <summary>Re-reads what the clips inherit after the movie's own tags changed. With a save in flight it
    /// waits: RunAsync reloads once more when it's done.</summary>
    public Task MovieTagsChangedAsync()
    {
        if (Busy)
        {
            reloadWhenIdle = true;
            return Task.CompletedTask;
        }
        return RefreshAsync();
    }

    /// <summary>Runs one change, then reloads the whole tree; closeForm runs on success.</summary>
    public async Task RunAsync(Func<Task<(bool Success, string? Error, bool MovieTagsChanged)>> operation, Action? closeForm = null)
    {
        if (Busy) return;
        Busy = true;
        try
        {
            var (success, failure, movieTagsChanged) = await operation();
            if (success)
            {
                Error = null;
                closeForm?.Invoke();
                await ReloadAsync();
                if (movieTagsChanged) await OnMovieTagsMayHaveChanged();
            }
            else
            {
                Error = failure;
            }
        }
        catch (DatabaseMaintenanceException ex)
        {
            // Left to the error boundary around the editor, it would take the open form with it.
            Error = ex.Message;
        }
        finally
        {
            Busy = false;
        }
        // The movie's tags changed mid-save: reload even when the save failed, so the inherited chips aren't stale.
        if (reloadWhenIdle && !Disposed)
        {
            reloadWhenIdle = false;
            await RefreshAsync();
        }
    }

    public void Dispose() => Disposed = true;
}
