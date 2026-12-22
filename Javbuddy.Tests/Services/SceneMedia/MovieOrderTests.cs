using Javbuddy.Services.SceneMedia;

namespace Javbuddy.Tests.Services.SceneMedia;

public class MovieOrderTests
{
    [Fact]
    public void As_FollowsTheCallersMovieOrder_KeepingEachMoviesClipsInOrder_UnlistedLast()
    {
        (int MovieId, string Clip)[] fromDatabase = [(1, "a1"), (2, "b1"), (9, "x"), (3, "c1"), (2, "b2"), (1, "a2")];

        var ordered = MovieOrder.As(fromDatabase, [3, 2, 1, 2], c => c.MovieId);

        Assert.Equal(["c1", "b1", "b2", "a1", "a2", "x"], ordered.Select(c => c.Clip));
    }
}
