using System.Text;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Movies;

/// <summary>Keeps the cover crops of movies without a local folder in the durable object store, one per movie, under
/// <c>movie-covers/&lt;CODE&gt;.jpg</c>; the image cache's variants are made from it. A crop made before this store existed was
/// only ever cached, so what could be saved of it is the cached WebP: <c>&lt;CODE&gt;.copy.webp</c>, used until a new crop
/// replaces it. The key is the movie's code, not its id: ids are given out again after a database reset or restore, which
/// would show one movie's crop on another.</summary>
public interface IMovieCoverStore
{
    /// <summary>Stores a crop (JPEG bytes) in place of the movie's previous one.</summary>
    Task SaveAsync(string code, byte[] jpegBytes, CancellationToken ct = default);

    /// <summary>Stores a copy of a cached crop (WebP bytes), for a movie with nothing stored.</summary>
    Task SaveCacheCopyAsync(string code, byte[] webpBytes, CancellationToken ct = default);

    /// <summary>Null when the movie has no stored crop. The caller disposes the result.</summary>
    Task<StoredObject?> OpenReadAsync(string code, CancellationToken ct = default);

    Task<bool> ExistsAsync(string code, CancellationToken ct = default);

    Task DeleteAsync(string code, CancellationToken ct = default);

    /// <summary>Deletes crops of codes no movie has, unless they are newer than <paramref name="olderThan"/>.
    /// <paramref name="readCodes"/> is called after the store is listed, so the crop of a movie added in between counts as used.</summary>
    Task<(int Checked, int Deleted)> DeleteOrphansAsync(Func<Task<List<string>>> readCodes, TimeSpan olderThan, CancellationToken ct = default);
}

public sealed class MovieCoverStore(IObjectStoreProvider stores, TimeProvider timeProvider) : IMovieCoverStore
{
    private const string CropExtension = ".jpg";

    private readonly IObjectStore store = stores.Get(ObjectStoreArea.MovieCovers);

    public async Task SaveAsync(string code, byte[] jpegBytes, CancellationToken ct = default)
    {
        await WriteAsync(CropKey(code), jpegBytes, ct);
        // Only now that its replacement is stored. A copy left behind is harmless: the crop is read first.
        await store.DeleteAsync(CopyKey(code), CancellationToken.None);
    }

    public Task SaveCacheCopyAsync(string code, byte[] webpBytes, CancellationToken ct = default) => WriteAsync(CopyKey(code), webpBytes, ct);

    public async Task<StoredObject?> OpenReadAsync(string code, CancellationToken ct = default) =>
        await store.OpenReadAsync(CropKey(code), ct) ?? await store.OpenReadAsync(CopyKey(code), ct);

    public async Task<bool> ExistsAsync(string code, CancellationToken ct = default) =>
        await store.ExistsAsync(CropKey(code), ct) || await store.ExistsAsync(CopyKey(code), ct);

    public async Task DeleteAsync(string code, CancellationToken ct = default)
    {
        // The copy first: were it left alone, an older crop would come back.
        await store.DeleteAsync(CopyKey(code), ct);
        await store.DeleteAsync(CropKey(code), ct);
    }

    public async Task<(int Checked, int Deleted)> DeleteOrphansAsync(Func<Task<List<string>>> readCodes, TimeSpan olderThan, CancellationToken ct = default)
    {
        var stored = new List<StoredObjectInfo>();
        await foreach (var item in store.ListAsync("", ct)) stored.Add(item);
        if (stored.Count == 0) return (0, 0);

        var used = (await readCodes()).SelectMany(code => new[] { CropKey(code), CopyKey(code) }).ToHashSet(StringComparer.Ordinal);
        var cutoff = timeProvider.GetUtcNow() - olderThan;
        var deleted = 0;
        foreach (var item in stored.Where(item => !used.Contains(item.Key) && item.LastModified < cutoff))
        {
            await store.DeleteAsync(item.Key, ct);
            deleted++;
        }
        return (stored.Count, deleted);
    }

    private async Task WriteAsync(string key, byte[] bytes, CancellationToken ct)
    {
        using var content = new MemoryStream(bytes, writable: false);
        await store.WriteAsync(key, content, ct);
    }

    private static string CropKey(string code) => KeyName(code) + CropExtension;

    private static string CopyKey(string code) => KeyName(code) + StoredCacheCopy.Extension;

    /// <summary>The code as a file name that no other code shares. Upper case for ASCII letters only, the ones both databases
    /// compare without case; anything a file name can't hold, and the escape character itself, as <c>%XX</c>.</summary>
    public static string KeyName(string code)
    {
        var name = new StringBuilder(code.Length);
        foreach (var c in code)
        {
            if (c < ' ' || "%/\\:*?\"<>|".Contains(c)) name.Append('%').Append(((int)c).ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            else name.Append(char.IsAsciiLetterLower(c) ? char.ToUpperInvariant(c) : c);
        }
        return name.ToString();
    }
}
