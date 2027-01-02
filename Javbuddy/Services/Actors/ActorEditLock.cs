namespace Javbuddy.Services.Actors;

/// <summary>Keeps a merge of two actors and other changes of them apart. A merge holds it from its first read to its save. It
/// deletes one actor after handing over what it read of them, so anything added in between would go with that actor, although it
/// was reported as saved. What could do that holds it in the same way: another merge, an edit of an actor's names, profile,
/// aliases or favorite mark, a minnano-av.com import, a delete, removing all Jellyfin links, and every change of their portrait. An upload to the gallery
/// only holds it for its save. An edit made from values read before waiting must be put over the actor as they are once it has
/// the lock (<see cref="IActorService.UpdateAsync"/>), or it would undo what the merge filled in.
/// <para>Adding an actor by name (<see cref="IActorService.CreateAsync"/>) holds it too, from the check of the name to the save.
/// The unique index only refuses the same first and last name, not a name added at the same moment in the other order or as
/// another actor's alias.</para>
/// <para>Three writers of names don't take it, so a name they save at the same moment as another writer can end up with two
/// actors:</para>
/// <list type="bullet">
/// <item>Importing actors from the movies' casts (<see cref="IActorDiscoveryService.ImportCandidatesAsync"/>, and
/// <see cref="IActorDiscoveryService.ImportCastMemberAsync"/> through it) checks the new actors' names right before its save.</item>
/// <item>The scan before it (<see cref="IActorDiscoveryService.ScanFromMoviesAsync"/>) fills in missing Japanese names of actors
/// there are, without a check.</item>
/// <item>Enrichment (<see cref="ActorEnrichment.IActorEnrichmentService.EnrichActorAsync"/>, also for a batch) checks the aliases
/// it adds, but not the Japanese names and the r18.dev name.</item>
/// </list>
/// <para>All actors share it, so it must only be held for local work: download, decode and store a new original before taking
/// it, and delete replaced files and save the movies' casts after letting go. Take it before opening a transaction (on SQLite
/// the holder may be waiting for the write lock that transaction has), and no other in-process lock while holding it. A
/// singleton rather than static, so tests running at the same time don't wait for each other.</para>
/// <para>Three writers of picture rows don't take it, and don't need to:</para>
/// <list type="bullet">
/// <item>Deleting a movie with its unidentified performers (<see cref="PlaceholderActorCleanup"/>) runs in a transaction. That
/// transaction has the movie's row locked, which merging a performer changes too, so only one of them gets through. An upload
/// at that moment can only leave pictures of a performer who is gone, which the Image Cache task deletes.</item>
/// <item>The Image Cache task's cleanup only deletes rows whose actor doesn't exist, and checks that in the delete itself, so
/// rows a merge has just moved stay.</item>
/// <item><see cref="Images.CacheOnlyImageCopier"/> only fills in the original of rows that have none, and checks that in the
/// update itself. If the row was replaced or deleted, its copy is left unused, and Library Maintenance deletes it.</item>
/// </list></summary>
public sealed class ActorEditLock
{
    private readonly SemaphoreSlim semaphore = new(1, 1);

    /// <summary>Disposing the result lets go of it; doing that again changes nothing, so an edit can let go early, right after
    /// its save.</summary>
    public async Task<IDisposable> TakeAsync(CancellationToken ct)
    {
        await semaphore.WaitAsync(ct);
        return new Lease(semaphore);
    }

    private sealed class Lease(SemaphoreSlim semaphore) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0) semaphore.Release();
        }
    }
}
