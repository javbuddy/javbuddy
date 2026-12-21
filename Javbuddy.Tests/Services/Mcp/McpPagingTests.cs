using Javbuddy.Services.Api;
using Javbuddy.Services.Mcp;

namespace Javbuddy.Tests.Services.Mcp;

public sealed class McpPagingTests
{
    [Theory]
    [InlineData(null, 25)]
    [InlineData(1, 1)]
    [InlineData(100, 100)]
    public void ResolveTake_DefaultsTo25_AndTakesUpTo100(int? take, int expected) =>
        Assert.Equal(expected, McpPaging.ResolveTake(take).Value);

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    [InlineData(500)]
    public void ResolveTake_OutOfRange_IsInvalidOnTake(int take)
    {
        var error = McpPaging.ResolveTake(take).Error!;

        Assert.Equal(ApiErrorKind.Invalid, error.Kind);
        Assert.Equal("take must be between 1 and 100.", Assert.Single(error.FieldErrors!["take"]));
    }

    [Fact]
    public async Task PageAsync_ListsWithTheResolvedTake_AndNeverListsForABadOne()
    {
        int? listedWith = null;
        Task<ApiOutcome<Page<int>>> List(int take)
        {
            listedWith = take;
            return Task.FromResult(ApiOutcome.Ok(new Page<int>([1], 1, 0, take)));
        }

        var ok = await McpPaging.PageAsync(null, List, "items");
        Assert.Equal(25, listedWith);
        Assert.NotEqual(true, ok.IsError);

        listedWith = null;
        var bad = await McpPaging.PageAsync(101, List, "items");
        Assert.Null(listedWith);
        Assert.True(bad.IsError);
    }
}
