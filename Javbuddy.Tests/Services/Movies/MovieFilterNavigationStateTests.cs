using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Movies;

public class MovieFilterNavigationStateTests
{
    private sealed class SettableTimeProvider : TimeProvider
    {
        public DateTimeOffset CurrentTime { get; set; } = new(2026, 9, 8, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => CurrentTime;
    }

    private readonly SettableTimeProvider clock = new();
    private readonly MovieFilterNavigationState state;

    public MovieFilterNavigationStateTests() => state = new MovieFilterNavigationState(clock);

    private static string Id(string address) => MovieFilterNavigationStateExtensions.IdIn(address)!;

    [Fact]
    public void EachSetter_CarriesOnlyItsOwnFilter()
    {
        Assert.Equal(new MovieFilterNavigationTarget(Studio: "S1"), state.PendingAt(state.SetPendingFilter(studio: "S1")));
        Assert.Equal(new MovieFilterNavigationTarget(Genre: "Drama"), state.PendingAt(state.SetPendingFilter(genre: "Drama")));
        Assert.Equal(new MovieFilterNavigationTarget(ActorTagId: 7), state.PendingAt(state.SetPendingActorTagFilter(7)));
        Assert.Equal(new MovieFilterNavigationTarget(ContentType: MovieContentType.Decensored), state.PendingAt(state.SetPendingContentTypeFilter(MovieContentType.Decensored)));
    }

    [Fact]
    public void AFilter_CanBePeekedRepeatedly_AndConsumedOnce()
    {
        var id = Id(state.SetPendingFilter(studio: "S1"));

        Assert.Equal("S1", state.PeekPendingFilter(id)?.Studio);
        Assert.Equal("S1", state.PeekPendingFilter(id)?.Studio);
        Assert.Equal("S1", state.ConsumePendingFilter(id)?.Studio);

        Assert.Null(state.PeekPendingFilter(id));
        Assert.Null(state.ConsumePendingFilter(id));
    }

    [Fact]
    public void TwoPendingFilters_AreEachFoundOnlyUnderTheirOwnId()
    {
        var first = Id(state.SetPendingFilter(studio: "S1"));
        var second = Id(state.SetPendingFilter(genre: "Drama"));

        Assert.Null(state.ConsumePendingFilter(null));
        Assert.Null(state.ConsumePendingFilter("unknown"));
        Assert.Equal("Drama", state.ConsumePendingFilter(second)?.Genre);
        Assert.Equal("S1", state.ConsumePendingFilter(first)?.Studio);
    }

    [Fact]
    public void AFilter_ExpiresAfter30Seconds()
    {
        var id = Id(state.SetPendingFilter(studio: "Attackers"));

        clock.CurrentTime = clock.CurrentTime.AddSeconds(29);
        Assert.NotNull(state.PeekPendingFilter(id));

        clock.CurrentTime = clock.CurrentTime.AddSeconds(2);
        Assert.Null(state.PeekPendingFilter(id));
        Assert.Null(state.ConsumePendingFilter(id));
    }

    [Fact]
    public void BeyondTheLimit_TheOldestIsDropped()
    {
        var ids = Enumerable.Range(0, MovieFilterNavigationState.MaxPending + 1).Select(i => Id(state.SetPendingActorTagFilter(i))).ToList();

        Assert.Null(state.PeekPendingFilter(ids[0]));
        Assert.All(ids.Skip(1), id => Assert.NotNull(state.PeekPendingFilter(id)));
    }
}
