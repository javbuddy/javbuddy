using System.Collections.Concurrent;
using System.Text.Json;
using Javbuddy.Data;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.VideoRepair;

/// <summary>One in-flight rewrite next to a user's video: the file being produced or replaced
/// (<see cref="TargetPath"/>), the staging file ffmpeg writes (<see cref="StagingPath"/>) and,
/// for an in-place replace, the name the original is parked under while it's swapped
/// (<see cref="BackupPath"/>).</summary>
public sealed record LibraryStagingEntry(string TargetPath, string StagingPath, string? BackupPath);

/// <summary>A small journal, in the data folder (not the library), of the staging and backup files
/// VideoFileReplacer (repair, chapter writing) and VrMergeService create next to a user's videos.
/// An entry is written before the first file is created and removed once the run has cleaned up
/// after itself, so an entry that survives means the process was killed mid-run (a docker stop
/// that outlasted the shutdown timeout, a crash, a power cut). On the next start,
/// <see cref="RecoverAsync"/> finishes the cleanup for exactly the paths it recorded — it never
/// searches the library and never touches a file whose name isn't one Javbuddy gives its own
/// staging or backup files: a parked original whose video is missing is moved back, and leftover
/// staging files and backups of finished swaps are deleted.</summary>
public sealed class LibraryStagingJournal(string directory, ILogger<LibraryStagingJournal>? logger = null)
{
    private const string EntryExtension = ".json";

    private readonly ConcurrentDictionary<string, byte> live = new();
    private readonly ILogger<LibraryStagingJournal>? logger = logger;

    /// <summary>The journal folder used by the app: "file-operations" in the data folder.</summary>
    public static string ResolveDirectory(IConfiguration configuration, string contentRootPath) =>
        Path.Combine(DataDirectory.Resolve(configuration, contentRootPath), "file-operations");

    public string Directory { get; } = directory;

    /// <summary>Records <paramref name="entry"/> (flushed to disk) and returns a handle that, when
    /// disposed, removes the record — unless the staging or backup file still exists, in which case
    /// it's kept for the next start's recovery. Throws if the record can't be written, so the caller
    /// fails before creating anything in the library.</summary>
    public IDisposable Begin(LibraryStagingEntry entry)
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

        return new Handle(this, id, path, entry);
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
                logger?.LogWarning(ex, "Ignoring unreadable file-operation journal entry {Path}", path);
                continue;
            }

            if (entry is null || !IsOwnEntry(entry))
            {
                // Never act on paths that don't look like what this class records.
                logger?.LogWarning("Discarding file-operation journal entry {Path}: its paths aren't Javbuddy staging or backup names", path);
                BestEffortFile.TryDeleteFile(path);
                continue;
            }

            if (RecoverEntry(entry))
            {
                BestEffortFile.TryDeleteFile(path);
                resolved++;
            }
        }

        return resolved;
    }

    /// <summary>Returns true when nothing of the run is left to clean up.</summary>
    private bool RecoverEntry(LibraryStagingEntry entry)
    {
        var (target, staging, backup) = (entry.TargetPath, entry.StagingPath, entry.BackupPath);
        try
        {
            if (backup is not null && File.Exists(backup))
            {
                if (!File.Exists(target))
                {
                    // Killed between parking the original and moving the new file in: put it back.
                    File.Move(backup, target);
                    logger?.LogWarning("Restored {Target} from {Backup}, left by an interrupted video rewrite", target, backup);
                }
                else
                {
                    // Killed after the verified new file was moved in, before the parked original was deleted.
                    File.Delete(backup);
                    logger?.LogInformation("Deleted {Backup}, the original of {Target} left by an interrupted video rewrite that had already completed", backup, target);
                }
            }

            if (File.Exists(staging))
            {
                if (backup is not null && !File.Exists(target))
                {
                    // Neither the original nor its parked copy is there; the staging file may be the
                    // only copy of the video left, so it's kept for a person to look at.
                    logger?.LogWarning("Keeping {Staging}: {Target} and its backup are both missing, so it may be the only copy left", staging, target);
                    return false;
                }

                File.Delete(staging);
                logger?.LogInformation("Deleted {Staging}, left by an interrupted video rewrite or merge", staging);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning(ex, "Could not clean up after an interrupted video rewrite of {Target}; will retry on the next start", target);
            return false;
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

    private sealed class Handle(LibraryStagingJournal journal, string id, string path, LibraryStagingEntry entry) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;

            var leftover = File.Exists(entry.StagingPath) || (entry.BackupPath is { } backup && File.Exists(backup));
            if (leftover)
            {
                journal.logger?.LogWarning("A staging or backup file for {Target} couldn't be removed; it will be cleaned up on the next start", entry.TargetPath);
            }
            else
            {
                BestEffortFile.TryDeleteFile(path);
            }

            journal.live.TryRemove(id, out _);
        }
    }
}

/// <summary>Runs <see cref="LibraryStagingJournal.RecoverAsync"/> once at startup, in the background,
/// so a library on a slow or unreachable share never delays the app starting.</summary>
public sealed class LibraryStagingRecoveryService(LibraryStagingJournal journal, ILogger<LibraryStagingRecoveryService> logger) : BackgroundService
{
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
    }
}
