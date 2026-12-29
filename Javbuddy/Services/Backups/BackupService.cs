using System.Collections.Concurrent;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Metrics;

namespace Javbuddy.Services.Backups;

public interface IBackupService
{
    Task<IReadOnlyList<BackupEntry>> ListAsync(CancellationToken ct = default);

    /// <summary>The backups as <see cref="ListAsync"/> lists them, or null at once, without waiting, while a backup
    /// operation (creating, importing, deleting, pruning) is under way.</summary>
    IReadOnlyList<BackupEntry>? TryList();

    /// <summary>Snapshots the database into a new backup archive, then deletes automatic backups past retention.</summary>
    Task<BackupEntry> CreateAsync(BackupKind kind, CancellationToken ct = default);

    Task<OperationResult> DeleteAsync(string fileName, CancellationToken ct = default);

    /// <summary>The path of a listed backup for download, or null when no backup has this exact file name.</summary>
    string? FindPath(string fileName);

    /// <summary>Why a file of this size can't be imported, or null when it can: known before any of it is uploaded.</summary>
    string? CheckImportSize(long bytes);

    /// <summary>Validates an uploaded archive and adds it to the list as a manual backup. Neither the file nor the database
    /// in it may exceed the import limit.</summary>
    Task<OperationResult> ImportAsync(Stream archive, CancellationToken ct = default);

    /// <summary>Validates a backup and stages it for the next startup to swap in; nothing changes until then. A database of
    /// any size is accepted as long as the disk has room for the restore.</summary>
    Task<OperationResult> StageRestoreAsync(string fileName, CancellationToken ct = default);

    /// <summary>Drops the staged restore, so the next start keeps the current database. Fine when none is staged.</summary>
    Task<OperationResult> CancelRestoreAsync(CancellationToken ct = default);

    /// <summary>Whether a staged restore waits for a restart.</summary>
    bool RestorePending { get; }

    /// <summary>Deletes automatic backups older than the retention period, always keeping the newest one.</summary>
    Task<int> PruneAsync(CancellationToken ct = default);
}

