using System.Collections.Concurrent;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Services.SceneRemoval;

namespace Javbuddy.Services.VideoRepair;

/// <summary>One in-flight rewrite next to a user's video: the file being produced or replaced
/// (<see cref="TargetPath"/>), the staging file ffmpeg writes (<see cref="StagingPath"/>) and,
/// for an in-place replace, the name the original is parked under while it's swapped
/// (<see cref="BackupPath"/>).
/// <see cref="CommittedLength"/> is set (see <see cref="LibraryStagingRecord.Commit"/>) once the
/// new file is verified and flushed, just before the original is parked: it is what proves, at
/// recovery, that a file at the target is the finished new one and the parked original may go.</summary>
public sealed record LibraryStagingEntry(string TargetPath, string StagingPath, string? BackupPath, long? CommittedLength = null);

/// <summary>A small journal, in the data folder (not the library), of the staging and backup files
/// VideoFileReplacer (repair, chapter writing) and VrMergeService create next to a user's videos.
/// An entry is written before the first file is created and removed once the run has cleaned up
/// after itself, so an entry that survives means the process was killed mid-run (a docker stop
/// that outlasted the shutdown timeout, a crash, a power cut). On the next start,
/// <see cref="RecoverAsync"/> finishes the cleanup for exactly the paths it recorded — it never
/// searches the library and never touches a file whose name isn't one Javbuddy gives its own
/// staging or backup files: a parked original whose video is missing is moved back, and leftover
/// staging files and backups of finished swaps are deleted. A backup is only deleted when the
/// entry's commit record proves the file now at the target is the verified new one (same length,
/// staging file gone); anything ambiguous is left alone and logged. An entry whose folder can't be
/// seen at all (an unmounted share, a library root that isn't there yet) is kept untouched for a
/// later start, never read as "the video is gone".</summary>
public sealed class LibraryStagingJournal(string directory, ILogger<LibraryStagingJournal> logger, TimeProvider timeProvider)
{
    private const string EntryExtension = ".json";

    /// <summary>How long an entry none of whose files can be seen is kept before it's dropped:
    /// long enough to outlast a share that's unmounted for a while, so its parked original is
    /// still restored once it's back.</summary>
    public static readonly TimeSpan NothingVisibleRetention = TimeSpan.FromDays(30);

    private readonly ConcurrentDictionary<string, byte> live = new();

    /// <summary>The journal folder used by the app: "file-operations" in the data folder.</summary>
    public static string ResolveDirectory(IConfiguration configuration, string contentRootPath) =>
        Path.Combine(DataDirectory.Resolve(configuration, contentRootPath), "file-operations");

    public string Directory { get; } = directory;

