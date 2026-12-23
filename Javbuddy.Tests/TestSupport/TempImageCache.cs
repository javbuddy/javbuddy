using Javbuddy.Services.Images;

namespace Javbuddy.Tests.TestSupport;

/// <summary>An image cache with the real sharded layout in a temp folder of its own.</summary>
public sealed class TempImageCache : ILocalImageCache, IDisposable
{
    public string RootPath { get; } = Path.Combine(Path.GetTempPath(), "javbuddy-tests-imagecache-" + Guid.NewGuid().ToString("N"));

    public int QualityFull => ImageConverter.WebPQualityFull;

    public int QualityThumb => ImageConverter.WebPQualityThumb;

    public ImageCacheSettings Settings { get; set; } = ImageCacheSettings.Default;

    public TempImageCache() => Directory.CreateDirectory(RootPath);

    public string GetStoragePath(Guid storageId) => ILocalImageCache.ShardedPath(RootPath, storageId);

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
        catch (IOException)
        {
        }
    }
}