public sealed class BackupService(
    BackupLocation location,
    IBackupSettingsService settingsService,
    TimeProvider time,
    ILogger<BackupService> logger,
    JavbuddyMetrics metrics,
    DatabaseMaintenanceGate maintenanceGate) : IBackupService
{
    public const long DefaultMaxImportBytes = 4L * 1024 * 1024 * 1024;

    /// <summary>The largest file taken as an import, and the largest database unpacked from one. Anyone who can open the page
    /// can upload, so a small file mustn't be able to unpack into a full disk. The backups in the backup folder have no such
    /// limit: Javbuddy made them, an import already passed it, or someone with access to the server put them there.</summary>
    public long MaxImportBytes { get; init; } = DefaultMaxImportBytes;

    /// <summary>Maps a path to its volume's root and free bytes.</summary>
    public Func<string, (string Root, long Available)> VolumeOf { get; init; } = DiskSpaceGuard.VolumeOf;

    private readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>Names of the scratch folders imports are using, which they do outside the lock.</summary>
    private readonly ConcurrentDictionary<string, bool> importFolders = new();

    public bool RestorePending => StagedRestore.IsPending(location);

    public async Task<IReadOnlyList<BackupEntry>> ListAsync(CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            return List();
        }
        finally
        {
            gate.Release();
        }
    }

    public IReadOnlyList<BackupEntry>? TryList()
    {
        if (!gate.Wait(0)) return null;
        try
        {
            return List();
        }
        finally
        {
            gate.Release();
        }
    }

    private List<BackupEntry> List()
    {
        if (!Directory.Exists(location.Folder))
        {
            return [];
        }

        var entries = new List<BackupEntry>();
        foreach (var path in Directory.EnumerateFiles(location.Folder, "*.zip"))
        {
            var fileName = Path.GetFileName(path);
            if (BackupArchive.ParseKind(fileName) is not { } kind || BackupArchive.ReadManifest(path) is not { } manifest)
            {
                continue;
            }
            entries.Add(new BackupEntry(fileName, kind, new FileInfo(path).Length, manifest));
        }
        return [.. entries.OrderByDescending(e => e.Manifest.CreatedUtc).ThenByDescending(e => e.FileName, StringComparer.Ordinal)];
    }

    public async Task<BackupEntry> CreateAsync(BackupKind kind, CancellationToken ct = default)
    {
        // Before the backup lock, so the list can still be read while a backup waits for a vacuum.
        using var access = await maintenanceGate.EnterSharedAsync(ct);
        await gate.WaitAsync(ct);
        try
        {
            var entry = await CreateCoreAsync(kind, ct);
            await PruneCoreAsync();
            PublishLastBackup();
            return entry;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<BackupEntry> CreateCoreAsync(BackupKind kind, CancellationToken ct)
    {
        Directory.CreateDirectory(location.Folder);
        var work = BackupArchive.CreateWorkFolder(location.Folder);
        try
        {
            var snapshot = Path.Combine(work.FullName, BackupArchive.DatabaseEntryName);
            await BackupDatabase.SnapshotAsync(location, snapshot, ct);
            var manifest = await BackupRestoreApplier.BuildManifestAsync(snapshot, time.GetUtcNow().UtcDateTime, ct);

            var zipPath = Path.Combine(work.FullName, "backup.zip");
            await BackupArchive.CreateAsync(zipPath, snapshot, manifest, ct);

            var target = UniquePath(location.Folder, kind, manifest.CreatedUtc);
            File.Move(zipPath, target);
            logger.LogInformation("Created {Kind} database backup {File}.", BackupArchive.KindName(kind), Path.GetFileName(target));
            return new BackupEntry(Path.GetFileName(target), kind, new FileInfo(target).Length, manifest);
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    /// <summary>Tells the last-backup-age gauge what the newest backup is now, so it follows every change at once rather
    /// than waiting for the gauge refresh. Callers hold the lock. Best effort: a failure must not fail the backup operation.</summary>
    private void PublishLastBackup()
    {
        try
        {
            var entries = List();
            metrics.UpdateLastBackup(entries.Count > 0 ? entries.Max(e => e.Manifest.CreatedUtc) : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not update the last-backup metric.");
        }
    }

    /// <summary>A free file name for a backup made at <paramref name="utc"/> (two in the same second get a suffix).</summary>
    internal static string UniquePath(string folder, BackupKind kind, DateTime utc)
    {
        var path = Path.Combine(folder, BackupArchive.FileName(kind, utc));
        for (var duplicate = 2; File.Exists(path); duplicate++)
        {
            path = Path.Combine(folder, BackupArchive.FileName(kind, utc, duplicate));
        }
        return path;
    }

    public async Task<OperationResult> DeleteAsync(string fileName, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            var path = FindPath(fileName);
            if (path is null)
            {
                return OperationResult.Fail("That backup no longer exists.");
            }

            File.Delete(path);
            logger.LogInformation("Deleted database backup {File}.", fileName);
            PublishLastBackup();
            return OperationResult.Ok();
        }
        finally
        {
            gate.Release();
        }
    }

    public string? FindPath(string fileName)
    {
        // Matched against the folder's own file names, so a request can never name a path outside it.
        if (BackupArchive.ParseKind(fileName) is null || !Directory.Exists(location.Folder))
        {
            return null;
        }

        return Directory.EnumerateFiles(location.Folder, "*.zip")
            .FirstOrDefault(p => string.Equals(Path.GetFileName(p), fileName, StringComparison.Ordinal));
    }

    public string? CheckImportSize(long bytes) => bytes <= MaxImportBytes ? null
        : $"Imports are limited to {ByteSizeFormatter.Format(MaxImportBytes)}, for the file and for the database in it. To restore a larger "
            + $"backup, copy the file into {location.Folder} on the server, named like "
            + $"{BackupArchive.FileName(BackupKind.Manual, time.GetUtcNow().UtcDateTime)}, and reload this page: it is then in the list.";

    public async Task<OperationResult> ImportAsync(Stream archive, CancellationToken ct = default)
    {
        // The upload is received outside the lock: a slow client would otherwise block every backup until it is done.
        // Its folder is registered before it exists, so a prune running meanwhile doesn't take it for a leftover.
        var workFolder = BackupArchive.NewWorkFolderPath(location.Folder);
        importFolders.TryAdd(Path.GetFileName(workFolder), true);
        try
        {
            Directory.CreateDirectory(workFolder);
            var zipPath = Path.Combine(workFolder, "import.zip");
            await using (var file = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await CopyImportAsync(archive, file, ct);
            }

            await gate.WaitAsync(ct);
            try
            {
                return await AddImportedAsync(zipPath, workFolder, ct);
            }
            finally
            {
                gate.Release();
            }
        }
        catch (InvalidDataException ex)
        {
            return OperationResult.Fail(ex.Message);
        }
        finally
        {
            try
            {
                if (Directory.Exists(workFolder)) Directory.Delete(workFolder, recursive: true);
            }
            finally
            {
                importFolders.TryRemove(Path.GetFileName(workFolder), out _);
            }
        }
    }

    /// <summary>Validates a received archive and moves it into the list. Callers hold the lock.</summary>
    private async Task<OperationResult> AddImportedAsync(string zipPath, string workFolder, CancellationToken ct)
    {
        if (await ValidateArchiveAsync(zipPath, workFolder, CheckImportedDatabaseSize, ct) is { } error)
        {
            return OperationResult.Fail(error);
        }

        var manifest = BackupArchive.ReadManifest(zipPath)!;
        var target = UniquePath(location.Folder, BackupKind.Manual, time.GetUtcNow().UtcDateTime);
        File.Move(zipPath, target);
        logger.LogInformation("Imported database backup {File} (made {Created:u} by Javbuddy {Version}).",
            Path.GetFileName(target), manifest.CreatedUtc, manifest.AppVersion);
        PublishLastBackup();
        return OperationResult.Ok();
    }

    private string? CheckImportedDatabaseSize(long size) =>
        CheckImportSize(size) ?? BackupRestoreApplier.FindShortfall(location.Folder, size, "to check the backup", VolumeOf);

    public async Task<OperationResult> StageRestoreAsync(string fileName, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            var path = FindPath(fileName);
            if (path is null)
            {
                return OperationResult.Fail("That backup no longer exists.");
            }

            var work = BackupArchive.CreateWorkFolder(location.Folder);
            try
            {
                if (await ValidateArchiveAsync(path, work.FullName,
                    size => BackupRestoreApplier.FindRestoreSpaceShortfall(location, size, staged: false, VolumeOf), ct) is { } error)
                {
                    return OperationResult.Fail(error);
                }

                StagedRestore.Stage(location, Path.Combine(work.FullName, BackupArchive.DatabaseEntryName), fileName, logger);
                logger.LogInformation("Staged a restore of database backup {File}; it applies at the next startup.", fileName);
                return OperationResult.Ok();
            }
            catch (InvalidDataException ex)
            {
                return OperationResult.Fail(ex.Message);
            }
            finally
            {
                work.Delete(recursive: true);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<OperationResult> CancelRestoreAsync(CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (!RestorePending)
            {
                return OperationResult.Ok();
            }

            StagedRestore.Cancel(location, logger);
            logger.LogInformation("Cancelled the staged database restore.");
            StagedRestore.RemoveFolder(location, logger);
            return OperationResult.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex, "Could not cancel the staged database restore.");
            return OperationResult.Fail($"The restore could not be cancelled and is still staged: {ex.Message} "
                + $"To cancel it by hand, delete the folder {location.PendingFolder} before Javbuddy next starts.");
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<int> PruneAsync(CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            var deleted = await PruneCoreAsync();
            if (deleted > 0) PublishLastBackup();
            return deleted;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<int> PruneCoreAsync()
    {
        RemoveLeftoverScratchFolders();
        var retention = TimeSpan.FromDays((await settingsService.GetEffectiveAsync()).RetentionDays);
        var cutoff = time.GetUtcNow().UtcDateTime - retention;
        var automatic = List().Where(e => e.Kind == BackupKind.Auto).ToList();
        var expired = automatic.Skip(1).Where(e => e.Manifest.CreatedUtc < cutoff).ToList();
        foreach (var entry in expired)
        {
            File.Delete(Path.Combine(location.Folder, entry.FileName));
            logger.LogInformation("Deleted automatic database backup {File} past its {Days}-day retention.", entry.FileName, retention.TotalDays);
        }
        return expired.Count;
    }

    /// <summary>Deletes scratch folders a crashed or killed backup or import left behind. Callers hold the lock and
    /// every operation removes its own scratch folder before releasing it, so any that exist are leftovers, apart from
    /// those of imports, which are listed in <see cref="importFolders"/>.</summary>
    private void RemoveLeftoverScratchFolders() =>
        BackupArchive.RemoveLeftoverWorkFolders(location.Folder, logger, importFolders.ContainsKey);

    /// <summary>Extracts the archive's database into <paramref name="workFolder"/> and checks it; returns why it
    /// can't be used, or null. Leaves the extracted database there for the caller. <paramref name="checkSize"/> gets the
    /// database's size before anything is written, and says why that is too much, or null.</summary>
    private static async Task<string?> ValidateArchiveAsync(
        string zipPath, string workFolder, Func<long, string?> checkSize, CancellationToken ct)
    {
        if (BackupArchive.ReadManifest(zipPath) is not { } manifest)
        {
            return "The file is not a Javbuddy backup.";
        }

        if (manifest.FormatVersion > BackupManifest.CurrentFormatVersion)
        {
            return $"The backup uses a newer backup format (version {manifest.FormatVersion}) than this version of Javbuddy "
                + $"can read (version {BackupManifest.CurrentFormatVersion}); update Javbuddy to restore it.";
        }

        var database = Path.Combine(workFolder, BackupArchive.DatabaseEntryName);
        var size = BackupArchive.ReadDatabaseSize(zipPath);
        if (checkSize(size) is { } error)
        {
            return error;
        }

        // Never more than was checked, whatever the archive really holds.
        await BackupArchive.ExtractDatabaseAsync(zipPath, database, size, ct);
        return await BackupDatabase.ValidateAsync(database, ct);
    }

    private async Task CopyImportAsync(Stream source, Stream destination, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (CheckImportSize(total) is { } error)
            {
                throw new InvalidDataException(error);
            }
            await destination.WriteAsync(buffer.AsMemory(0, read), ct);
        }
    }
}