    /// <summary>Records <paramref name="entry"/> (flushed to disk) and returns a handle that, when
    /// disposed, removes the record — unless the staging or backup file still exists, in which case
    /// it's kept for the next start's recovery. Throws if the record can't be written, so the caller
    /// fails before creating anything in the library.</summary>
    public LibraryStagingRecord Begin(LibraryStagingEntry entry)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var id = Guid.NewGuid().ToString("N");
        var path = Path.Combine(Directory, id + EntryExtension);
        live[id] = 0;
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            JsonSerializer.Serialize(stream, entry);
            stream.Flush(flushToDisk: true);
        }
        catch
        {
            live.TryRemove(id, out _);
            BestEffortFile.TryDeleteFile(path);
            throw;
        }

        return new LibraryStagingRecord(this, id, path, entry);
    }

    /// <summary>Finishes the cleanup of every run recorded by an earlier process (entries of runs
    /// still going in this process are skipped). Returns how many entries were resolved.</summary>
    public Task<int> RecoverAsync(CancellationToken ct = default) => Task.Run(() => Recover(ct), ct);

    private int Recover(CancellationToken ct)
    {
        if (!System.IO.Directory.Exists(Directory)) return 0;

        var resolved = 0;
        foreach (var path in System.IO.Directory.EnumerateFiles(Directory, "*" + EntryExtension).ToList())
        {
            ct.ThrowIfCancellationRequested();
            var id = Path.GetFileNameWithoutExtension(path);
            if (live.ContainsKey(id)) continue;

            LibraryStagingEntry? entry;
            try
            {
                entry = JsonSerializer.Deserialize<LibraryStagingEntry>(File.ReadAllText(path));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Ignoring unreadable file-operation journal entry {Path}", path);
                continue;
            }

            if (entry is null || !IsOwnEntry(entry))
            {
                // Never act on paths that don't look like what this class records.
                logger.LogWarning("Discarding file-operation journal entry {Path}: its paths aren't Javbuddy staging or backup names", path);
                BestEffortFile.TryDeleteFile(path);
                continue;
            }

            if (RecoverEntry(entry, path))
            {
                BestEffortFile.TryDeleteFile(path);
                resolved++;
            }
        }

        return resolved;
    }

    /// <summary>Returns true when nothing of the run is left to clean up.</summary>
    private bool RecoverEntry(LibraryStagingEntry entry, string entryPath)
    {
        var (target, staging, backup) = (entry.TargetPath, entry.StagingPath, entry.BackupPath);
        try
        {
            // The movie's folder isn't there at all: most likely an unmounted share or a library
            // root that isn't available yet, not a deleted movie. Nothing about the run can be told
            // from that, so the entry is kept as it is for a start that can see the files.
            var dir = Path.GetDirectoryName(target);
            if (dir is null || !System.IO.Directory.Exists(dir))
            {
                logger.LogInformation("Keeping the file-operation journal entry for {Target}: its folder isn't reachable right now", target);
                return false;
            }

            var targetExists = File.Exists(target);
            var backupExists = backup is not null && File.Exists(backup);
            var stagingExists = File.Exists(staging);

            if (!targetExists && !backupExists && !stagingExists)
            {
                // Either the run had already cleaned up (and the movie was removed since) or the
                // folder is a mount point whose share is missing. Nothing is touched either way; the
                // entry is kept for a while in case the files come back.
                return timeProvider.GetUtcNow().UtcDateTime - File.GetLastWriteTimeUtc(entryPath) > NothingVisibleRetention;
            }

            if (backupExists)
            {
                if (!targetExists)
                {
                    // Killed between parking the original and moving the new file in: put it back.
                    File.Move(backup!, target);
                    targetExists = true;
                    logger.LogWarning("Restored {Target} from {Backup}, left by an interrupted video rewrite", target, backup);
                }
                else if (!stagingExists && entry.CommittedLength is { } committed && new FileInfo(target).Length == committed)
                {
                    // Killed after the verified new file was moved in, before the parked original
                    // was deleted: the file at the target is the committed one, the staging file is
                    // gone because it became the target.
                    File.Delete(backup!);
                    logger.LogInformation("Deleted {Backup}, the original of {Target} left by an interrupted video rewrite that had already completed", backup, target);
                }
                else
                {
                    // Both a file at the target and the parked original, but nothing proves the
                    // target is the finished new file. Keep both for a person to sort out.
                    logger.LogWarning("Keeping {Backup} and {Target}: an interrupted video rewrite left both and it can't be told which is the good copy", backup, target);
                    return false;
                }
            }

            if (stagingExists)
            {
                if (backup is not null && !targetExists)
                {
                    // Neither the original nor its parked copy is there; the staging file may be the
                    // only copy of the video left, so it's kept for a person to look at.
                    logger.LogWarning("Keeping {Staging}: {Target} and its backup are both missing, so it may be the only copy left", staging, target);
                    return false;
                }

                File.Delete(staging);
                logger.LogInformation("Deleted {Staging}, left by an interrupted video rewrite or merge", staging);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not clean up after an interrupted video rewrite of {Target}; will retry on the next start", target);
            return false;
        }
    }

    /// <summary>Rewrites an entry's record in place (temp file, flushed, then renamed over it), so a
    /// crash mid-write leaves either the old record or the new one, never a torn one.</summary>
    private void Rewrite(string path, LibraryStagingEntry entry)
    {
        var temp = Path.ChangeExtension(path, ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, entry);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            BestEffortFile.TryDeleteFile(temp);
            throw;
        }
    }

    /// <summary>Whether an entry's paths are ones Javbuddy itself creates: a staging file next to
    /// the target named with a staging marker, and a backup named
    /// "&lt;target&gt;.javbuddy-&lt;guid&gt;.bak" (see VideoFileReplacer.BackupPath).</summary>
    public static bool IsOwnEntry(LibraryStagingEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.TargetPath) || string.IsNullOrWhiteSpace(entry.StagingPath)) return false;
        if (!Path.IsPathFullyQualified(entry.TargetPath)) return false;

        var dir = Path.GetDirectoryName(entry.TargetPath);
        if (Path.GetDirectoryName(entry.StagingPath) != dir) return false;
        if (!MovieVersionParser.IsStagingFile(Path.GetFileName(entry.StagingPath))) return false;

        if (entry.BackupPath is { } backup)
        {
            if (Path.GetDirectoryName(backup) != dir) return false;
            var name = Path.GetFileName(backup);
            var prefix = Path.GetFileName(entry.TargetPath) + VideoFileReplacer.BackupInfix;
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || !name.EndsWith(VideoFileReplacer.BackupSuffix, StringComparison.Ordinal)) return false;
            var id = name[prefix.Length..^VideoFileReplacer.BackupSuffix.Length];
            if (!Guid.TryParseExact(id, "N", out _)) return false;
        }

        return true;
    }

    internal void Remove(string id, string path, LibraryStagingEntry entry)
    {
        var leftover = File.Exists(entry.StagingPath) || (entry.BackupPath is { } backup && File.Exists(backup));
        if (leftover)
        {
            logger.LogWarning("A staging or backup file for {Target} couldn't be removed; it will be cleaned up on the next start", entry.TargetPath);
        }
        else
        {
            BestEffortFile.TryDeleteFile(path);
        }

        live.TryRemove(id, out _);
    }

    internal void Commit(string path, LibraryStagingEntry entry) => Rewrite(path, entry);
}

