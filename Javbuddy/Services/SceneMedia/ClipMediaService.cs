using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Images;
using Javbuddy.Services.LocalLibrary;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.SceneMedia;

/// <summary>What scenes', highlights' and apexes' media services have in common: serve a clip's current image-cache
/// entry or queue it, queue the clips lacking one, and generate what's missing. A kind says how its clips are loaded,
/// which range each is sampled for and which queue job it is. The ffmpeg and cache work is
/// <see cref="ClipMediaGenerator"/>'s.</summary>
public abstract class ClipMediaService(
    IDbContextFactory<AppDbContext> dbFactory,
    ILibraryFolderResolver folderResolver,
    IFfmpegClient ffmpegClient,
    ILocalImageCache imageCache,
    IImageCacheMaintenanceService cacheMaintenance,
    TimeProvider timeProvider,
    string role)
{
    private readonly ClipMediaGenerator generator = new(dbFactory, folderResolver, ffmpegClient, imageCache, cacheMaintenance, timeProvider);

    protected IDbContextFactory<AppDbContext> DbFactory => dbFactory;

    protected IReadOnlyList<string> EnabledVariants => generator.EnabledVariants;

    /// <summary>A clip and the window its media has to be sampled for.</summary>
    protected sealed record ClipWindow(int ClipId, int MovieId, SceneMediaWindow Window);

    /// <summary>A clip to generate media for: the range to sample, and the window its rows get stamped with.</summary>
    protected sealed record ClipSample(int MovieId, double StartSeconds, double? EndSeconds, SceneMediaWindow Window);

    /// <summary>The clip's current window, or null when it's gone. Runs for every image served.</summary>
    protected abstract Task<ClipWindow?> LoadWindowAsync(AppDbContext db, int clipId, CancellationToken ct);

    /// <summary>What to generate for the clip, or null when it's gone.</summary>
    protected abstract Task<ClipSample?> LoadSampleAsync(AppDbContext db, int clipId, CancellationToken ct);

    protected abstract void Enqueue(ClipWindow clip);

    protected abstract void MarkFailed(int clipId, SceneMediaWindow window, bool fileNotFound);

    public bool ServesVariant(string variant) => EnabledVariants.Contains(variant);

    public bool IsCurrent(CachedImage row, SceneMediaWindow window) => generator.IsCurrent(row, window);

    public virtual async Task<string?> GetFilePathAsync(int clipId, string variant, CancellationToken ct = default) =>
        (await FindFileAsync(clipId, variant, ct)).Path;

    /// <summary>The path of the clip's current file; else queues the clip and gives its movie.</summary>
    protected async Task<(string? Path, int? QueuedMovieId)> FindFileAsync(int clipId, string variant, CancellationToken ct)
    {
        if (!ServesVariant(variant)) return (null, null);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await LoadWindowAsync(db, clipId, ct) is not { } clip) return (null, null);

        // EF.Constant, here and below: the role is fixed per service, so it goes into the SQL as a literal.
        var row = await db.CachedImages.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Role == EF.Constant(role) && c.Index == clipId && c.Variant == variant, ct);
        if (row is not null && IsCurrent(row, clip.Window))
        {
            return (imageCache.GetStoragePath(row), null);
        }

        Enqueue(clip);
        return (null, clip.MovieId);
    }

    public Task EnsureQueuedAsync(int movieId, CancellationToken ct = default) => EnsureQueuedForMoviesAsync([movieId], ct);

    public abstract Task EnsureQueuedForMoviesAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct = default);

    /// <summary>Queues each of the clips lacking a current entry for an enabled variant. <paramref name="loadWindows"/>
    /// gives the clips' windows, in the order to queue them; it runs after the cache rows are read.</summary>
    protected async Task EnqueueMissingAsync(AppDbContext db, List<int> ids, Func<Task<IEnumerable<ClipWindow>>> loadWindows, CancellationToken ct)
    {
        var variants = EnabledVariants;
        var rows = (await db.CachedImages.AsNoTracking().Where(c => c.Role == EF.Constant(role) && ids.Contains(c.Index)).ToListAsync(ct))
            .ToLookup(r => r.Index);
        foreach (var clip in await loadWindows())
        {
            var current = rows[clip.ClipId].Where(r => IsCurrent(r, clip.Window)).Select(r => r.Variant).ToHashSet();
            if (!variants.All(current.Contains))
            {
                Enqueue(clip);
            }
        }
    }

    public virtual async Task<int?> GenerateAsync(int clipId, CancellationToken ct = default)
    {
        ClipSample clip;
        List<CachedImage> rows;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            if (await LoadSampleAsync(db, clipId, ct) is not { } loaded) return null;
            clip = loaded;
            rows = await db.CachedImages.AsNoTracking().Where(c => c.Role == EF.Constant(role) && c.Index == clipId).ToListAsync(ct);
        }

        var outcome = await generator.GenerateAsync(role, clipId, clip.MovieId, clip.StartSeconds, clip.EndSeconds, clip.Window, rows, ct);
        if (outcome.FailedAny) MarkFailed(clipId, clip.Window, outcome.FileNotFound);
        return outcome.WroteAny ? clip.MovieId : null;
    }

    protected Task DeleteAsync(int clipId, CancellationToken ct) => generator.DeleteAsync(role, clipId, ct);
}
