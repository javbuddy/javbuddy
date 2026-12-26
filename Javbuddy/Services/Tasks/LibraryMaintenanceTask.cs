using Javbuddy.Data;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Tasks;

/// <summary>Deletes cover crops of movies that are gone, and actor image originals in the durable object store that no ActorImage or
/// ActorPhoto row references: left behind by a save interrupted between writing the
/// file and its row, or by a database reset. An original is only deleted once older than a day,
/// since a save writes it before its row (or, for a photo upload, just after). Also removes temporary files a crash or
/// kill left behind that were too new for the sweep at startup (<see cref="StartupTempFiles"/>).</summary>
public sealed class LibraryMaintenanceTask(
    IDbContextFactory<AppDbContext> dbFactory,
    IActorImageDataStore dataStore,
    IMovieCoverStore movieCovers,
    TempFolders tempFolders,
    ILogger<LibraryMaintenanceTask> logger,
    TimeProvider timeProvider) : IScheduledTask
{
    private static readonly TimeSpan UnreferencedSourceMaxAge = TimeSpan.FromDays(1);

    public string Name => "Library Maintenance";

    public string Slug => "library-maintenance";

    public string Description => "Deletes stored actor image originals that no actor portrait or photo uses any more, cover crops of deleted movies, and temporary files left over from an interrupted run.";

    public TimeSpan GetInterval() => TimeSpan.FromHours(24);

    public async Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress)
    {
        // Uploads in progress wait in the staging folder, however long ago it was made.
        var leftovers = StartupTempFiles.Sweep(tempFolders, StartupTempFiles.SweepAge, timeProvider.GetUtcNow().UtcDateTime, logger, inUse: dataStore.StagingPath);

        const string stage = "Deleting unreferenced actor image originals";
        progress.Report(new TaskProgress(0, null, stage));

        // Listed before the rows are read: an original saved in between then still counts as referenced.
        var stored = new List<StoredActorImageSource>();
        await foreach (var item in dataStore.ListAsync(ct))
        {
            stored.Add(item);
        }

        HashSet<Guid> referenced;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            referenced = (await db.ActorImages.Where(a => a.SourceStorageId != null).Select(a => a.SourceStorageId!.Value).ToListAsync(ct))
                .Concat(await db.ActorPhotos.Where(p => p.SourceStorageId != null).Select(p => p.SourceStorageId!.Value).ToListAsync(ct))
                .ToHashSet();

            // A copy of a cached image is stored under that image's cache storage id. Rows from a database backup made before the
            // copy don't point at it yet, and it may be the only file left: the Image Cache task links it again.
            referenced.UnionWith(await db.ActorImages.Where(a => a.SourceStorageId == null).Select(a => a.StorageId).ToListAsync(ct));
            foreach (var photo in await db.ActorPhotos.Where(p => p.SourceStorageId == null).Select(p => new { p.FullStorageId, p.ThumbStorageId }).ToListAsync(ct))
            {
                referenced.Add(photo.FullStorageId);
                referenced.Add(photo.ThumbStorageId);
            }
        }

        var cutoff = timeProvider.GetUtcNow() - UnreferencedSourceMaxAge;
        var deleted = 0;
        var checkedCount = 0;
        foreach (var item in stored)
        {
            ct.ThrowIfCancellationRequested();
            if (!referenced.Contains(item.StorageId) && item.LastModified < cutoff)
            {
                await dataStore.DeleteAsync(item.StorageId, item.Extension, ct);
                deleted++;
            }
            progress.Report(new TaskProgress(++checkedCount, stored.Count, stage));
        }

        var (crops, cropsDeleted) = await movieCovers.DeleteOrphansAsync(ReadMovieCodesAsync, UnreferencedSourceMaxAge, ct);

        return $"checked {stored.Count} actor image {(stored.Count == 1 ? "original" : "originals")} and {crops} cover {(crops == 1 ? "crop" : "crops")}, deleted {deleted + cropsDeleted} unreferenced"
            + (leftovers > 0 ? $"; removed {leftovers} leftover temporary {(leftovers == 1 ? "entry" : "entries")}" : "");

        async Task<List<string>> ReadMovieCodesAsync()
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            return await db.Movies.Select(m => m.Code).ToListAsync(ct);
        }
    }
}
