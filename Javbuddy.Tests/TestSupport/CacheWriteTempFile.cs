namespace Javbuddy.Tests.TestSupport;

/// <summary>Finds out which temp file a cache write goes through, so a test can put it back the way a process killed
/// mid-write would leave it.</summary>
internal static class CacheWriteTempFile
{
    /// <summary>Runs <paramref name="write"/> and returns the path of the file it moved to <paramref name="storagePath"/>.</summary>
    public static async Task<string> CaptureAsync(string storagePath, Func<Task> write)
    {
        var folder = Path.GetDirectoryName(storagePath)!;
        Directory.CreateDirectory(folder);
        var moved = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var watcher = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName };
        watcher.Renamed += (_, e) =>
        {
            if (e.FullPath == storagePath) moved.TrySetResult(e.OldFullPath);
        };
        watcher.EnableRaisingEvents = true;

        await write();

        return await moved.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
}
