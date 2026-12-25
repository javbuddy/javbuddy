using Javbuddy.Models;
using Javbuddy.Services.DeoVr;
using Javbuddy.Services.Images;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.DeoVr;

public sealed class DeoVrJpegCacheTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();
    private readonly TempImageCache imageCache = new();
    private readonly List<Exception> failures = [];

    public void Dispose()
    {
        factory.Dispose();
        imageCache.Dispose();
    }

    private DeoVrJpegCache Create(string role) =>
        new(factory, imageCache, Substitute.For<IImageCacheMaintenanceService>(), role, DeoVrTimeline.CacheVariant);

    private Task<DateTimeOffset?> WriteAsync(DeoVrJpegCache cache, string source, byte[] bytes) =>
        cache.TryWriteAsync("ABC-123", bytes, row => row.SourceIdentity = source, failures.Add, CancellationToken.None);

    [Fact]
    public async Task AnEntry_IsServedOnlyForTheSourceItWasStampedWith_AndOnlyUnderItsOwnRole()
    {
        var cache = Create("role-a");

        Assert.NotNull(await WriteAsync(cache, "one", [1, 2, 3]));

        Assert.True(await cache.HasCurrentAsync("ABC-123", row => row.SourceIdentity == "one", default));
        Assert.False(await cache.HasCurrentAsync("ABC-123", row => row.SourceIdentity == "two", default));
        Assert.Null(await cache.OpenAsync("ABC-123", row => row.SourceIdentity == "two", default));
        Assert.Null(await Create("role-b").OpenAsync("ABC-123", _ => true, default));
        await using var opened = await cache.OpenAsync("ABC-123", row => row.SourceIdentity == "one", default);
        Assert.Equal(3, opened!.Length);
    }

    [Fact]
    public async Task WritingAgain_ReplacesTheEntryInPlace()
    {
        var cache = Create("role-a");
        await WriteAsync(cache, "one", [1]);
        var file = Assert.Single(imageCache.Files);

        await WriteAsync(cache, "two", [1, 2]);

        Assert.Equal([file], imageCache.Files);
        Assert.Equal([1, 2], await File.ReadAllBytesAsync(file));
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("two", (await db.CachedImages.SingleAsync()).SourceIdentity);
    }

    [Fact]
    public async Task AnEntryThatCannotBeWritten_IsLogged_AndAnswersNull()
    {
        var cache = Create("role-a");
        await WriteAsync(cache, "one", [1]);
        var file = Assert.Single(imageCache.Files);
        File.Delete(file);
        // A directory in its place, which no file can be moved over.
        Directory.CreateDirectory(file);

        Assert.Null(await WriteAsync(cache, "two", [1, 2]));

        Assert.Single(failures);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("one", (await db.CachedImages.SingleAsync()).SourceIdentity);
    }
}
