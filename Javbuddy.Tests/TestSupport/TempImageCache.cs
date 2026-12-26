using Javbuddy.Services.Images;

namespace Javbuddy.Tests.TestSupport;

/// <summary>An image cache with the real sharded layout, in a temp folder of its own or in one the test names. A named
/// folder isn't created: the code under test has to do that, or must not.</summary>
public sealed class TempImageCache(string rootPath) : ILocalImageCache, IDisposable
{
    public string RootPath { get; } = rootPath;

    public int QualityFull => ImageConverter.WebPQualityFull;

    public int QualityThumb => ImageConverter.WebPQualityThumb;

    public ImageCacheSettings Settings { get; set; } = ImageCacheSettings.Default;

    /// <summary>Keeps every file straight in the root, for tests that list the cache's files there or write to a storage
    /// path without creating its folder.</summary>
    public bool FlatLayout { get; init; }

    /// <summary>Creates the shard folder of every path asked for, so a test can write straight to it.</summary>
    public bool CreatesShardFolders { get; init; }

    public TempImageCache()
        : this(Path.Combine(Path.GetTempPath(), "javbuddy-tests-imagecache-" + Guid.NewGuid().ToString("N"))) =>
        Directory.CreateDirectory(RootPath);

    public string GetStoragePath(Guid storageId)
    {
        if (FlatLayout) return Path.Combine(RootPath, storageId.ToString("N") + ".webp");
        var path = ILocalImageCache.ShardedPath(RootPath, storageId);
        if (CreatesShardFolders) Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    /// <summary>Writes a file as an earlier version of the app left it, and returns its storage id.</summary>
    public Guid Add(byte[] bytes)
    {
        var storageId = Guid.NewGuid();
        var path = GetStoragePath(storageId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return storageId;
    }

    public IReadOnlyList<string> Files => [.. ILocalImageCache.EnumerateFiles(RootPath)];

    public void Dispose()
    {
        try
        {
            Directory.Delete(RootPath, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
