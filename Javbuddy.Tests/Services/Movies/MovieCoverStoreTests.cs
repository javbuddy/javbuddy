using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Movies;

public class MovieCoverStoreTests
{
    private readonly InMemoryObjectStoreProvider stores = new();

    private InMemoryObjectStore Objects => stores.Get(ObjectStoreArea.MovieCovers);

    [Theory]
    [InlineData("abc-123", "ABC-123")]
    [InlineData("A/B-1", "A%2FB-1")]
    [InlineData("A%2FB-1", "A%252FB-1")]
    [InlineData("A_B-1", "A_B-1")]
    [InlineData("é-1", "é-1")] // SQLite compares only ASCII letters without case, so É-1 can be another movie
    public void KeyName_IsSharedOnlyByCodesTheDatabaseTreatsAsEqual(string code, string expected) =>
        Assert.Equal(expected, MovieCoverStore.KeyName(code));

    [Fact]
    public async Task ACropReplacesTheCopyOfACachedOne_AndDeleteRemovesBoth()
    {
        var store = new MovieCoverStore(stores, TimeProvider.System);
        await store.SaveCacheCopyAsync("ABC-123", [1]);
        Assert.Equal([1], await ReadAsync(store, "abc-123"));

        await store.SaveAsync("abc-123", [2]);
        Assert.Equal(["ABC-123.jpg"], Objects.Keys);

        // A copy left behind doesn't win over the crop.
        await store.SaveCacheCopyAsync("ABC-123", [1]);
        Assert.Equal([2], await ReadAsync(store, "ABC-123"));

        await store.DeleteAsync("ABC-123");
        Assert.Empty(Objects.Keys);
        Assert.False(await store.ExistsAsync("ABC-123"));
        Assert.Null(await store.OpenReadAsync("ABC-123"));
    }

    private static async Task<byte[]> ReadAsync(MovieCoverStore store, string code)
    {
        await using var stored = await store.OpenReadAsync(code);
        using var memory = new MemoryStream();
        await stored!.Content.CopyToAsync(memory);
        return memory.ToArray();
    }
}