/// <summary>One run's record in a <see cref="LibraryStagingJournal"/>. Disposing it removes the
/// record, unless a staging or backup file is still there (then it's left for the next start).</summary>
public sealed class LibraryStagingRecord(LibraryStagingJournal journal, string id, string path, LibraryStagingEntry entry) : IDisposable
{
    private LibraryStagingEntry entry = entry;
    private int disposed;

    /// <summary>Records, flushed to disk, that the staging file is verified and <paramref
    /// name="stagingLength"/> bytes long and the swap is about to start. Call it before parking the
    /// original: recovery only deletes a parked original when the file at the target has this
    /// length. Throws if it can't be written, so the caller can stop before touching the original.</summary>
    public void Commit(long stagingLength)
    {
        var committed = entry with { CommittedLength = stagingLength };
        journal.Commit(path, committed);
        entry = committed;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        journal.Remove(id, path, entry);
    }
}

/// <summary>Runs <see cref="LibraryStagingJournal.RecoverAsync"/> once at startup, in the background,
/// so a library on a slow or unreachable share never delays the app starting. Then finishes the scene removals that were
/// interrupted, which need to know which file ended up in place.</summary>
public sealed class LibraryStagingRecoveryService(LibraryStagingJournal journal, IServiceScopeFactory scopeFactory, ILogger<LibraryStagingRecoveryService> logger, TimeProvider timeProvider) : BackgroundService
{
    private static readonly TimeSpan SceneRemovalRetry = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var resolved = await journal.RecoverAsync(stoppingToken);
            if (resolved > 0)
            {
                logger.LogInformation("Cleaned up after {Count} interrupted video rewrite(s) or merge(s)", resolved);
            }

        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Cleaning up after interrupted video rewrites failed");
        }

        try
        {
            await FinishSceneRemovalsAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    // Again and again, not only at the start: until a removal is finished, the movie's clips have the times of the old file.
    private async Task FinishSceneRemovalsAsync(CancellationToken ct)
    {
        var waitingBefore = 0;
        while (true)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var waiting = await scope.ServiceProvider.GetRequiredService<ISceneRemovalFinisher>().FinishAllAsync(ct);
                if (waiting > 0 && waiting != waitingBefore)
                {
                    logger.LogWarning("{Count} scene removal(s) can't be finished yet; it is tried again every {Minutes} minutes", waiting, SceneRemovalRetry.TotalMinutes);
                }
                waitingBefore = waiting;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Finishing interrupted scene removals failed");
            }
            await Task.Delay(SceneRemovalRetry, timeProvider, ct);
        }
    }
}
