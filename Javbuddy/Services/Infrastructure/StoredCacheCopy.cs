namespace Javbuddy.Services.Infrastructure;

/// <summary>Marks an object that isn't an original but a copy of its converted image-cache file, stored because the original was
/// never kept. The extension carries it, so it shows in the key and in the rows that record the extension.</summary>
public static class StoredCacheCopy
{
    public const string Extension = ".copy.webp";
}
