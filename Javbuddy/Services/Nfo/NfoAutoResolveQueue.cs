using System.Threading.Channels;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.Nfo;

public interface INfoAutoResolveQueue
{
    /// <summary>Hands over movies whose .nfo may lack something Javbuddy has, and returns at once. Whether their files are
    /// written depends on the "Resolve .nfo drift automatically" setting.</summary>
    void Enqueue(IReadOnlyCollection<int> movieIds);
}

/// <summary>Writes Javbuddy's metadata into the .nfo files of the queued movies, one at a time in the background, as far as
/// the setting allows (<see cref="NfoAutoResolveMode"/>). A movie waits until it has been left alone for a few seconds, so a
/// series of edits gives one write and one entry in its .nfo history. What is still queued when Javbuddy stops is found
/// again by the next library rescan: Movie.NfoImportedLastWriteUtc says which imports aren't written back yet.</summary>
public sealed class NfoAutoResolveQueue(
    IServiceScopeFactory scopeFactory,
    ILogger<NfoAutoResolveQueue> logger,
    DatabaseMaintenanceGate maintenanceGate,
    MovieChangeNotifier movieChanges,
    TimeProvider timeProvider) : BackgroundService, INfoAutoResolveQueue
{
    /// <summary>How long a movie has to be left alone before its file is written.</summary>
    public static readonly TimeSpan QuietTime = TimeSpan.FromSeconds(5);

    private readonly Channel<int> channel = Channel.CreateUnbounded<int>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Dictionary<int, DateTimeOffset> waiting = [];
    private bool reportedNotWritten;

    public void Enqueue(IReadOnlyCollection<int> movieIds)
    {
        var due = timeProvider.GetUtcNow() + QuietTime;
        foreach (var movieId in movieIds)
        {
            bool added;
            lock (waiting)
            {
                added = !waiting.ContainsKey(movieId);
                waiting[movieId] = due;
            }
            if (added) channel.Writer.TryWrite(movieId);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var movieId in channel.Reader.ReadAllAsync(stoppingToken))
            {
                if (!await WaitUntilQuietAsync(movieId, stoppingToken)) continue;
                try
                {
                    await ResolveAsync(movieId, stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Resolving the .nfo drift of movie {MovieId} failed", movieId);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Takes the movie off the queue once nothing has queued it again for <see cref="QuietTime"/>. False when
    /// it was handled along with an earlier one (<see cref="TakeAllDue"/>).</summary>
    private async Task<bool> WaitUntilQuietAsync(int movieId, CancellationToken ct)
    {
        while (true)
        {
            TimeSpan left;
            lock (waiting)
            {
                if (!waiting.TryGetValue(movieId, out var due)) return false;
                left = due - timeProvider.GetUtcNow();
                if (left <= TimeSpan.Zero)
                {
                    // Removed first, so a change that lands during the write queues the movie again.
                    waiting.Remove(movieId);
                    return true;
                }
            }
            await Task.Delay(left, timeProvider, ct);
        }
    }

    /// <summary>Takes every movie off the queue whose turn has come.</summary>
    private List<int> TakeAllDue()
    {
        var now = timeProvider.GetUtcNow();
        lock (waiting)
        {
            var due = waiting.Where(w => w.Value <= now).Select(w => w.Key).ToList();
            foreach (var movieId in due) waiting.Remove(movieId);
            return due;
        }
    }

    private async Task ResolveAsync(int movieId, CancellationToken ct)
    {
        using var access = await maintenanceGate.EnterSharedAsync(ct);
        await using var scope = scopeFactory.CreateAsyncScope();
        var mode = (await scope.ServiceProvider.GetRequiredService<INfoSettingsService>().GetEffectiveAsync(ct)).AutoResolveDrift;
        var nfoSync = scope.ServiceProvider.GetRequiredService<INfoSyncService>();
        if (mode == NfoAutoResolveMode.Never)
        {
            // Imported while the answer was no: choosing "On import" later is about the imports after it. All at once, because
            // a library rescan queues every movie with drift.
            foreach (var chunk in TakeAllDue().Prepend(movieId).Chunk(500)) await nfoSync.ForgetImportsAsync(chunk, ct);
            return;
        }

        using var span = JavbuddyTracing.StartRoot("nfo auto resolve");
        try
        {
            var result = await nfoSync.ResolveOwnDriftAsync(movieId, onlyImported: mode == NfoAutoResolveMode.OnImport, ct);
            if (result == NfoAutoResolveResult.Written)
            {
                movieChanges.NotifyChanged();
                reportedNotWritten = false;
            }
            else if (result == NfoAutoResolveResult.NotWritten && !reportedNotWritten)
            {
                // Once, not for every movie of a library that is mounted read-only.
                reportedNotWritten = true;
                logger.LogWarning("Couldn't resolve the .nfo drift of movie {MovieId} automatically: its file is missing, read-only or can't be written, or kept changing. Others like it aren't logged until a file can be written again", movieId);
            }
            span.SetOutcome("success");
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            span.SetOutcome("failure", ex);
            throw;
        }
    }
}
