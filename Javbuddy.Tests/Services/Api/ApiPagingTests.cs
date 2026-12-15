using Javbuddy.Services.Api;

namespace Javbuddy.Tests.Services.Api;

public class ApiPagingTests
{
    [Fact]
    public void TryResolve_Unset_DefaultsToTheFirstFifty()
    {
        Assert.True(ApiPaging.TryResolve(null, null, out var skip, out var take, out var errors));
        Assert.Equal((0, 50), (skip, take));
        Assert.Empty(errors);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(10, 500)]
    public void TryResolve_InRange_KeepsTheValues(int skip, int take)
    {
        Assert.True(ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out _));
        Assert.Equal((skip, take), (resolvedSkip, resolvedTake));
    }

    [Theory]
    [InlineData(-1, 50, "skip")]
    [InlineData(0, 0, "take")]
    [InlineData(0, 501, "take")]
    public void TryResolve_OutOfRange_NamesTheBadParameter(int skip, int take, string parameter)
    {
        Assert.False(ApiPaging.TryResolve(skip, take, out _, out _, out var errors));
        Assert.Equal([parameter], errors.Keys);
    }
}
