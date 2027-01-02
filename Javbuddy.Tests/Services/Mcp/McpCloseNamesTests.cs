using Javbuddy.Services.Mcp;

namespace Javbuddy.Tests.Services.Mcp;

public sealed class McpCloseNamesTests
{
    private static readonly string[] Names = ["Northlight", "Velvet Orbit", "Velvet Orbit Deluxe", "Hair##Short", "Short", "Émile", "青い鳥", "Al"];

    [Theory]
    [InlineData("velvet-orbit", "Velvet Orbit,Velvet Orbit Deluxe")]
    [InlineData("Velvet Orbti", "Velvet Orbit")]
    [InlineData("velvet", "Velvet Orbit,Velvet Orbit Deluxe")]
    [InlineData("Northlight Films", "Northlight")]
    [InlineData("Nortlihgt", "Northlight")]
    // A genre by its name alone, whichever parent was given.
    [InlineData("shrot", "Hair##Short,Short")]
    [InlineData("Style##Short", "Hair##Short,Short")]
    [InlineData("Style##Shrot", "Hair##Short,Short")]
    [InlineData("émil", "Émile")]
    [InlineData("青い", "青い鳥")]
    [InlineData("Sunfield", "")]
    [InlineData("l", "")]
    [InlineData("!?", "")]
    public void Find_TheClosestFirst(string name, string expected) =>
        Assert.Equal(expected, string.Join(",", McpCloseNames.Find(name, Names)));

    [Fact]
    public void Find_GivesFiveAtMost_InTheOrderGivenWhenTheyAreAsClose() =>
        Assert.Equal(
            ["Orbit 3", "Orbit 1", "Orbit 7", "Orbit 2", "Orbit 9"],
            McpCloseNames.Find("orbit", ["Big Orbit 44", "Orbit 3", "Orbit 1", "Orbit 7", "Orbit 2", "Orbit 9", "Orbit 4"]));

    [Theory]
    [InlineData("", "", 0)]
    [InlineData("abc", "", 3)]
    [InlineData("abc", "abd", 1)]
    [InlineData("abc", "acb", 1)]
    [InlineData("abc", "xabcy", 2)]
    public void Distance_CountsASwapAsOneEdit(string a, string b, int expected) => Assert.Equal(expected, McpCloseNames.Distance(a, b));
}
