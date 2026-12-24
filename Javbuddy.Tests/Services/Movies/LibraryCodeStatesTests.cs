using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Movies;

public sealed class LibraryCodeStatesTests : IDisposable
{
    private readonly SelectCommandCounter selects = new();
    private readonly TestDbContextFactory factory;

    public LibraryCodeStatesTests() => factory = new TestDbContextFactory(selects);

    public void Dispose() => factory.Dispose();

    [Theory]
    [InlineData(1, 1)]
    [InlineData(200, 1)]
    [InlineData(0, 0)]
    public async Task GetDownloadingCodesAsync_CostsOneQueryHoweverManyAreWanted_AndNoneWithoutOne(int wanted, int queries)
    {
        List<TrackedMovieRef?> tracked = [null, new TrackedMovieRef(1000, "GOT-1", MovieStatus.Got)];
        tracked.AddRange(Enumerable.Range(1, wanted).Select(i => new TrackedMovieRef(i, $"ABP-{i}", MovieStatus.Missing)));
        selects.Reset();

        await LibraryCodeStates.GetDownloadingCodesAsync(tracked, TestServices.MovieGridQueryService(factory));

        Assert.Equal(queries, selects.Count);
    }
}
